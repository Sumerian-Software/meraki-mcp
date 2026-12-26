using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using MerakiMcp.Modules.Common.Models;
using MerakiMcp.Modules.Meraki.Caching;
using MerakiMcp.Modules.Meraki.RawApi;
using MerakiMcp.Modules.Meraki.Services;

namespace MerakiMcp.Modules.Mcp;

/// <summary>
/// Tools that act on devices. All but ping preview first and name the device; clients that support elicitation ask the
/// user directly.
/// </summary>
internal sealed partial class MerakiMcpTools {
    private const string ConfirmHint = "Nothing ran. Show this to the user; if they approve, call again with the same arguments, " +
                                       "confirm=true and this confirmation_token. It works once, for this exact action, within 5 minutes.";
    private const string PreviewNote = "The client asks the user to approve, then it runs; a client that can't ask gets a preview and a confirmation_token instead.";
    private const string ConfirmParameter = "Only after a preview: true, with its confirmation_token, to do it";
    private const string TokenParameter = "With confirm=true: the confirmation_token from this action's preview";
    private const int MaxPortsPerCall = 48;

    private static readonly TimeSpan LiveToolPoll = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan LiveToolWait = TimeSpan.FromSeconds(60);
    private static readonly string[] PortTypes = ["access", "trunk"];

    private static string TokenProblem(ApiConfirmationResult result) => result switch {
        ApiConfirmationResult.Expired => "That confirmation_token expired.",
        ApiConfirmationResult.Replayed => "That confirmation_token was already used.",
        ApiConfirmationResult.Mismatch => "That confirmation_token is for a different action or arguments.",
        _ => "That confirmation_token isn't valid.",
    };

    [McpServerTool(ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = true)]
    [Description("Reboot a Meraki device. Everything behind it loses its connection until it is back, usually a few minutes. " + PreviewNote)]
    public static Task<string> MerakiRebootDevice(
        MerakiClientFactory clientFactory,
        IHttpContextAccessor? httpContextAccessor,
        AppConfig appConfig,
        ApiPolicy policy,
        [Description(SerialHint)] string serial,
        [Description(ConfirmParameter)] bool confirm = false,
        [Description(TokenParameter)] string? confirmation_token = null,
        RequestContext<CallToolRequestParams>? context = null,
        ApiConfirmationTokens? tokens = null,
        CancellationToken cancellationToken = default) =>
        RunActionAsync(clientFactory, httpContextAccessor, appConfig, policy, context, tokens, confirm, confirmation_token,
            RebootPlan(serial), cancellationToken);

    internal static WritePlan RebootPlan(string serial) {
        var id = Serial(serial);
        return new WritePlan("POST", $"/devices/{id}/reboot", id, $"reboot device {id}");
    }

    [McpServerTool(ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = true)]
    [Description("Blink a device's LEDs so someone on site can find it. " + PreviewNote)]
    public static Task<string> MerakiBlinkLeds(
        MerakiClientFactory clientFactory,
        IHttpContextAccessor? httpContextAccessor,
        AppConfig appConfig,
        ApiPolicy policy,
        [Description(SerialHint)] string serial,
        [Description("Seconds to blink (5-120, default 20)")] int duration = 20,
        [Description(ConfirmParameter)] bool confirm = false,
        [Description(TokenParameter)] string? confirmation_token = null,
        RequestContext<CallToolRequestParams>? context = null,
        ApiConfirmationTokens? tokens = null,
        CancellationToken cancellationToken = default) =>
        RunActionAsync(clientFactory, httpContextAccessor, appConfig, policy, context, tokens, confirm, confirmation_token,
            BlinkPlan(serial, duration), cancellationToken);

    internal static WritePlan BlinkPlan(string serial, int duration) {
        var id = Serial(serial);
        var seconds = duration is >= 5 and <= 120 ? duration : throw new ToolInputException("duration must be 5-120");
        return new WritePlan("POST", $"/devices/{id}/blinkLeds", id, $"blink the LEDs of device {id} for {seconds} s") { Body = new { duration = seconds } };
    }

