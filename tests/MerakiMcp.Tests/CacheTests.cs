using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MerakiMcp.Modules.Mcp;
using MerakiMcp.Modules.Meraki.Caching;
using MerakiMcp.Modules.Meraki.Catalog;
using MerakiMcp.Modules.Meraki.RawApi;
using MerakiMcp.Tests.TestDoubles;
using Xunit;

namespace MerakiMcp.Tests;

public class CacheTests {
    private static MerakiCacheOptions Options(params (string Key, string Value)[] values) =>
        MerakiCacheOptions.FromConfiguration(new ConfigurationBuilder()
            .AddInMemoryCollection(values.ToDictionary(v => v.Key, v => (string?)v.Value))
            .Build());

    [Fact]
    public void Reference_and_list_tiers_are_on_by_default_and_the_setting_overrides_them() {
        Assert.Equal([MerakiCacheTier.Reference, MerakiCacheTier.List], Options().Tiers.Order());
        Assert.Equal([MerakiCacheTier.Reference], Options(("MERAKI_CACHE_TIERS", "reference")).Tiers);
        Assert.Empty(Options(("MERAKI_CACHE_TIERS", "none")).Tiers);
    }

    [Theory]
    [InlineData("/organizations", "Reference")]
    [InlineData("/networks/N_1/trafficShaping/dscpTaggingOptions", "Reference")]
    [InlineData("/networks/N_1", "Entity")]
    [InlineData("/devices/Q2XX-XXXX-XXXX/switch/ports/3", "Entity")]
    [InlineData("/organizations/1/devices", "List")]
    [InlineData("/networks/N_1/snmp", null)]
    [InlineData("/devices/Q2XX-XXXX-XXXX/liveTools/ping/77", null)]
    public void Raw_api_reads_get_a_tier_from_the_overlay(string path, string? tier) {
        var match = MerakiTestHelpers.Catalog.Catalog!.Match(path, "GET")[0];
        Assert.Equal(tier, new ApiCachePolicy(ApiCatalogOverlay.LoadEmbedded()).Read(match.Operation, match)?.Tier.ToString());
    }

    [Fact]
    public async Task Repeated_lists_are_served_from_cache_until_a_write_or_a_clear() {
        var meraki = new FakeDashboard();
        using var cache = new MerakiReadCache(Options(), NullLoggerFactory.Instance);
        var (fixture, client) = await MerakiTestHelpers.SignedInAsync(meraki, cache);
        await using var _ = fixture;
        Task<string> List() => MerakiMcpTools.MerakiListDevices(fixture.Factory, fixture.ContextAccessor, fixture.Config);
        int Fetched() => meraki.ApiCalls.Count(r => r.ApiPath == "/organizations/1/devices");

        await List();
        await List();
        Assert.Equal(1, Fetched());

        await MerakiTestHelpers.RawApi(new ApiPolicyOptions { MaxTier = ApiRiskTier.SideEffect }).InvokeAsync(
            client, "/devices/Q2XX-XXXX-XXXX/reboot", "POST", null, null, null, CancellationToken.None);
        await List();
        Assert.Equal(2, Fetched());

        await MerakiMcpTools.MerakiClearCache(fixture.Factory, fixture.ContextAccessor, fixture.Config);
        await List();
        Assert.Equal(3, Fetched());
    }

    [Fact]
    public async Task One_users_cached_reads_are_never_served_to_another() {
        var meraki = new FakeDashboard();
        using var cache = new MerakiReadCache(Options(), NullLoggerFactory.Instance);
        var (fixture, alice) = await MerakiTestHelpers.SignedInAsync(meraki, cache);
        await using var _ = fixture;
        var bob = (await fixture.Factory.CreateClientAsync(await fixture.SignInAsync("two", "bob")))!;

        foreach (var client in new[] { alice, bob }) {
            await client.GetCachedAsync(MerakiCacheTier.List, "/organizations/1/devices", null, [MerakiCacheTags.Organization("1")], CancellationToken.None);
        }

        Assert.Equal(2, meraki.ApiCalls.Count);
    }

    [Fact]
    public async Task A_read_too_large_to_cache_is_fetched_every_time_and_logs_a_warning() {
        var meraki = new FakeDashboard { Api = _ => FakeDashboard.Json($$"""[{"serial":"Q2XX-XXXX-XXXX","name":"{{new string('x', 4000)}}"}]""") };
        var logs = new RecordingLoggerFactory();
        using var cache = new MerakiReadCache(Options(("MERAKI_CACHE_MAX_ENTRY_BYTES", "2000")), logs);
        var (fixture, _) = await MerakiTestHelpers.SignedInAsync(meraki, cache);
        await using var disposing = fixture;

        await MerakiMcpTools.MerakiListDevices(fixture.Factory, fixture.ContextAccessor, fixture.Config);
        await MerakiMcpTools.MerakiListDevices(fixture.Factory, fixture.ContextAccessor, fixture.Config);

        Assert.Equal(2, meraki.ApiCalls.Count);
        Assert.Contains(logs.Entries, e => e.Level == LogLevel.Warning
            && e.Message.Contains("over the 2000-byte entry limit", StringComparison.Ordinal)
            && e.Message.Contains("MERAKI_CACHE_MAX_ENTRY_BYTES", StringComparison.Ordinal));
    }

    [Fact]
    public void Entry_and_memory_limits_default_to_4_and_256_mb() {
        var options = Options();
        Assert.Equal(4L * 1024 * 1024, options.MaxEntryBytes);
        Assert.Equal(256L * 1024 * 1024, options.MemoryLimitBytes);
    }
}
