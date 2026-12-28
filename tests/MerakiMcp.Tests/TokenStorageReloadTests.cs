using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;
using MerakiMcp.Modules.Authentication.Models;
using MerakiMcp.Modules.Authentication.Services;
using MerakiMcp.Modules.Common.Models;
using Xunit;

namespace MerakiMcp.Tests;

public class TokenStorageReloadTests {
    private static AppConfig MakeConfig(string tokenPath) => new() {
        AuthBaseUrl = "http://localhost:3000",
        PublicBaseUrl = "http://localhost:3000",
        HttpPort = 3000,
        Meraki = new MerakiSettings {
            Url = "https://dashboard.example.com",
            TokenStorePath = tokenPath
        }
    };

    [Fact]
    public async Task Reloads_session_written_by_another_process() {
        var dir = Path.Combine(Path.GetTempPath(), "meraki-mcp-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "tokens.json");
        var dp = DataProtectionProvider.Create("MerakiMcp.Tests");

        try {
            using var a = new FileTokenStore(MakeConfig(path), dp, NullLogger<FileTokenStore>.Instance);
            Assert.Null(await a.GetDefaultTokenAsync());

            using (var b = new FileTokenStore(MakeConfig(path), dp, NullLogger<FileTokenStore>.Instance)) {
                await b.CreateSessionAsync("cookie_xyz", desktop: true);
            }

            UserTokenEntry? observed = null;
            for (var i = 0; i < 50; i++) {
                await Task.Delay(100);
                observed = await a.GetDefaultTokenAsync();
                if (observed is not null) {
                    break;
                }
            }

            Assert.NotNull(observed);
            Assert.Equal("cookie_xyz", observed!.Credential);
        } finally {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }
}