    [McpServerTool(ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = true)]
    [Description("Cycle switch ports: turn them off and on again, which also power-cycles PoE devices such as phones, cameras and access points. " + PreviewNote)]
    public static Task<string> MerakiCycleSwitchPorts(
        MerakiClientFactory clientFactory,
        IHttpContextAccessor? httpContextAccessor,
        AppConfig appConfig,
        ApiPolicy policy,
        [Description(SerialHint)] string serial,
        [Description("Comma-separated port ids, e.g. 3 or 3,4")] string ports,
        [Description(ConfirmParameter)] bool confirm = false,
        [Description(TokenParameter)] string? confirmation_token = null,
        RequestContext<CallToolRequestParams>? context = null,
        ApiConfirmationTokens? tokens = null,
        CancellationToken cancellationToken = default) =>
        RunActionAsync(clientFactory, httpContextAccessor, appConfig, policy, context, tokens, confirm, confirmation_token,
            CyclePortsPlan(serial, ports), cancellationToken);

    internal static WritePlan CyclePortsPlan(string serial, string ports) {
        var id = Serial(serial);
        var list = PortIds(ports);
        return new WritePlan("POST", $"/devices/{id}/switch/ports/cycle", id, $"cycle port {string.Join(", ", list)} of switch {id}") {
            Body = new { ports = list }
        };
    }

    [McpServerTool(ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = true)]
    [Description("Change one switch port's settings; only the ones you pass change. The preview shows the current settings. " +
                 "A wrong VLAN or a disabled uplink can cut off the switch. " + PreviewNote)]
    public static Task<string> MerakiUpdateSwitchPort(
        MerakiClientFactory clientFactory,
        IHttpContextAccessor? httpContextAccessor,
        AppConfig appConfig,
        ApiPolicy policy,
        [Description(SerialHint)] string serial,
        [Description("Port id from meraki_list_switch_ports")] string port_id,
        [Description("Optional port name")] string? name = null,
        [Description("Optional: turn the port on or off")] bool? enabled = null,
        [Description("Optional: turn PoE on or off")] bool? poe_enabled = null,
        [Description("Optional port type: access or trunk")] string? type = null,
        [Description("Optional VLAN; the native VLAN on a trunk port")] int? vlan = null,
        [Description("Optional voice VLAN, for access ports")] int? voice_vlan = null,
        [Description("Optional VLANs allowed on a trunk port, e.g. all or 1,10-20")] string? allowed_vlans = null,
        [Description(ConfirmParameter)] bool confirm = false,
        [Description(TokenParameter)] string? confirmation_token = null,
        RequestContext<CallToolRequestParams>? context = null,
        ApiConfirmationTokens? tokens = null,
        CancellationToken cancellationToken = default) =>
        RunActionAsync(clientFactory, httpContextAccessor, appConfig, policy, context, tokens, confirm, confirmation_token,
            UpdatePortPlan(serial, port_id, name, enabled, poe_enabled, type, vlan, voice_vlan, allowed_vlans), cancellationToken);

    internal static WritePlan UpdatePortPlan(
        string serial, string portId, string? name, bool? enabled, bool? poeEnabled, string? type, int? vlan, int? voiceVlan, string? allowedVlans) {
        var id = Serial(serial);
        var port = PortIds(portId) is [var one] ? one : throw new ToolInputException("port_id takes one port");
        var body = new JsonObject();
        void Set(string field, JsonNode? value) {
            if (value is not null) {
                body[field] = value;
            }
        }
        Set("name", name?.Trim());
        Set("enabled", enabled);
        Set("poeEnabled", poeEnabled);
        Set("type", Choice(type, "type", PortTypes));
        Set("vlan", Vlan(vlan, "vlan"));
        Set("voiceVlan", Vlan(voiceVlan, "voice_vlan"));
        Set("allowedVlans", Blank(allowedVlans));
        if (body.Count == 0) {
            throw new ToolInputException("pass at least one setting to change");
        }
        var path = $"/devices/{id}/switch/ports/{Uri.EscapeDataString(port)}";
        return new WritePlan("PUT", path, id, $"change port {port} of switch {id} to {body.ToJsonString(ToolJsonOptions)}") {
            Body = body, CurrentPath = path
        };
    }

    [McpServerTool(ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = true)]
    [Description("Ping a host from a Meraki device (live tool) and return loss and latency. Runs at once: it only sends up to five pings.")]
    public static Task<string> MerakiPingFromDevice(
        MerakiClientFactory clientFactory,
        IHttpContextAccessor? httpContextAccessor,
        AppConfig appConfig,
        ApiPolicy policy,
        [Description(SerialHint)] string serial,
        [Description("Host name, IPv4 or IPv6 address to ping")] string target,
        [Description("Pings to send (1-5, default 5)")] int count = 5,
        CancellationToken cancellationToken = default) {
        var plan = PingPlan(serial, target, count);
        RequireAllowed(policy, plan);
        return WithClient(clientFactory, httpContextAccessor, appConfig,
            client => ExecutePlanAsync(client, plan, plan.Summary, cancellationToken), cancellationToken);
    }

