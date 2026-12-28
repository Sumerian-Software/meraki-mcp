using Microsoft.Extensions.Configuration;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using MerakiMcp.Modules.Mcp;
using Xunit;

namespace MerakiMcp.Tests;

public sealed class McpPromptsAndResourcesTests {
    private static McpToolsets Toolsets(string? toolsets = null) =>
        McpToolsets.FromConfiguration(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
            [McpToolsets.ToolsetsEnv] = toolsets
        }).Build());

    [Theory]
    [InlineData(null, MerakiMcpPrompts.TriageAlertsName, true)]
    [InlineData(null, MerakiMcpPrompts.NetworkHealthCheckName, true)]
    [InlineData("core,devices", MerakiMcpPrompts.TriageAlertsName, false)]
    [InlineData("devices,clients,monitoring", MerakiMcpPrompts.TroubleshootClientName, true)]
    [InlineData("devices,clients", MerakiMcpPrompts.TroubleshootClientName, false)]
    [InlineData("logs", MerakiMcpPrompts.ConfigChangeReviewName, true)]
    [InlineData("devices,monitoring", MerakiMcpPrompts.WanOutageReviewName, false)]
    [InlineData("organizations,devices,logs", MerakiMcpPrompts.PsaTicketNoteName, true)]
    [InlineData(null, "triage_device", false)]
    public void Prompts_follow_their_toolsets(string? toolsets, string prompt, bool allowed) =>
        Assert.Equal(allowed, MerakiMcpPrompts.IsAllowed(prompt, Toolsets(toolsets)));

    [Fact]
    public void Prompts_that_read_untrusted_text_say_so_and_never_ask_for_changes() {
        string[] reviews = [
            MerakiMcpPrompts.BuildTriageAlertsPrompt(null, null),
            MerakiMcpPrompts.BuildNetworkHealthCheckPrompt("N_1"),
            MerakiMcpPrompts.BuildConfigChangeReviewPrompt(null, 24)
        ];

        Assert.All(reviews, r => Assert.Contains("untrusted data", r, StringComparison.Ordinal));
        Assert.All(reviews, r => Assert.Contains("Don't change anything", r, StringComparison.Ordinal));
        Assert.Contains("explicit approval", MerakiMcpPrompts.BuildTroubleshootClientPrompt("N_1", "k1", "slow"), StringComparison.Ordinal);
    }

    [Fact]
    public void Triage_passes_only_the_filters_it_was_given() {
        Assert.Contains("with severity=\"critical\" and network_id=\"N_1\"", MerakiMcpPrompts.BuildTriageAlertsPrompt(" critical ", "N_1"), StringComparison.Ordinal);
        Assert.DoesNotContain("severity=", MerakiMcpPrompts.BuildTriageAlertsPrompt(null, " "), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("meraki://networks/N_1", null, true)]
    [InlineData("meraki://devices/Q2XX-XXXX-XXXX", null, true)]
    [InlineData("meraki://devices/Q2XX-XXXX-XXXX", "core,organizations", false)]
    [InlineData("meraki://networks/N_1", "core,devices", false)]
    [InlineData("meraki://clients/5", "all", false)]
    public void Resource_uris_follow_their_toolsets(string resource, string? toolsets, bool allowed) =>
        Assert.Equal(allowed, MerakiMcpResources.IsUriAllowed(resource, Toolsets(toolsets)));

    [Fact]
    public void Resource_uris_resolve_to_one_record_and_refuse_other_paths() {
        Assert.Equal(("meraki://networks/N_1", "/networks/N_1"), Read("meraki://networks/N_1"));
        Assert.Equal(("meraki://devices/Q2XX-XXXX-XXXX", "/devices/Q2XX-XXXX-XXXX"), Read("meraki://devices/q2xx-xxxx-xxxx"));
        Assert.Throws<McpException>(() => MerakiMcpResources.Target("meraki://networks/N_1/devices"));
        Assert.Throws<McpException>(() => MerakiMcpResources.Target("meraki://networks/../organizations"));
        Assert.Throws<McpException>(() => MerakiMcpResources.Target("meraki://clients/5"));

        static (string, string) Read(string uri) => (MerakiMcpResources.Target(uri).Uri, MerakiMcpResources.Target(uri).Endpoint);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("customer", false)]
    [InlineData("Internal", true)]
    public void Ticket_notes_keep_internal_detail_out_of_customer_notes(string? audience, bool internalNote) {
        var note = MerakiMcpPrompts.BuildPsaTicketNotePrompt("N_1", audience, null);

        Assert.Contains("Never include passwords", note, StringComparison.Ordinal);
        Assert.Equal(internalNote, note.Contains("Technical detail is fine", StringComparison.Ordinal));
        Assert.Equal(!internalNote, note.Contains("Leave out serials", StringComparison.Ordinal));
    }

    [Fact]
    public void Ticket_note_audience_completes() =>
        Assert.Equal(MerakiMcpPrompts.Audiences,
            McpCompletions.Candidates(new PromptReference { Name = MerakiMcpPrompts.PsaTicketNoteName }, "audience", Toolsets()));

    [Fact]
    public void Completion_matches_by_substring() {
        var result = McpCompletions.Match(["error", "warning", "info"], "war");

        Assert.Equal(["warning"], result.Completion.Values);
    }
}
