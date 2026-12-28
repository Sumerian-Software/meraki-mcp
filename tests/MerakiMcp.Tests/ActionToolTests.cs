using System.Text.Json;
using MerakiMcp.Modules.Mcp;
using MerakiMcp.Modules.Meraki.RawApi;
using MerakiMcp.Modules.Meraki.Services;
using MerakiMcp.Tests.TestDoubles;
using Xunit;

namespace MerakiMcp.Tests;

public sealed class ActionToolTests : IAsyncLifetime {
    private const string Serial = FakeDashboard.Serial;

    private readonly FakeDashboard _meraki = new();
    private readonly ManualTimeProvider _clock = new();
    private ApiConfirmationTokens _tokens = null!;
    private MerakiTestHelpers.Fixture _fixture = null!;

    public async Task InitializeAsync() {
        _tokens = MerakiTestHelpers.ConfirmationTokens(_clock);
        (_fixture, _) = await MerakiTestHelpers.SignedInAsync(_meraki);
    }

    public async Task DisposeAsync() => await _fixture.DisposeAsync();

    private async Task<JsonElement> RebootAsync(string serial = Serial, bool confirm = false, string? token = null, ApiPolicyOptions? policy = null) =>
        JsonElement.Parse(await MerakiMcpTools.MerakiRebootDevice(_fixture.Factory, _fixture.ContextAccessor, _fixture.Config,
            new ApiPolicy(policy ?? new ApiPolicyOptions()), serial, confirm, token, tokens: _tokens));

    private static string Token(JsonElement preview) => preview.GetProperty("confirmation_token").GetString()!;

    [Fact]
    public async Task A_reboot_previews_the_device_first_and_runs_once_with_the_token() {
        var preview = await RebootAsync();

        Assert.True(preview.GetProperty("dry_run").GetBoolean());
        Assert.Equal($"reboot device {Serial} (Core switch, MS225-48)", preview.GetProperty("action").GetString());
        Assert.Empty(_meraki.Writes);

        var done = await RebootAsync(confirm: true, token: Token(preview));
        var replay = await RebootAsync(confirm: true, token: Token(preview));

        Assert.True(done.GetProperty("executed").GetBoolean());
        Assert.Contains("already used", replay.GetProperty("next_step").GetString(), StringComparison.Ordinal);
        Assert.Equal($"POST /devices/{Serial}/reboot", Assert.Single(_meraki.Writes).Call);
    }

    [Fact]
    public async Task Confirm_true_without_a_token_only_previews() {
        Assert.True((await RebootAsync(confirm: true)).GetProperty("dry_run").GetBoolean());
        Assert.Empty(_meraki.Writes);
    }

    [Fact]
    public async Task A_token_does_not_carry_over_to_another_device_or_outlive_its_time() {
        _meraki.Places["devices/Q2YY-YYYY-YYYY"] = "1";
        var token = Token(await RebootAsync());

        var other = await RebootAsync("Q2YY-YYYY-YYYY", confirm: true, token);
        _clock.Advance(TimeSpan.FromMinutes(6));
        var late = await RebootAsync(confirm: true, token: token);

        Assert.Contains("different action", other.GetProperty("next_step").GetString(), StringComparison.Ordinal);
        Assert.Contains("expired", late.GetProperty("next_step").GetString(), StringComparison.Ordinal);
        Assert.Empty(_meraki.Writes);
    }

    [Fact]
    public async Task A_required_person_cannot_be_replaced_by_confirm_and_no_token_is_given() {
        var text = await RebootAsync(confirm: true, policy: new ApiPolicyOptions { RequireHumanConfirmation = true });

        Assert.Contains("requires a person to confirm", text.GetProperty("next_step").GetString(), StringComparison.Ordinal);
        Assert.False(text.TryGetProperty("confirmation_token", out var token) && token.ValueKind == JsonValueKind.String);
        Assert.Empty(_meraki.Writes);
    }