    internal static WritePlan PingPlan(string serial, string target, int count) {
        var id = Serial(serial);
        var host = Blank(target) is { } t && Uri.CheckHostName(t) != UriHostNameType.Unknown
            ? t
            : throw new ToolInputException("target must be a host name or IP address");
        var pings = count is >= 1 and <= 5 ? count : throw new ToolInputException("count must be 1-5");
        return new WritePlan("POST", $"/devices/{id}/liveTools/ping", id, $"ping {host} from device {id}") {
            Body = new { target = host, count = pings },
            Await = (client, job, ct) => LiveToolResultAsync(client, $"/devices/{id}/liveTools/ping", Str(job, "pingId"), ct)
        };
    }

    [McpServerTool(ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = true)]
    [Description("Test the cables on switch ports (live tool): status and length per pair. The link can drop for a moment during the test. " + PreviewNote)]
    public static Task<string> MerakiCableTest(
        MerakiClientFactory clientFactory,
        IHttpContextAccessor? httpContextAccessor,
        AppConfig appConfig,
        ApiPolicy policy,
        [Description(SerialHint)] string serial,
        [Description("Comma-separated port ids, e.g. 3 or 3,4")] string ports,
        [Description(ConfirmParameter)] bool confirm = false,
        [Description(TokenParameter)] string? confirmation_token = null,
        RequestContext<CallToolRequestParams>? context = null,
        ApiConfirmationTokens? tokens = null,
        CancellationToken cancellationToken = default) =>
        RunActionAsync(clientFactory, httpContextAccessor, appConfig, policy, context, tokens, confirm, confirmation_token,
            CableTestPlan(serial, ports), cancellationToken);

    internal static WritePlan CableTestPlan(string serial, string ports) {
        var id = Serial(serial);
        var list = PortIds(ports);
        return new WritePlan("POST", $"/devices/{id}/liveTools/cableTest", id, $"test the cable on port {string.Join(", ", list)} of switch {id}") {
            Body = new { ports = list },
            Await = (client, job, ct) => LiveToolResultAsync(client, $"/devices/{id}/liveTools/cableTest", Str(job, "cableTestId"), ct)
        };
    }

