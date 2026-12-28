using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using MerakiMcp.Modules.Authentication.Services;
using MerakiMcp.Modules.Common.Models;
using Xunit;

namespace MerakiMcp.Tests;

public class TokenStoreRegistrationTests {
    [Fact]
    public void File_backend_resolves_FileTokenStore() {
        var services = new ServiceCollection();
        services.AddSingleton(new AppConfig {
            AuthBaseUrl = "http://localhost:3000",
            PublicBaseUrl = "http://localhost:3000",
            HttpPort = 3000,
            Meraki = new MerakiSettings {
                Url = "https://dashboard.example.com",
                TokenStoreBackend = "file",
                TokenStorePath = Path.Combine(Path.GetTempPath(), "meraki-mcp-reg-test-" + Guid.NewGuid().ToString("N"), "tokens.json")
            }
        });
        services.AddDataProtection().SetApplicationName("MerakiMcp.Tests");
        services.AddLogging();
        services.AddTokenStore();

        var store = services.BuildServiceProvider().GetRequiredService<ITokenStore>();
        Assert.IsType<FileTokenStore>(store);
        Assert.Equal("file", store.Backend);
        store.Dispose();
    }

    [Fact]
    public void Redis_backend_without_connection_throws() {
        var services = new ServiceCollection();
        services.AddSingleton(new AppConfig {
            AuthBaseUrl = "http://localhost:3000",
            PublicBaseUrl = "http://localhost:3000",
            HttpPort = 3000,
            Meraki = new MerakiSettings {
                Url = "https://dashboard.example.com",
                TokenStoreBackend = "redis"
            }
        });
        services.AddLogging();
        services.AddTokenStore();

        Assert.Throws<InvalidOperationException>(() =>
            services.BuildServiceProvider().GetRequiredService<ITokenStore>());
    }
}
