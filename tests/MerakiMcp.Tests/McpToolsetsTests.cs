using System.Reflection;
using System.Text;
using Microsoft.Extensions.Configuration;
using ModelContextProtocol.Server;
using MerakiMcp.Modules.Mcp;
using Xunit;

namespace MerakiMcp.Tests;

public class McpToolsetsTests {
    private static McpToolsets Parse(string? toolsets = null, string? enabled = null) =>
        McpToolsets.FromConfiguration(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
            [McpToolsets.ToolsetsEnv] = toolsets,
            [McpToolsets.EnabledToolsEnv] = enabled
        }).Build());

    internal static IEnumerable<(MethodInfo Method, string Name, McpServerToolAttribute Tool)> ToolMethods() =>
        typeof(MerakiMcpTools).GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Select(m => (Method: m, Tool: m.GetCustomAttribute<McpServerToolAttribute>()))
            .Where(t => t.Tool is not null)
            .Select(t => (t.Method, t.Tool!.Name ?? SnakeCase(t.Method.Name), t.Tool!));

    private static string SnakeCase(string name) {
        var sb = new StringBuilder();
        foreach (var c in name) {
            if (char.IsUpper(c) && sb.Length > 0) {
                sb.Append('_');
            }
            sb.Append(char.ToLowerInvariant(c));
        }
        return sb.ToString();
    }

    [Fact]
    public void Every_tool_has_a_toolset_and_every_toolset_entry_is_a_tool() {
        var tools = ToolMethods().Select(t => t.Name).ToHashSet();

        Assert.DoesNotContain(tools, t => !McpToolsets.Tools.ContainsKey(t));
        Assert.DoesNotContain(McpToolsets.Tools.Keys, t => !tools.Contains(t));
    }

    [Fact]
    public void Write_tools_are_annotated_as_writes_and_reads_as_read_only() {
        var tools = ToolMethods().ToList();

        Assert.All(tools.Where(t => McpToolsets.IsWrite(t.Name)), t => Assert.False(t.Tool.ReadOnly, t.Name));
        Assert.All(tools.Where(t => t.Tool.ReadOnly), t => Assert.False(McpToolsets.IsWrite(t.Name), t.Name));
        var writesToMeraki = tools.Where(t => !t.Tool.ReadOnly && t.Tool.OpenWorld).Select(t => t.Name).ToHashSet();
        Assert.Equal(
            writesToMeraki.Except(["meraki_api_invoke", "meraki_sign_out"]).Order(StringComparer.Ordinal),
            McpToolsets.Tools.Where(t => t.Value.Writes).Select(t => t.Key).Order(StringComparer.Ordinal));
        Assert.False(McpToolsets.IsWrite("meraki_sign_out"));
        Assert.True(tools.Single(t => t.Name == "meraki_cycle_switch_ports").Tool.Destructive);
        Assert.True(tools.Single(t => t.Name == "meraki_reboot_device").Tool.Destructive);
        Assert.False(tools.Single(t => t.Name == "meraki_blink_leds").Tool.Destructive);
    }

    [Fact]
    public void Defaults_leave_out_actions() {
        var toolsets = Parse();

        Assert.Equal(McpToolsets.Defaults.Order(StringComparer.Ordinal), toolsets.EnabledToolsets.Order(StringComparer.Ordinal));
        Assert.True(toolsets.IsAllowed("meraki_list_devices"));
        Assert.True(toolsets.IsAllowed("meraki_list_alerts"));
        Assert.True(toolsets.IsAllowed("meraki_api_get"));
        Assert.False(toolsets.IsAllowed("meraki_cycle_switch_ports"));
        Assert.False(toolsets.IsAllowed("meraki_reboot_device"));
        Assert.False(toolsets.IsAllowed("meraki_setup"));
    }

    [Theory]
    [InlineData("default,actions", "meraki_ping_from_device", true)]
    [InlineData("default,actions", "meraki_list_devices", true)]
    [InlineData("actions", "meraki_list_devices", false)]
    [InlineData(" Devices , CORE ", "meraki_auth_status", true)]
    [InlineData(" Devices , CORE ", "meraki_list_alerts", false)]
    [InlineData("all", "meraki_cable_test", true)]
    public void Opt_in_toolsets_add_their_tools(string toolsets, string tool, bool allowed) =>
        Assert.Equal(allowed, Parse(toolsets).IsAllowed(tool));

    [Fact]
    public void An_unknown_toolset_fails() {
        var ex = Assert.Throws<InvalidOperationException>(() => Parse("core,invoices"));

        Assert.Contains("Unknown toolset 'invoices'", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Enabled_tools_narrow_the_enabled_toolsets() {
        var toolsets = Parse(enabled: "meraki_list_devices, GetDevice, auth_status");

        Assert.True(toolsets.IsAllowed("meraki_list_devices"));
        Assert.True(toolsets.IsAllowed("meraki_get_device"));
        Assert.True(toolsets.IsAllowed("meraki_auth_status"));
        Assert.False(toolsets.IsAllowed("meraki_get_alert"));
    }

    [Fact]
    public void Enabled_tools_must_exist_and_be_in_an_enabled_toolset() {
        var removed = Assert.Throws<InvalidOperationException>(() => Parse(enabled: "meraki_run_command"));
        var optIn = Assert.Throws<InvalidOperationException>(() => Parse(enabled: "meraki_cycle_switch_ports"));

        Assert.Contains("isn't a tool", removed.Message, StringComparison.Ordinal);
        Assert.Contains("actions", optIn.Message, StringComparison.Ordinal);
        Assert.True(Parse("default,actions", "meraki_cycle_switch_ports").IsAllowed("meraki_cycle_switch_ports"));
    }
}