    [Fact]
    public async Task Read_only_mode_and_deny_patterns_refuse_actions_without_calling_Meraki() {
        var readOnly = await Assert.ThrowsAsync<ToolInputException>(() => RebootAsync(policy: new ApiPolicyOptions { ReadOnly = true }));
        var denied = await Assert.ThrowsAsync<ToolInputException>(() =>
            RebootAsync(policy: new ApiPolicyOptions { Deny = ["POST /devices/*/reboot"] }));
        await Assert.ThrowsAsync<ToolInputException>(() => MerakiMcpTools.MerakiPingFromDevice(_fixture.Factory, _fixture.ContextAccessor,
            _fixture.Config, new ApiPolicy(new ApiPolicyOptions { ReadOnly = true }), Serial, "192.0.2.1"));

        Assert.Contains("read-only", readOnly.Message, StringComparison.Ordinal);
        Assert.Contains("MERAKI_API_DENY", denied.Message, StringComparison.Ordinal);
        Assert.Empty(_meraki.Requests);
    }

    [Fact]
    public async Task A_port_change_shows_the_current_settings_and_sends_only_the_given_ones() {
        _meraki.Api = r => r.ApiPath.EndsWith("/switch/ports/3", StringComparison.Ordinal)
            ? FakeDashboard.Json("""{"portId":"3","name":"Printer","enabled":true,"vlan":10}""") : null;
        async Task<JsonElement> Update(bool confirm, string? token) => JsonElement.Parse(await MerakiMcpTools.MerakiUpdateSwitchPort(
            _fixture.Factory, _fixture.ContextAccessor, _fixture.Config, new ApiPolicy(new ApiPolicyOptions()), Serial, "3",
            enabled: false, vlan: 20, confirm: confirm, confirmation_token: token, tokens: _tokens));

        var preview = await Update(false, null);
        await Update(true, Token(preview));

        Assert.EndsWith("""now {"enabled":true,"vlan":10}""", preview.GetProperty("action").GetString(), StringComparison.Ordinal);
        Assert.Equal("""{"enabled":false,"vlan":20}""", Assert.Single(_meraki.Writes).Body);
    }

    [Fact]
    public async Task Ping_runs_at_once_and_waits_for_the_result() {
        _meraki.Api = r => r.Method == "POST" ? FakeDashboard.Json("""{"pingId":"77","status":"new"}""")
            : r.ApiPath.EndsWith("/ping/77", StringComparison.Ordinal) ? FakeDashboard.Json("""{"pingId":"77","status":"complete","results":{"sent":2}}""")
            : null;

        var text = await MerakiMcpTools.MerakiPingFromDevice(_fixture.Factory, _fixture.ContextAccessor, _fixture.Config,
            new ApiPolicy(new ApiPolicyOptions()), Serial, "192.0.2.1", 2);

        Assert.Contains("\"sent\":2", text, StringComparison.Ordinal);
        Assert.Equal("""{"target":"192.0.2.1","count":2}""", Assert.Single(_meraki.Writes).Body);
    }

    [Fact]
    public void Arguments_that_would_change_the_path_or_make_no_sense_are_refused() {
        Assert.Throws<ToolInputException>(() => MerakiMcpTools.RebootPlan("../networks/N_1"));
        Assert.Throws<ToolInputException>(() => MerakiMcpTools.RebootPlan(""));
        Assert.Throws<ToolInputException>(() => MerakiMcpTools.BlinkPlan(Serial, 500));
        Assert.Throws<ToolInputException>(() => MerakiMcpTools.CyclePortsPlan(Serial, " , "));
        Assert.Throws<ToolInputException>(() => MerakiMcpTools.CyclePortsPlan(Serial, "3,../4"));
        Assert.Throws<ToolInputException>(() => MerakiMcpTools.PingPlan(Serial, "not a host", 1));
        Assert.Throws<ToolInputException>(() => MerakiMcpTools.PingPlan(Serial, "192.0.2.1", 6));
        Assert.Throws<ToolInputException>(() => MerakiMcpTools.UpdatePortPlan(Serial, "3", null, null, null, null, null, null, null));
        Assert.Throws<ToolInputException>(() => MerakiMcpTools.UpdatePortPlan(Serial, "3,4", null, true, null, null, null, null, null));
        Assert.Throws<ToolInputException>(() => MerakiMcpTools.UpdatePortPlan(Serial, "3", null, null, null, "hybrid", 1, null, null));
        Assert.Throws<ToolInputException>(() => MerakiMcpTools.UpdatePortPlan(Serial, "3", null, null, null, null, 5000, null, null));
        Assert.Equal("/devices/" + Serial + "/switch/ports/1%2F3", MerakiMcpTools.UpdatePortPlan(Serial.ToLowerInvariant(), "1/3", null, true, null, null, null, null, null).Path);
    }
}