    private static List<string> PortIds(string? value) =>
        Csv(value) is { Count: <= MaxPortsPerCall } list
        && list.TrueForAll(p => p.Length <= MaxIdLength && p.Any(char.IsAsciiLetterOrDigit) && p.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '/'))
            ? list
            : throw new ToolInputException($"ports must be 1-{MaxPortsPerCall} port ids separated by commas");

    private static int? Vlan(int? vlan, string name) =>
        vlan is null or (>= 1 and <= 4094) ? vlan : throw new ToolInputException($"{name} must be 1-4094");

    /// <summary>Polls a live tool until Meraki finishes it; past the wait it returns the unfinished job.</summary>
    private static async Task<JsonElement> LiveToolResultAsync(MerakiClient client, string path, string? jobId, CancellationToken cancellationToken) {
        var id = Id(jobId, "job id");
        var deadline = DateTimeOffset.UtcNow.Add(LiveToolWait);
        while (true) {
            var job = await client.GetAsync($"{path}/{id}", cancellationToken: cancellationToken).ConfigureAwait(false);
            if (Str(job, "status") is "complete" or "failed" || DateTimeOffset.UtcNow > deadline) {
                return job;
            }
            await Task.Delay(LiveToolPoll, cancellationToken).ConfigureAwait(false);
        }
    }

    private static void RequireAllowed(ApiPolicy policy, WritePlan plan) {
        if (policy.OperatorDenial(plan.Method, plan.Path) is { } denial) {
            throw new ToolInputException($"not allowed: {denial}");
        }
    }

    private static Task<string> RunActionAsync(
        MerakiClientFactory clientFactory,
        IHttpContextAccessor? httpContextAccessor,
        AppConfig appConfig,
        ApiPolicy policy,
        RequestContext<CallToolRequestParams>? context,
        ApiConfirmationTokens? tokens,
        bool confirm,
        string? confirmationToken,
        WritePlan plan,
        CancellationToken cancellationToken) {
        RequireAllowed(policy, plan);
        return WithClient(clientFactory, httpContextAccessor, appConfig, async client => {
            var target = await DescribeTargetAsync(client, plan, cancellationToken).ConfigureAwait(false);

            // Ask the user whenever the client can, so confirm=true from the model never approves an action on its own.
            var binding = ApiConfirmationBinding.For(plan.Method, plan.Path, JsonSerializer.SerializeToNode(plan.Body), client.SessionId);
            var outcome = tokens is null
                ? ElicitationOutcome.Unsupported
                : await McpInteractions.TryConfirmAsync(context, $"Meraki: {target}?", () => tokens.Issue(binding).Token, cancellationToken).ConfigureAwait(false);
            if (outcome == ElicitationOutcome.Confirmed && McpInteractions.ApprovalToken(context) is { } approval
                && await tokens!.RedeemAsync(approval, binding, cancellationToken).ConfigureAwait(false) is not ApiConfirmationResult.Valid and var refused) {
                throw new ToolInputException($"{TokenProblem(refused)} Nothing ran; call again to ask the user once more.");
            }
            var tokenRun = outcome == ElicitationOutcome.Unsupported && !policy.Options.RequireHumanConfirmation && tokens is not null;
            var redeemed = tokenRun && confirm && confirmationToken is { Length: > 0 }
                ? await tokens!.RedeemAsync(confirmationToken, binding, cancellationToken).ConfigureAwait(false)
                : (ApiConfirmationResult?)null;
            if (outcome != ElicitationOutcome.Confirmed && redeemed != ApiConfirmationResult.Valid) {
                // A token is only handed out with a preview, so confirm=true alone can't skip showing the action.
                var issued = tokenRun ? tokens!.Issue(binding) : default;
                return ToJson(new {
                    dry_run = true,
                    action = target,
                    request = $"{plan.Method} {plan.Path}",
                    body = plan.Body,
                    confirmation_token = tokenRun ? issued.Token : null,
                    expires_at = tokenRun ? issued.ExpiresAt.ToString("O", CultureInfo.InvariantCulture) : null,
                    next_step = outcome == ElicitationOutcome.Declined ? "The user declined. Nothing ran."
                        : outcome == ElicitationOutcome.Failed ? PromptFailed
                        : policy.Options.RequireHumanConfirmation || tokens is null ? NoHumanConfirmation
                        : redeemed is { } failed ? $"{TokenProblem(failed)} {ConfirmHint}"
                        : ConfirmHint
                });
            }
            return await ExecutePlanAsync(client, plan, target, cancellationToken).ConfigureAwait(false);
        }, cancellationToken);
    }

    /// <summary>The plan's summary with the device's name and model, and what the settings it changes are now.</summary>
    internal static async Task<string> DescribeTargetAsync(MerakiClient client, WritePlan plan, CancellationToken cancellationToken) {
        var device = await client.GetCachedAsync(MerakiCacheTier.Entity, $"/devices/{plan.Serial}", null,
            [MerakiCacheTags.Device(plan.Serial)], cancellationToken).ConfigureAwait(false);
        var label = string.Join(", ", new[] { Str(device, "name"), Str(device, "model") }.Where(l => !string.IsNullOrEmpty(l)));
        var target = label.Length == 0 ? plan.Summary : $"{plan.Summary} ({label})";
        if (plan.CurrentPath is null || plan.Body is not JsonObject changes) {
            return target;
        }
        var current = await client.GetAsync(plan.CurrentPath, cancellationToken: cancellationToken).ConfigureAwait(false);
        return $"{target}, now {TrimFields(current, [.. changes.Select(c => c.Key)]).GetRawText()}";
    }

    /// <summary>Runs an approved plan. Callers must have checked policy and obtained the user's approval.</summary>
    private static async Task<string> ExecutePlanAsync(MerakiClient client, WritePlan plan, string target, CancellationToken cancellationToken) {
        var result = await client.WriteAsync(new HttpMethod(plan.Method), plan.Path, plan.Body, cancellationToken: cancellationToken).ConfigureAwait(false);
        await client.InvalidateCacheAfterWriteAsync(CancellationToken.None).ConfigureAwait(false);
        if (plan.Await is { } wait) {
            result = await wait(client, result, cancellationToken).ConfigureAwait(false);
        }
        return RenderData(result, extra: new JsonObject { ["executed"] = true, ["action"] = target });
    }
}
