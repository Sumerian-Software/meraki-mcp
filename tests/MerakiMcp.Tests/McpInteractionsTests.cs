using System.IO.Pipelines;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using MerakiMcp.Modules.Mcp;
using MerakiMcp.Modules.Meraki.RawApi;
using MerakiMcp.Tests.TestDoubles;
using Xunit;

namespace MerakiMcp.Tests;

public sealed class McpInteractionsTests {
    [Fact]
    public void ReportProgress_handles_null_and_emits_values() {
        McpInteractions.ReportProgress(null, 1, 2, "ignored");

        var events = new List<ProgressNotificationValue>();
        var reporter = new SynchronousProgress(events.Add);
        McpInteractions.ReportProgress(reporter, 2, 5, "Step 2");

        var reported = Assert.Single(events);
        Assert.Equal(2, reported.Progress);
        Assert.Equal(5, reported.Total);
        Assert.Equal("Step 2", reported.Message);
    }

    [Fact]
    public void TryExtractPendingConfirmation_parses_dry_run_envelope_and_ignores_other_json() {
        var dryRun = """{"operation":"POST /devices/{serial}/reboot","tier":"side-effect","reason":"drops the connection","confirmation_token":"tok_abc123"}""";

        Assert.True(McpInteractions.TryExtractPendingConfirmation(dryRun, out var token, out var summary));
        Assert.Equal("tok_abc123", token);
        Assert.Contains("POST /devices/{serial}/reboot", summary, StringComparison.Ordinal);
        Assert.Contains("side-effect", summary, StringComparison.Ordinal);
        Assert.Contains("drops the connection", summary, StringComparison.Ordinal);

        Assert.False(McpInteractions.TryExtractPendingConfirmation("""{"success":true}""", out _, out _));
        Assert.False(McpInteractions.TryExtractPendingConfirmation("not json", out _, out _));
    }

    [Fact]
    public async Task TryConfirmAsync_returns_unsupported_without_server() {
        var outcome = await McpInteractions.TryConfirmAsync(context: null, "Confirm?", () => "", CancellationToken.None);

        Assert.Equal(ElicitationOutcome.Unsupported, outcome);
    }

    private sealed class SynchronousProgress(Action<ProgressNotificationValue> onReport) : IProgress<ProgressNotificationValue> {
        public void Report(ProgressNotificationValue value) => onReport(value);
    }

    [Theory]
    [InlineData("2025-06-18", "throw", false)]
    [InlineData("2025-06-18", "cancel", false)]
    [InlineData("2025-06-18", "accept", true)]
    [InlineData("2026-07-28", "throw", false)]
    [InlineData("2026-07-28", "cancel", false)]
    [InlineData("2026-07-28", "accept", true)]
    public async Task An_action_runs_only_when_the_client_prompt_is_accepted(string protocol, string answer, bool runs) {
        var meraki = new FakeDashboard();
        var (fixture, _) = await MerakiTestHelpers.SignedInAsync(meraki);
        await using var disposing = fixture;
        var tokens = MerakiTestHelpers.ConfirmationTokens();
        var tool = McpServerTool.Create(
            async (RequestContext<CallToolRequestParams> context, CancellationToken ct) => await MerakiMcpTools.MerakiRebootDevice(
                fixture.Factory, fixture.ContextAccessor, fixture.Config, new ApiPolicy(new ApiPolicyOptions()), FakeDashboard.Serial,
                confirm: true, tokens: tokens, context: context, cancellationToken: ct),
            new McpServerToolCreateOptions { Name = "reboot" });
        var toServer = new Pipe();
        var toClient = new Pipe();
        await using var server = McpServer.Create(
            new StreamServerTransport(toServer.Reader.AsStream(), toClient.Writer.AsStream()), new McpServerOptions { ToolCollection = [tool] });
        _ = server.RunAsync();
        await using var client = await McpClient.CreateAsync(
            new StreamClientTransport(toServer.Writer.AsStream(), toClient.Reader.AsStream()),
            new McpClientOptions {
                ProtocolVersion = protocol,
                Capabilities = new ClientCapabilities { Elicitation = new ElicitationCapability { Form = new() } },
                Handlers = new McpClientHandlers {
                    ElicitationHandler = (_, _) => answer switch {
                        "throw" => throw new InvalidOperationException("dialog closed"),
                        "cancel" => ValueTask.FromResult(new ElicitResult { Action = "cancel" }),
                        _ => ValueTask.FromResult(new ElicitResult { Action = "accept" })
                    }
                }
            });

        try {
            await client.CallToolAsync("reboot").AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        } catch (InvalidOperationException) when (answer == "throw" && protocol == "2026-07-28") {
        }

        Assert.Equal(runs ? 1 : 0, meraki.Writes.Count);
    }

    [Fact]
    public void A_body_too_long_to_show_in_full_does_not_fit_the_prompt() {
        Assert.True(McpInteractions.FitsPrompt("""{"body":{"cmd":"whoami"}}"""));
        Assert.False(McpInteractions.FitsPrompt("""{"body":{"cmd":"whoami"},"truncated":"cut"}"""));
        Assert.False(McpInteractions.FitsPrompt(JsonSerializer.Serialize(new { body = new string('x', McpInteractions.MaxPromptBodyChars + 1) })));
    }
}
