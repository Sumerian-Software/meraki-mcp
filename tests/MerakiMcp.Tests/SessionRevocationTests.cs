using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;
using MerakiMcp.Modules.Authentication.Services;
using MerakiMcp.Modules.Common.Models;
using Xunit;

namespace MerakiMcp.Tests;

[Collection("ProcessState")]
public class SessionRevocationTests {
    [Fact]
    public async Task FileTokenStore_InvalidateSessionAsync_removes_session() {
        var dir = Path.Combine(Path.GetTempPath(), "meraki-mcp-revoke-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "tokens.json");
        var config = new AppConfig {
            AuthBaseUrl = "http://localhost:3000",
            PublicBaseUrl = "http://localhost:3000",
            HttpPort = 3000,
            Meraki = new MerakiSettings {
                Url = "https://dashboard.example.com",
                TokenStorePath = path
            }
        };

        try {
            using var store = new FileTokenStore(
                config,
                DataProtectionProvider.Create("MerakiMcp.Tests.Revoke"),
                NullLogger<FileTokenStore>.Instance);

            var issued = await store.CreateSessionAsync("access");
            Assert.True(await store.IsValidSessionAsync(issued.AccessToken));

            var removed = await store.InvalidateSessionAsync(issued.SessionId);
            Assert.True(removed);
            Assert.False(await store.IsValidSessionAsync(issued.AccessToken));

            var missing = await store.InvalidateSessionAsync(issued.SessionId);
            Assert.False(missing);
        } finally {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task DirectLogin_replaces_prior_default_session() {
        var dir = Path.Combine(Path.GetTempPath(), "meraki-mcp-revoke-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "tokens.json");
        var config = new AppConfig {
            AuthBaseUrl = "http://localhost:3000",
            PublicBaseUrl = "http://localhost:3000",
            HttpPort = 3000,
            Meraki = new MerakiSettings {
                Url = "https://dashboard.example.com",
                TokenStorePath = path
            }
        };

        try {
            using var store = new FileTokenStore(
                config,
                DataProtectionProvider.Create("MerakiMcp.Tests.Revoke"),
                NullLogger<FileTokenStore>.Instance);

            var old = await store.CreateSessionAsync("old_access", desktop: true);
            Assert.True(await store.IsValidSessionAsync(old.AccessToken));

            var prior = await store.GetDefaultTokenAsync();
            Assert.NotNull(prior);
            await store.InvalidateSessionAsync(prior.SessionId);

            var fresh = await store.CreateSessionAsync("new_access", desktop: true);

            Assert.False(await store.IsValidSessionAsync(old.AccessToken));
            Assert.True(await store.IsValidSessionAsync(fresh.AccessToken));
            Assert.Equal(fresh.SessionId, (await store.GetDefaultTokenAsync())?.SessionId);
        } finally {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task A_session_from_the_localhost_oauth_endpoints_never_becomes_the_desktop_identity() {
        var dir = Path.Combine(Path.GetTempPath(), "meraki-mcp-desktop-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var config = new AppConfig {
            AuthBaseUrl = "http://localhost:3000",
            Meraki = new MerakiSettings { Url = "https://dashboard.example.com", TokenStorePath = Path.Combine(dir, "tokens.json") }
        };
        try {
            using var store = new FileTokenStore(config, DataProtectionProvider.Create("MerakiMcp.Tests.Desktop"), NullLogger<FileTokenStore>.Instance);

            var desktop = await store.CreateSessionAsync("owner_access", "owner", desktop: true);
            await store.CreateSessionAsync("intruder_access", "intruder");

            Assert.Equal(desktop.SessionId, (await store.GetDefaultTokenAsync())?.SessionId);
        } finally {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }
}
