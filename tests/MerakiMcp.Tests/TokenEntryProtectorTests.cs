using Microsoft.AspNetCore.DataProtection;
using MerakiMcp.Modules.Authentication.Models;
using MerakiMcp.Modules.Authentication.Services;
using Xunit;

namespace MerakiMcp.Tests;

public class TokenEntryProtectorTests {
    [Fact]
    public void Roundtrip_encrypts_session_entry() {
        var protector = new TokenEntryProtector(DataProtectionProvider.Create("MerakiMcp.Tests"));
        var entry = new UserTokenEntry {
            Credential = "cookie_value",
            McpRefreshTokenHash = "hash_test"
        };

        var protectedPayload = protector.Protect(entry);
        Assert.DoesNotContain("cookie_value", protectedPayload, StringComparison.Ordinal);

        var restored = protector.Unprotect(protectedPayload);
        Assert.NotNull(restored);
        Assert.Equal(entry.Credential, restored!.Credential);
        Assert.Equal(entry.McpRefreshTokenHash, restored.McpRefreshTokenHash);
    }

    [Fact]
    public void Unprotect_rejects_plaintext_json() {
        var protector = new TokenEntryProtector(DataProtectionProvider.Create("MerakiMcp.Tests.Plaintext"));
        const string plaintext = """{"credential":"plain","mcp_refresh_token":"mcr"}""";

        Assert.Null(protector.Unprotect(plaintext));
    }
}
