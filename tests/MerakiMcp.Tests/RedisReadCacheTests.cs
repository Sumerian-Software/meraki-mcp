using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using StackExchange.Redis;
using MerakiMcp.Modules.Mcp;
using MerakiMcp.Modules.Meraki.Caching;
using MerakiMcp.Modules.Meraki.Catalog;
using MerakiMcp.Modules.Meraki.Endpoints;
using MerakiMcp.Modules.Meraki.RawApi;
using MerakiMcp.Tests.TestDoubles;
using Xunit;

namespace MerakiMcp.Tests;

[Collection("ProcessState")]
public sealed class RedisReadCacheTests : IAsyncLifetime {
    private const string Tenant = "https://dashboard.example.com";
    private const string Serial = FakeDashboard.Serial;

    private readonly IDataProtectionProvider _dp = DataProtectionProvider.Create("MerakiMcp.Tests");
    private ConnectionMultiplexer? _redis;
    private int _fetches;

    public async Task InitializeAsync() {
        if (string.IsNullOrWhiteSpace(RedisTokenStoreTests.ConnectionString)) {
            return;
        }
        _redis = await ConnectionMultiplexer.ConnectAsync(RedisTokenStoreTests.ConnectionString);
        await _redis.GetServer(_redis.GetEndPoints()[0]).FlushDatabaseAsync(_redis.GetDatabase().Database);
    }

    public async Task DisposeAsync() {
        if (_redis is not null) {
            await _redis.DisposeAsync();
        }
    }

