using System.Text.Json;
using MerakiMcp.Modules.Mcp;
using MerakiMcp.Modules.Meraki.Services;
using MerakiMcp.Tests.TestDoubles;
using Xunit;

namespace MerakiMcp.Tests;

public class CompactOutputTests {
    private static FakeDashboard Serving(string json) => new() { Api = _ => FakeDashboard.Json(json) };

    [Fact]
    public async Task Lists_are_compact_json_with_one_record_per_line_and_only_useful_fields() {
        var (fixture, _) = await MerakiTestHelpers.SignedInAsync(Serving(
            """[{"id":"N_1","name":"Branch","enrollmentString":"secret-enrollment"},{"id":"N_2","name":"Depot"}]"""));
        await using var disposing = fixture;

        var text = await MerakiMcpTools.MerakiListNetworks(fixture.Factory, fixture.ContextAccessor, fixture.Config);

        Assert.Equal("""
            {"count":2,"networks":[
            {"id":"N_1","name":"Branch"},
            {"id":"N_2","name":"Depot"}
            ]}
            """.ReplaceLineEndings("\n"), text);
    }

    [Fact]
    public async Task A_cut_list_says_that_more_rows_match() {
        var (fixture, _) = await MerakiTestHelpers.SignedInAsync(Serving("""[{"id":"N_1","name":"A"},{"id":"N_2","name":"B"}]"""));
        await using var disposing = fixture;

        var text = JsonElement.Parse(await MerakiMcpTools.MerakiListNetworks(fixture.Factory, fixture.ContextAccessor, fixture.Config, limit: 1));

        Assert.Equal(1, text.GetProperty("count").GetInt32());
        Assert.True(text.GetProperty("more_available").GetBoolean());
    }

    [Fact]
    public async Task Ssids_never_include_keys_or_radius_secrets() {
        var (fixture, _) = await MerakiTestHelpers.SignedInAsync(Serving(
            """[{"number":0,"name":"Office","enabled":true,"psk":"hunter2","radiusServers":[{"host":"192.0.2.1","secret":"hunter3"}]}]"""));
        await using var disposing = fixture;

        var text = await MerakiMcpTools.MerakiListSsids(fixture.Factory, fixture.ContextAccessor, fixture.Config, "N_1");

        Assert.Contains("Office", text, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Several_organizations_need_an_id_and_the_message_lists_them() {
        var meraki = new FakeDashboard();
        meraki.Organizations["2"] = "Globex";
        var (fixture, _) = await MerakiTestHelpers.SignedInAsync(meraki);
        await using var disposing = fixture;

        var ex = await Assert.ThrowsAsync<ToolInputException>(() =>
            MerakiMcpTools.MerakiListNetworks(fixture.Factory, fixture.ContextAccessor, fixture.Config));

        Assert.Contains("1 (Acme), 2 (Globex)", ex.Message, StringComparison.Ordinal);
        Assert.Empty(meraki.ApiCalls);
    }
}
