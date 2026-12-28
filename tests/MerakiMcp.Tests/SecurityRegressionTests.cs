using System.Text.Json;
using System.Text.Json.Nodes;
using MerakiMcp.Modules.Mcp;
using MerakiMcp.Modules.Meraki.RawApi;
using MerakiMcp.Modules.Meraki.Services;
using MerakiMcp.Tests.TestDoubles;
using Xunit;

namespace MerakiMcp.Tests;

public class SecurityRegressionTests {
    private const string Serial = FakeDashboard.Serial;

    [Theory]
    [InlineData("devices/" + Serial)]
    [InlineData("https://attacker.example/devices")]
    [InlineData("/networks/../organizations/1/admins")]
    [InlineData("/networks/%2e%2e/organizations%2F1%2Fadmins")]
    [InlineData("/networks/%2E%2E/snmp")]
    [InlineData("/devices/" + Serial + "%2Freboot")]
    [InlineData("/devices/" + Serial + "/%2e")]
    [InlineData("/networks/%252e%252e/snmp")]
    [InlineData("/networks/%2e./snmp")]
    [InlineData("/devices/" + Serial + "%5Creboot")]
    [InlineData("/devices//" + Serial + "/reboot")]
    [InlineData("/networks/N_1/s%6Emp")]
    [InlineData("/networks/N_1/spl%69t")]
    public async Task Malformed_and_encoded_paths_never_reach_Meraki(string endpoint) {
        var meraki = new FakeDashboard();
        var (fixture, client) = await MerakiTestHelpers.SignedInAsync(meraki);
        await using var _ = fixture;
        var raw = MerakiTestHelpers.RawApi(new ApiPolicyOptions { AllowAdmin = true, AllowDelete = true, AllowSensitiveReads = true });

        await Assert.ThrowsAsync<ToolInputException>(() => raw.GetAsync(client, endpoint, null, CancellationToken.None));
        await Assert.ThrowsAsync<ToolInputException>(() => raw.InvokeAsync(client, endpoint, "POST", null, null, null, CancellationToken.None));

        Assert.Empty(meraki.Requests);
    }

    [Fact]
    public void Ordinary_percent_encoding_inside_a_segment_is_still_accepted() =>
        ApiEndpointGuard.ValidatePath("/networks/N_1/clients/00%3A11%3A22%3A33%3A44%3A55");

    [Theory]
    [InlineData("/networks/N_1/snmp")]
    [InlineData("/organizations/1/appliance/vpn/thirdPartyVPNPeers")]
    [InlineData("/networks/N_1/wireless/ssids/0/identityPsks")]
    public async Task Reads_that_can_return_secrets_are_off_unless_the_operator_allows_them(string endpoint) {
        var meraki = new FakeDashboard();
        var (fixture, client) = await MerakiTestHelpers.SignedInAsync(meraki);
        await using var _ = fixture;

        var ex = await Assert.ThrowsAsync<ToolInputException>(() => MerakiTestHelpers.RawApi().GetAsync(client, endpoint, null, CancellationToken.None));
        Assert.Contains(ApiPolicyOptions.AllowSensitiveReadsEnv, ex.Message, StringComparison.Ordinal);
        Assert.Empty(meraki.Requests);

        await MerakiTestHelpers.RawApi(new ApiPolicyOptions { AllowSensitiveReads = true }).GetAsync(client, endpoint, null, CancellationToken.None);
        Assert.Contains(meraki.ApiCalls, r => r.ApiPath == endpoint);
    }