    private static MerakiCacheOptions Options(string tiers = "reference,entity,list") =>
        MerakiCacheOptions.FromConfiguration(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["MERAKI_CACHE"] = "redis", ["MERAKI_CACHE_TIERS"] = tiers })
            .Build());

    private MerakiReadCache Pod(MerakiCacheOptions? options = null) =>
        new(options ?? Options(), NullLoggerFactory.Instance, _redis, _dp);

    private Task<string> ReadAsync(
        MerakiReadCache pod, string session, MerakiCacheTier tier, string operation, IReadOnlyCollection<string> tags,
        string? value = null) =>
        pod.GetOrFetchAsync(Tenant, session, tier, operation, "", tags, _ => {
            var call = Interlocked.Increment(ref _fetches);
            return Task.FromResult(value ?? $"{session}:{call}");
        }, CancellationToken.None);

    private static readonly string[] DeviceTags = [MerakiCacheTags.Device(Serial), MerakiCacheTags.Organization("1")];

    private async Task<List<string>> KeysAsync(string pattern) {
        var server = _redis!.GetServer(_redis.GetEndPoints()[0]);
        var keys = new List<string>();
        await foreach (var key in server.KeysAsync(_redis.GetDatabase().Database, pattern)) {
            keys.Add(key.ToString());
        }
        return keys;
    }

    // HybridCache returns to the caller before its Redis write completes.
    private async Task WaitForEntriesAsync(int count) {
        for (var i = 0; i < 100; i++) {
            if ((await KeysAsync(EncryptedRedisDistributedCache.KeyPrefix + "*")).Count >= count) {
                return;
            }
            await Task.Delay(20);
        }
        Assert.Fail($"Expected {count} cache entries in Redis.");
    }

    [RedisFact]
    public async Task Redis_holds_only_hashed_keys_and_encrypted_values() {
        const string session = "session-marker-4d1e";
        const string payload = "PAYLOAD-MARKER-7f3c";
        using var pod = Pod();

        await pod.GetOrFetchAsync(Tenant, session, MerakiCacheTier.Entity, $"/devices/{Serial}", "search=needle-term", DeviceTags,
            _ => Task.FromResult(payload), CancellationToken.None);
        await pod.InvalidateAsync(Tenant, [MerakiCacheTags.Network("N_1")], CancellationToken.None);
        await WaitForEntriesAsync(1);

        var db = _redis!.GetDatabase();
        var keys = await KeysAsync("meraki:cache:*");
        string[] secrets = [Serial, "needle", "dashboard.example.com", session, payload, "devices", "N_1"];

        Assert.Contains(keys, k => k.StartsWith(EncryptedRedisDistributedCache.KeyPrefix, StringComparison.Ordinal));
        Assert.Contains(keys, k => k.StartsWith(RedisCacheGenerations.KeyPrefix, StringComparison.Ordinal));
        var protector = _dp.CreateProtector(EncryptedRedisDistributedCache.ProtectorPurpose);
        foreach (var key in keys) {
            Assert.Matches("^meraki:cache:[gv]:[0-9a-f]+$", key);
            byte[] raw = (await db.StringGetAsync(key))!;
            var text = Encoding.UTF8.GetString(raw);
            Assert.DoesNotContain(secrets, s => key.Contains(s, StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(secrets, s => text.Contains(s, StringComparison.OrdinalIgnoreCase));
            if (key.StartsWith(EncryptedRedisDistributedCache.KeyPrefix, StringComparison.Ordinal)) {
                Assert.Contains(payload, Encoding.UTF8.GetString(protector.Unprotect(raw)), StringComparison.Ordinal);
            } else {
                Assert.Matches("^[0-9A-F]{24}$", text);
            }
        }
    }

    [RedisFact]
    public async Task Replicas_share_entries_and_a_write_on_one_evicts_on_the_other() {
        using var podA = Pod();
        using var podB = Pod();
        var operation = $"/devices/{Serial}";

        await ReadAsync(podA, "s1", MerakiCacheTier.Entity, operation, DeviceTags);
        await WaitForEntriesAsync(1);
        await ReadAsync(podB, "s1", MerakiCacheTier.Entity, operation, DeviceTags);
        Assert.Equal(1, _fetches);

        await podA.InvalidateAsync(Tenant, [MerakiCacheTags.Device(Serial)], CancellationToken.None);
        var afterWrite = await ReadAsync(podB, "s1", MerakiCacheTier.Entity, operation, DeviceTags);

        Assert.Equal(2, _fetches);
        Assert.Equal("s1:2", afterWrite);
    }

    [RedisFact]
    public async Task A_write_evicts_only_the_records_it_names() {
        using var podA = Pod();
        using var podB = Pod();
        string[] otherTags = [MerakiCacheTags.Organization("2")];

        await ReadAsync(podB, "s1", MerakiCacheTier.Entity, $"/devices/{Serial}", DeviceTags);
        await ReadAsync(podB, "s1", MerakiCacheTier.List, "/other", otherTags);
        await podA.InvalidateAsync(Tenant, [MerakiCacheTags.Device(Serial)], CancellationToken.None);
        await ReadAsync(podB, "s1", MerakiCacheTier.Entity, $"/devices/{Serial}", DeviceTags);
        await ReadAsync(podB, "s1", MerakiCacheTier.List, "/other", otherTags);

        Assert.Equal(3, _fetches);
    }

    [RedisFact]
    public async Task Users_are_isolated_in_the_shared_layer() {
        using var podA = Pod();
        using var podB = Pod();

        await ReadAsync(podA, "alice", MerakiCacheTier.List, "/devices", DeviceTags);
        await WaitForEntriesAsync(1);
        var bobs = await ReadAsync(podB, "bob", MerakiCacheTier.List, "/devices", DeviceTags);

        Assert.Equal(2, _fetches);
        Assert.StartsWith("bob:", bobs, StringComparison.Ordinal);
    }

    [RedisFact]
    public async Task A_write_evicts_mutable_reads_for_every_session_but_keeps_reference_data() {
        using var podA = Pod();
        using var podB = Pod();

        await ReadAsync(podB, "alice", MerakiCacheTier.List, "/devices", DeviceTags);
        await ReadAsync(podB, "alice", MerakiCacheTier.Reference, "/organizations", [MerakiCacheTags.Organizations]);
        await podA.InvalidateAfterWriteAsync(Tenant, "bob", CancellationToken.None);
        await ReadAsync(podB, "alice", MerakiCacheTier.List, "/devices", DeviceTags);
        await ReadAsync(podB, "alice", MerakiCacheTier.Reference, "/organizations", [MerakiCacheTags.Organizations]);

        Assert.Equal(3, _fetches);
    }

    [RedisFact]
    public async Task Clearing_a_session_on_one_replica_evicts_only_that_session_on_the_other() {
        using var podA = Pod();
        using var podB = Pod();

        await ReadAsync(podB, "alice", MerakiCacheTier.List, "/devices", DeviceTags);
        await ReadAsync(podB, "bob", MerakiCacheTier.List, "/devices", DeviceTags);
        await podA.ClearSessionAsync(Tenant, "alice", CancellationToken.None);
        await ReadAsync(podB, "alice", MerakiCacheTier.List, "/devices", DeviceTags);
        await ReadAsync(podB, "bob", MerakiCacheTier.List, "/devices", DeviceTags);

        Assert.Equal(3, _fetches);
    }

    [RedisFact]
    public async Task A_webhook_on_one_replica_evicts_what_it_names_on_the_other() {
        using var podA = Pod();
        using var podB = Pod();
        string[] otherTags = [MerakiCacheTags.Organization("2")];

        await ReadAsync(podB, "s1", MerakiCacheTier.List, "/devices", DeviceTags);
        await ReadAsync(podB, "s1", MerakiCacheTier.List, "/other", otherTags);
        await MerakiWebhookEndpoint.EvictAsync(podA, Tenant, new MerakiWebhookEvent(null, "1", null, Serial, null), CancellationToken.None);
        await ReadAsync(podB, "s1", MerakiCacheTier.List, "/devices", DeviceTags);
        await ReadAsync(podB, "s1", MerakiCacheTier.List, "/other", otherTags);

        Assert.Equal(3, _fetches);
    }

    [RedisFact]
    public async Task A_tool_write_on_one_replica_evicts_tool_reads_on_the_other() {
        var meraki = new FakeDashboard();
        using var podA = Pod();
        using var podB = Pod();
        var (fixture, client) = await MerakiTestHelpers.SignedInAsync(meraki, podA);
        await using var _ = fixture;
        var factoryB = fixture.CreateFactory(podB);
        Task<string> List() => MerakiMcpTools.MerakiListDevices(factoryB, fixture.ContextAccessor, fixture.Config);

        await List();
        await List();
        await MerakiTestHelpers.RawApi(new ApiPolicyOptions { MaxTier = ApiRiskTier.SideEffect }).InvokeAsync(
            client, $"/devices/{Serial}/reboot", "POST", null, null, null, CancellationToken.None);
        await List();

        Assert.Single(meraki.Writes);
        Assert.Equal(2, meraki.ApiCalls.Count(r => r.ApiPath == "/organizations/1/devices"));
    }
}
