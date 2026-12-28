using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;
using StackExchange.Redis;
using MerakiMcp.Modules.Authentication.Models;
using MerakiMcp.Modules.Authentication.Services;
using Xunit;

namespace MerakiMcp.Tests;

[Collection("ProcessState")]
public sealed class RedisOAuthFlowStoreTests : IAsyncLifetime {
    private ConnectionMultiplexer? _redis;
    private RedisOAuthFlowStore? _store;

    private RedisOAuthFlowStore Store => _store!;
    private IDatabase Db => _redis!.GetDatabase();

    private static long InTenMinutes => DateTimeOffset.UtcNow.AddMinutes(10).ToUnixTimeMilliseconds();

    public async Task InitializeAsync() {
        if (string.IsNullOrWhiteSpace(RedisTokenStoreTests.ConnectionString)) {
            return;
        }
        _redis = await ConnectionMultiplexer.ConnectAsync(RedisTokenStoreTests.ConnectionString);
        await _redis.GetServer(_redis.GetEndPoints()[0]).FlushDatabaseAsync(Db.Database);
        _store = new RedisOAuthFlowStore(
            _redis, DataProtectionProvider.Create("MerakiMcp.Tests"), NullLogger<RedisOAuthFlowStore>.Instance);
    }

    public async Task DisposeAsync() {
        if (_redis is not null) {
            await _redis.DisposeAsync();
        }
    }

    [RedisFact]
    public async Task Completed_auth_is_encrypted_in_redis_and_round_trips() {
        Store.AddCompleted("code-1", new CompletedAuth {
            Credential = "cookie_secret",
            ClientCodeChallenge = "challenge",
            Expires = InTenMinutes
        });

        var raw = (string?)await Db.StringGetAsync("meraki:oauth:completed:code-1");
        Assert.NotNull(raw);
        Assert.DoesNotContain("cookie_secret", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("{", raw, StringComparison.Ordinal);

        Assert.True(Store.TryRemoveCompleted("code-1", out var completed));
        Assert.Equal("cookie_secret", completed!.Credential);
    }

    [RedisFact]
    public async Task Pending_auth_is_encrypted_in_redis_and_round_trips() {
        Store.AddPending("state-1", new PendingAuth {
            Login = MerakiTestHelpers.Session("login_cookie_secret"),
            ClientRedirectUri = "https://client.example/cb",
            ClientCodeChallenge = "challenge",
            ClientCode = "code",
            Expires = InTenMinutes
        });

        var raw = (string?)await Db.StringGetAsync("meraki:oauth:pending:state-1");
        Assert.NotNull(raw);
        Assert.DoesNotContain("login_cookie_secret", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("{", raw, StringComparison.Ordinal);

        Assert.True(Store.TryRemovePending("state-1", out var pending));
        Assert.Equal("login_cookie_secret", Assert.Single(pending!.Login!.Cookies).Value);
    }

    [RedisFact]
    public async Task Plaintext_entries_are_not_accepted() {
        await Db.StringSetAsync("meraki:oauth:completed:code-2",
            """{"Credential":"a","ClientCodeChallenge":"c","Expires":1}""");

        Assert.False(Store.TryRemoveCompleted("code-2", out _));
    }
}