    [Fact]
    public void Login_tokens_inside_urls_are_masked() {
        var node = JsonNode.Parse("""
            {"control":"https://portal.example.com/?login=SECRETTOKEN&node=abc","links":["https://x/?a=1&token=T0K3N"],"name":"web-01"}
            """);

        var masked = ApiRedactor.Redact(node);

        Assert.Equal(2, masked);
        var text = node!.ToJsonString();
        Assert.DoesNotContain("SECRETTOKEN", text, StringComparison.Ordinal);
        Assert.DoesNotContain("T0K3N", text, StringComparison.Ordinal);
        Assert.Contains("node=abc", text, StringComparison.Ordinal);
        Assert.Contains("web-01", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Secrets_in_assignments_and_embedded_json_are_masked() {
        var node = JsonNode.Parse("""
            {"vars":["API_TOKEN=s3cr3t","REGION=west"],"config":"{\"client_secret\":\"xyz\",\"url\":\"https://x\"}"}
            """);

        ApiRedactor.Redact(node);
        var text = node!.ToJsonString();

        Assert.DoesNotContain("s3cr3t", text, StringComparison.Ordinal);
        Assert.DoesNotContain("xyz", text, StringComparison.Ordinal);
        Assert.Contains("REGION=west", text, StringComparison.Ordinal);
        Assert.Contains("API_TOKEN=[redacted]", text, StringComparison.Ordinal);
        Assert.Contains("https://x", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Required_human_confirmation_withholds_the_token_when_the_client_cannot_ask() {
        var meraki = new FakeDashboard();
        var (fixture, _) = await MerakiTestHelpers.SignedInAsync(meraki);
        await using var disposing = fixture;
        var raw = MerakiTestHelpers.RawApi(new ApiPolicyOptions { RequireHumanConfirmation = true });

        var text = await MerakiMcpTools.MerakiApiInvoke(raw, fixture.Factory, fixture.ContextAccessor, fixture.Config,
            $"/devices/{Serial}/reboot", "POST");

        Assert.DoesNotContain("confirmation_token", text, StringComparison.Ordinal);
        Assert.Contains("requires a person to confirm", text, StringComparison.Ordinal);
        Assert.Empty(meraki.Writes);
    }

    [Fact]
    public void Typed_actions_honour_the_allow_list_and_deny_patterns_on_either_the_route_or_the_real_path() {
        var allowBlink = new ApiPolicy(new ApiPolicyOptions { Allow = ["POST /devices/*/blinkLeds"] }, MerakiTestHelpers.Catalog);
        var denyOneDevice = new ApiPolicy(new ApiPolicyOptions { Deny = [$"POST /devices/{Serial}/reboot"] }, MerakiTestHelpers.Catalog);
        var denyRoute = new ApiPolicy(new ApiPolicyOptions { Deny = ["POST /devices/{serial}/reboot"] }, MerakiTestHelpers.Catalog);

        Assert.Contains("MERAKI_API_ALLOW", allowBlink.OperatorDenial("POST", $"/devices/{Serial}/reboot"));
        Assert.Null(allowBlink.OperatorDenial("POST", $"/devices/{Serial}/blinkLeds"));
        Assert.Contains("MERAKI_API_DENY", denyOneDevice.OperatorDenial("POST", $"/devices/{Serial}/reboot"));
        Assert.Null(denyOneDevice.OperatorDenial("POST", "/devices/Q2YY-YYYY-YYYY/reboot"));
        Assert.Contains("MERAKI_API_DENY", denyRoute.OperatorDenial("POST", $"/devices/{Serial}/reboot"));
    }

    [Fact]
    public async Task A_deny_pattern_naming_one_device_also_stops_the_raw_api() {
        var meraki = new FakeDashboard();
        var (fixture, client) = await MerakiTestHelpers.SignedInAsync(meraki);
        await using var _ = fixture;
        var raw = MerakiTestHelpers.RawApi(new ApiPolicyOptions { Deny = [$"POST /devices/{Serial}/reboot"] });

        var ex = await Assert.ThrowsAsync<ToolInputException>(() =>
            raw.InvokeAsync(client, $"/devices/{Serial}/reboot", "POST", null, true, null, CancellationToken.None));

        Assert.Contains("MERAKI_API_DENY", ex.Message, StringComparison.Ordinal);
        Assert.Empty(meraki.Requests);
    }

    [Fact]
    public void The_confirmation_prompt_shows_the_concrete_request_target_and_body() {
        var dryRun = JsonSerializer.Serialize(new {
            dry_run = true,
            request = $"PUT /devices/{Serial}/switch/ports/3",
            operation = "PUT /devices/{serial}/switch/ports/{portId}",
            tier = "write",
            target = new { name = "Core switch" },
            body = new { enabled = false },
            confirmation_token = "tok"
        });

        Assert.True(McpInteractions.TryExtractPendingConfirmation(dryRun, out _, out var summary));

        Assert.Contains($"PUT /devices/{Serial}/switch/ports/3", summary, StringComparison.Ordinal);
        Assert.Contains("Core switch", summary, StringComparison.Ordinal);
        Assert.Contains("\"enabled\":false", summary, StringComparison.Ordinal);
    }
}
