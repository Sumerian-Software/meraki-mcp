using System.ComponentModel;
using System.Reflection;
using System.Text.RegularExpressions;
using MerakiMcp.Modules.Common.Models;
using MerakiMcp.Modules.Mcp;
using Xunit;

namespace MerakiMcp.Tests;

public partial class ToolNameReferenceTests {
    private const BindingFlags Members =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;

    [GeneratedRegex("meraki_[a-z_]+")]
    private static partial Regex ToolToken();

    private static IEnumerable<(string Source, string Text)> Descriptions() =>
        typeof(MerakiMcpTools).Assembly.GetTypes().SelectMany(type =>
            Described(type.FullName!, type)
                .Concat(type.GetMembers(Members).SelectMany(member =>
                    Described($"{type.Name}.{member.Name}", member)
                        .Concat((member as MethodBase)?.GetParameters()
                            .SelectMany(p => Described($"{type.Name}.{member.Name}({p.Name})", p)) ?? []))));

    private static IEnumerable<(string Source, string Text)> Described(string source, ICustomAttributeProvider target) =>
        target.GetCustomAttributes(typeof(DescriptionAttribute), false)
            .Cast<DescriptionAttribute>()
            .Select(d => (source, d.Description));

    private static IEnumerable<(string Source, string Text)> Instructions() {
        var config = new AppConfig {
            AuthBaseUrl = "http://localhost:3000",
            PublicBaseUrl = "http://localhost:3000",
            Meraki = new MerakiSettings { Url = "https://dashboard.example.com" }
        };
        bool[] flags = [true, false];
        var session =
            from mode in Enum.GetValues<McpHostMode>()
            from authenticated in flags
            from readOnly in flags
            select ($"instructions {mode} auth={authenticated} ro={readOnly}",
                McpSessionInstructions.Build(config, authenticated, mode, readOnly));
        var prompts =
            from item in new (string Name, string Text)[] {
                ("prompt triage_alerts", MerakiMcpPrompts.BuildTriageAlertsPrompt("critical", "N_1")),
                ("prompt network_health_check", MerakiMcpPrompts.BuildNetworkHealthCheckPrompt("N_1")),
                ("prompt troubleshoot_client", MerakiMcpPrompts.BuildTroubleshootClientPrompt("N_1", "k1", "slow")),
                ("prompt wan_outage_review", MerakiMcpPrompts.BuildWanOutageReviewPrompt("N_1", 24)),
                ("prompt config_change_review", MerakiMcpPrompts.BuildConfigChangeReviewPrompt("N_1", 24)),
                ("prompt psa_ticket_note", MerakiMcpPrompts.BuildPsaTicketNotePrompt("N_1", "internal", "outage"))
            }
            select item;
        return session
            .Concat(prompts)
            .Append(("auth required", MerakiMcpConstants.AuthRequiredMessage(config)));
    }

    [Fact]
    public void Descriptions_and_instructions_only_name_registered_tools() {
        var sources = Descriptions().Concat(Instructions()).ToList();

        var unknown = sources
            .SelectMany(s => ToolToken().Matches(s.Text).Select(m => (s.Source, Name: m.Value.TrimEnd('_'))))
            .Where(t => !McpToolsets.Tools.ContainsKey(t.Name))
            .Select(t => $"{t.Source}: {t.Name}")
            .Distinct()
            .ToList();

        Assert.Contains(sources, s => s.Text.Contains("meraki_list_devices", StringComparison.Ordinal));
        Assert.Empty(unknown);
    }
}
