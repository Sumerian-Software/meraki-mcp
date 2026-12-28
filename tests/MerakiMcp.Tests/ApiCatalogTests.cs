using System.Text.Json;
using System.Text.Json.Nodes;
using MerakiMcp.Modules.Mcp;
using MerakiMcp.Modules.Meraki.Catalog;
using MerakiMcp.Modules.Meraki.RawApi;
using MerakiMcp.Modules.Meraki.Services;
using MerakiMcp.Tests.TestDoubles;
using Xunit;

namespace MerakiMcp.Tests;

public sealed class ApiCatalogTests {
    private static ApiCatalog Catalog => MerakiTestHelpers.Catalog.Catalog!;

    private static ApiOperation Op(string id) => Catalog.Get(id) ?? throw new InvalidOperationException($"{id} is not in the catalog");

    [Fact]
    public void The_bundled_spec_loads_every_operation() {
        using var stream = typeof(ApiCatalogLoader).Assembly.GetManifestResourceStream(ApiCatalogLoader.EmbeddedSpecName)!;
        using var spec = JsonDocument.Parse(stream);
        string[] methods = ["get", "put", "post", "delete"];
        var expected = spec.RootElement.GetProperty("paths").EnumerateObject()
            .Sum(p => p.Value.EnumerateObject().Count(m => methods.Contains(m.Name, StringComparer.Ordinal)));

        Assert.Equal("loaded", MerakiTestHelpers.Catalog.Status.State);
        Assert.Equal("bundled", MerakiTestHelpers.Catalog.Status.Source);
        Assert.Equal(expected, Catalog.Operations.Count);
        Assert.Equal(expected, Catalog.Operations.Select(o => o.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void A_spec_file_replaces_the_bundled_spec_and_a_missing_one_fails_cleanly() {
        var path = Path.Combine(Path.GetTempPath(), "spec-" + Guid.NewGuid().ToString("N") + ".json");
        var missing = MerakiTestHelpers.LoadCatalog(new ApiCatalogOptions { SpecFile = path });

        Assert.Null(missing.Catalog);
        Assert.Equal("unavailable", missing.Status.State);
        Assert.Contains("does not exist", missing.Status.LastError, StringComparison.Ordinal);

        File.WriteAllText(path, """{"openapi":"3.0.1","paths":{"/organizations":{"get":{"tags":["organizations"],"summary":"List organizations"}}}}""");
        try {
            var custom = MerakiTestHelpers.LoadCatalog(new ApiCatalogOptions { SpecFile = path });
            Assert.Equal("file", custom.Status.Source);
            Assert.Equal("GET /organizations", Assert.Single(custom.Catalog!.Operations).Id);
        } finally {
            File.Delete(path);
        }
    }

    [Fact]
    public void Every_rule_that_blocks_or_protects_secrets_matches_an_operation() {
        var overlay = ApiCatalogOverlay.LoadEmbedded();

        Assert.DoesNotContain(overlay.Blocked, r => !Catalog.Operations.Any(o => ApiText.OpPatternMatch(r.Pattern, o.Method, o.Path)));
        Assert.DoesNotContain(overlay.Sensitive.Paths, p => !Catalog.Operations.Any(o => o.Tier == ApiRiskTier.ReadSensitive && ApiText.GlobMatch(p, o.Path)));
    }

    [Theory]
    [InlineData("POST /organizations/{organizationId}/actionBatches", "blocked")]
    [InlineData("GET /organizations/{organizationId}/actionBatches", "blocked")]
    [InlineData("POST /administered/identities/me/api/keys/generate", "blocked")]
    [InlineData("GET /organizations", "read")]
    [InlineData("GET /devices/{serial}", "read")]
    [InlineData("GET /networks/{networkId}/snmp", "read-sensitive")]
    [InlineData("GET /organizations/{organizationId}/appliance/vpn/thirdPartyVPNPeers", "read-sensitive")]
    [InlineData("GET /networks/{networkId}/wireless/ssids/{number}/identityPsks", "read-sensitive")]
    [InlineData("POST /networks/{networkId}/appliance/vlans", "write")]
    [InlineData("PUT /devices/{serial}/switch/ports/{portId}", "write")]
    [InlineData("POST /devices/{serial}/reboot", "side-effect")]
    [InlineData("POST /devices/{serial}/blinkLeds", "side-effect")]
    [InlineData("POST /devices/{serial}/liveTools/ping", "side-effect")]
    [InlineData("PUT /networks/{networkId}/firmwareUpgrades", "side-effect")]
    [InlineData("POST /organizations", "admin")]
    [InlineData("DELETE /organizations/{organizationId}", "admin")]
    [InlineData("POST /organizations/{organizationId}/admins", "admin")]
    [InlineData("PUT /organizations/{organizationId}/loginSecurity", "admin")]
    [InlineData("DELETE /networks/{networkId}", "destructive")]
    [InlineData("POST /networks/{networkId}/devices/remove", "destructive")]
    [InlineData("POST /networks/{networkId}/sm/devices/wipe", "destructive")]
    [InlineData("POST /organizations/{organizationId}/inventory/release", "destructive")]
    public void Operations_get_the_tier_the_overlay_gives_them(string id, string tier) =>
        Assert.Equal(tier, ApiTiers.Name(Op(id).Tier));

    [Fact]
    public void No_write_is_tiered_as_a_read() =>
        Assert.DoesNotContain(Catalog.Operations, o => o.Method != "GET" && (o.Tier is ApiRiskTier.Read or ApiRiskTier.ReadSensitive));

    [Fact]
    public void Bodies_must_use_known_fields_types_and_enum_values() {
        var op = Op("PUT /devices/{serial}/switch/ports/{portId}");
        string Refusal(string json) => Assert.Throws<ToolInputException>(() =>
            ApiBodyValidator.Validate(op, Catalog.Data, JsonNode.Parse(json))).Message;

        Assert.NotNull(ApiBodyValidator.Validate(op, Catalog.Data, JsonNode.Parse("""{"type":"access","vlan":10,"enabled":true}""")));
        Assert.Contains("must be one of access", Refusal("""{"type":"acess"}"""), StringComparison.Ordinal);
        Assert.Contains("did you mean 'poeEnabled'", Refusal("""{"poeEnable":true}"""), StringComparison.Ordinal);
        Assert.Contains("vlan", Refusal("""{"vlan":"ten"}"""), StringComparison.Ordinal);
    }

    [Fact]
    public void Lookups_ignore_case_and_trailing_slashes_and_concrete_paths_match_templates() {
        Assert.Equal("GET /devices/{serial}", Op("get /devices/{serial}/").Id);
        var match = Catalog.Match($"/devices/{FakeDashboard.Serial}/switch/ports/", "GET")[0];
        Assert.Equal("GET /devices/{serial}/switch/ports", match.Operation.Id);
        Assert.Equal(FakeDashboard.Serial, match.PathValues["serial"]);
    }

    [Theory]
    [InlineData("content filtering", "contentFiltering")]
    [InlineData("reboot device", "reboot")]
    [InlineData("wifi ssids", "ssids")]
    public void Search_finds_operations_by_meaning(string query, string expected) =>
        Assert.Contains(Catalog.Search(query), h => h.Operation.Path.Contains(expected, StringComparison.Ordinal));

    [Fact]
    public async Task Api_get_reads_an_allowed_path_redacts_secrets_and_hands_back_the_next_page() {
        var meraki = new FakeDashboard {
            Api = _ => {
                var response = FakeDashboard.Json("""[{"id":"N_1","name":"Branch","apiKey":"supersecret"}]""");
                response.Headers.Add("Link", "<https://n1.example.com/api/v1/organizations/1/networks?perPage=5&startingAfter=N_1>; rel=next");
                return response;
            }
        };
        var (fixture, client) = await MerakiTestHelpers.SignedInAsync(meraki);
        await using var _ = fixture;

        var text = await MerakiTestHelpers.RawApi().GetAsync(client, "/organizations/1/networks", null, CancellationToken.None);

        Assert.Equal("GET /organizations/1/networks", Assert.Single(meraki.ApiCalls).Call);
        Assert.Contains("Branch", text, StringComparison.Ordinal);
        Assert.DoesNotContain("supersecret", text, StringComparison.Ordinal);
        Assert.Equal("N_1", JsonElement.Parse(text).GetProperty("next_query").GetProperty("startingAfter").GetString());
    }

    [Fact]
    public async Task A_write_needs_a_dry_run_and_its_token_which_works_once_for_that_request_only() {
        var meraki = new FakeDashboard { Api = r => r.Method == "POST" ? FakeDashboard.Json("""{"id":"10"}""") : null };
        var (fixture, client) = await MerakiTestHelpers.SignedInAsync(meraki);
        await using var _ = fixture;
        var raw = MerakiTestHelpers.RawApi();
        var body = JsonElement.Parse("""{"id":"10","name":"Voice"}""");
        Task<string> Invoke(JsonElement sent, bool? confirm = null, string? token = null) =>
            raw.InvokeAsync(client, "/networks/N_1/appliance/vlans", "POST", sent, confirm, token, CancellationToken.None);

        var preview = JsonElement.Parse(await Invoke(body));
        var token = preview.GetProperty("confirmation_token").GetString();
        await Assert.ThrowsAsync<ToolInputException>(() => Invoke(JsonElement.Parse("""{"id":"11","name":"Voice"}"""), true, token));
        Assert.True(preview.GetProperty("dry_run").GetBoolean());
        Assert.Empty(meraki.Writes);

        var executed = JsonElement.Parse(await Invoke(body, true, token));
        await Assert.ThrowsAsync<ToolInputException>(() => Invoke(body, true, token));

        Assert.True(executed.GetProperty("executed").GetBoolean());
        Assert.Contains("Voice", Assert.Single(meraki.Writes).Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Confirm_true_without_a_token_changes_nothing() {
        var meraki = new FakeDashboard();
        var (fixture, client) = await MerakiTestHelpers.SignedInAsync(meraki);
        await using var _ = fixture;

        var text = await MerakiTestHelpers.RawApi().InvokeAsync(
            client, "/devices/" + FakeDashboard.Serial + "/reboot", "POST", null, true, null, CancellationToken.None);

        Assert.Contains("\"dry_run\":true", text, StringComparison.Ordinal);
        Assert.Contains("Core switch", text, StringComparison.Ordinal);
        Assert.Empty(meraki.Writes);
    }

    [Fact]
    public async Task A_confirmation_token_does_not_work_for_another_session() {
        var meraki = new FakeDashboard();
        var (fixture, alice) = await MerakiTestHelpers.SignedInAsync(meraki);
        await using var _ = fixture;
        var bob = (await fixture.Factory.CreateClientAsync(await fixture.SignInAsync("two", "bob")))!;
        var raw = MerakiTestHelpers.RawApi();
        Task<string> Reboot(MerakiClient client, string? token) =>
            raw.InvokeAsync(client, "/devices/" + FakeDashboard.Serial + "/reboot", "POST", null, token is not null, token, CancellationToken.None);

        var token = JsonElement.Parse(await Reboot(alice, null)).GetProperty("confirmation_token").GetString();

        await Assert.ThrowsAsync<ToolInputException>(() => Reboot(bob, token));
        Assert.Empty(meraki.Writes);
    }

    [Theory]
    [InlineData("POST", "/organizations/1/admins", """{"email":"a@example.com","name":"A","orgAccess":"none"}""", "MERAKI_API_ALLOW_ADMIN")]
    [InlineData("DELETE", "/networks/N_1", null, "MERAKI_API_ALLOW_DELETE")]
    [InlineData("POST", "/organizations/1/actionBatches", """{"actions":[]}""", "blocked")]
    public async Task Writes_the_operator_has_not_allowed_are_refused_without_calling_Meraki(string method, string path, string? body, string reason) {
        var meraki = new FakeDashboard();
        var (fixture, client) = await MerakiTestHelpers.SignedInAsync(meraki);
        await using var _ = fixture;

        var ex = await Assert.ThrowsAsync<ToolInputException>(() => MerakiTestHelpers.RawApi().InvokeAsync(
            client, path, method, body is null ? null : JsonElement.Parse(body), true, null, CancellationToken.None));

        Assert.Contains(reason, ex.Message, StringComparison.Ordinal);
        Assert.Empty(meraki.Requests);
    }

    [Fact]
    public async Task Read_only_mode_refuses_every_write_whatever_else_is_allowed() {
        var meraki = new FakeDashboard();
        var (fixture, client) = await MerakiTestHelpers.SignedInAsync(meraki);
        await using var _ = fixture;
        var raw = MerakiTestHelpers.RawApi(new ApiPolicyOptions {
            ReadOnly = true, MaxTier = ApiRiskTier.Destructive, AllowAdmin = true, AllowDelete = true, Allow = ["*"]
        });

        foreach (var (method, path) in new[] { ("POST", $"/devices/{FakeDashboard.Serial}/reboot"), ("DELETE", "/networks/N_1") }) {
            var ex = await Assert.ThrowsAsync<ToolInputException>(() => raw.InvokeAsync(client, path, method, null, true, null, CancellationToken.None));
            Assert.Contains("read-only", ex.Message, StringComparison.Ordinal);
        }
        Assert.Empty(meraki.Requests);
    }

    [Fact]
    public async Task A_dry_run_shows_the_whole_body_and_the_query_string_and_names_hidden_fields() {
        var (fixture, client) = await MerakiTestHelpers.SignedInAsync(new FakeDashboard());
        await using var disposing = fixture;
        var name = "Hook " + new string('x', 700) + " end";
        var body = JsonSerializer.SerializeToElement(new { name, url = "https://hooks.example.com/?token=abc", sharedSecret = "hunter2" });

        var run = await MerakiTestHelpers.RawApi().InvokeAsync(
            client, "/networks/N_1/webhooks/httpServers?dryRun=no", "POST", body, null, null, CancellationToken.None);

        Assert.True(McpInteractions.TryExtractPendingConfirmation(run, out _, out var prompt));
        Assert.Contains(name, prompt, StringComparison.Ordinal);
        Assert.Contains("https://hooks.example.com/?token=abc", prompt, StringComparison.Ordinal);
        Assert.Contains("POST /networks/N_1/webhooks/httpServers?dryRun=no", prompt, StringComparison.Ordinal);
        Assert.Contains("Hidden here but sent: [\"sharedSecret\"]", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", prompt, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"name":"X-Api-Key-Token","value":"hunter2"}""")]
    [InlineData("""[{"name":"Authorization","template":"hunter2"}]""")]
    [InlineData("""{"radiusServers":[{"host":"192.0.2.1","secret":"hunter2"}]}""")]
    [InlineData("""{"psk":"hunter2","communityString":"hunter2x"}""")]
    public void Secrets_are_redacted_by_their_own_or_a_siblings_name(string json) {
        var node = JsonNode.Parse(json);

        Assert.NotEqual(0, ApiRedactor.Redact(node));
        Assert.DoesNotContain("hunter2", node!.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Ordinary_named_values_are_kept() =>
        Assert.Equal(0, ApiRedactor.Redact(JsonNode.Parse("""{"name":"Region","value":"west","authMode":"psk","items":[{"name":"a","value":"b"}]}""")));

    [Theory]
    [InlineData("N_1/devices")]
    [InlineData("..")]
    public async Task The_network_resource_refuses_other_routes(string id) {
        var meraki = new FakeDashboard();
        var (fixture, _) = await MerakiTestHelpers.SignedInAsync(meraki);
        await using var disposing = fixture;

        await Assert.ThrowsAsync<ModelContextProtocol.McpException>(() =>
            MerakiMcpResources.ReadNetwork(fixture.Factory, fixture.ContextAccessor, fixture.Config, id, CancellationToken.None));

        Assert.Empty(meraki.Requests);
    }
}
