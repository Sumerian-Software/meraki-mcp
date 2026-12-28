using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;
using MerakiMcp.Modules.Authentication.Models;
using MerakiMcp.Modules.Authentication.Services;
using MerakiMcp.Modules.Mcp;
using MerakiMcp.Tests.TestDoubles;
using Xunit;

namespace MerakiMcp.Tests;

[Collection("ProcessState")]
public sealed class SessionRetentionTests : IDisposable {
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "meraki-mcp-retention-" + Guid.NewGuid().ToString("N"));
    private readonly ManualTimeProvider _clock = new();

    public SessionRetentionTests() => Directory.CreateDirectory(_dir);

    public void Dispose() {
        try {
            Directory.Delete(_dir, recursive: true);
        } catch (IOException) {
        }
    }

    private FileTokenStore CreateStore() => new(
        MerakiTestHelpers.Config(Path.Combine(_dir, "tokens.json")),
        DataProtectionProvider.Create("MerakiMcp.Tests.Retention"),
        NullLogger<FileTokenStore>.Instance,
        _clock);

    [Fact]
    public async Task Pruning_keeps_sessions_within_the_maximum_age_and_removes_older_ones() {
        using var store = CreateStore();
        var old = await store.CreateSessionAsync("old");
        _clock.Advance(TimeSpan.FromDays(20));
        var recent = await store.CreateSessionAsync("recent");

        Assert.Equal(0, await store.PruneExpiredAsync());
        _clock.Advance(TimeSpan.FromDays(11));
        Assert.Equal(1, await store.PruneExpiredAsync());

        Assert.Null(await store.GetSessionAsync(old.SessionId));
        Assert.NotNull(await store.GetSessionAsync(recent.SessionId));
    }

    [Fact]
    public async Task Changed_cookies_replace_the_stored_ones_and_survive_a_restart() {
        IssuedTokens issued;
        using (var store = CreateStore()) {
            issued = await store.CreateSessionAsync("old_cookie", "tester");
            Assert.True(await store.UpdateCredentialAsync(issued.SessionId, "new_cookie"));
        }

        using var restarted = CreateStore();
        var entry = await restarted.GetTokenAsync(issued.AccessToken);

        Assert.Equal("new_cookie", entry?.Credential);
        Assert.Equal("tester", entry?.Principal);
    }

    [Fact]
    public async Task Changed_cookies_do_not_bring_back_a_session_that_was_signed_out() {
        using var store = CreateStore();
        var issued = await store.CreateSessionAsync("cookie");
        await store.InvalidateSessionAsync(issued.SessionId);

        Assert.False(await store.UpdateCredentialAsync(issued.SessionId, "new_cookie"));

        Assert.Equal(0, await store.GetSessionCountAsync());
    }

    [Fact]
    public void A_session_past_the_maximum_age_is_not_usable() {
        var now = DateTimeOffset.UtcNow;
        var entry = new UserTokenEntry {
            Credential = "cookie",
            CreatedAt = now.ToUnixTimeMilliseconds(),
            ServerVersion = McpRuntime.Version
        };

        Assert.True(SessionValidity.IsUsable(entry, now.AddDays(29).ToUnixTimeMilliseconds()));
        Assert.False(SessionValidity.IsUsable(entry, now.AddDays(31).ToUnixTimeMilliseconds()));
    }
}
