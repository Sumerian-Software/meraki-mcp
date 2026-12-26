using System.Text;

namespace MerakiMcp.Modules.Mcp;

/// <param name="Toolset">The toolset that enables the tool.</param>
/// <param name="Writes">Hidden in read-only mode.</param>
internal sealed record McpToolInfo(string Toolset, bool Writes);

/// <summary>The toolset each MCP tool belongs to, and which tools a deployment exposes.</summary>
internal sealed class McpToolsets {
    internal const string ToolsetsEnv = "MCP_TOOLSETS";
    internal const string EnabledToolsEnv = "MCP_ENABLED_TOOLS";

    internal const string Core = "core";
    internal const string Api = "api";
    internal const string Organizations = "organizations";
    internal const string Devices = "devices";
    internal const string Clients = "clients";
    internal const string Alerts = "alerts";
    internal const string Config = "config";
    internal const string Monitoring = "monitoring";
    internal const string Logs = "logs";
    internal const string Actions = "actions";

    internal static readonly string[] Defaults = [Core, Api, Organizations, Devices, Clients, Alerts, Config, Monitoring, Logs];
    /// <summary>Reboots, port changes and live tools: only on when MCP_TOOLSETS names them.</summary>
    internal static readonly string[] OptIn = [Actions];
    internal static readonly string[] All = [.. Defaults, .. OptIn];

    internal static readonly IReadOnlyDictionary<string, McpToolInfo> Tools = BuildTools();

    private readonly HashSet<string> _toolsets;
    private readonly HashSet<string>? _enabledTools;

    private McpToolsets(HashSet<string> toolsets, HashSet<string>? enabledTools) {
        _toolsets = toolsets;
        _enabledTools = enabledTools;
    }

    public IReadOnlySet<string> EnabledToolsets => _toolsets;

    public bool IsAllowed(string toolName) =>
        Tools.TryGetValue(toolName, out var info)
        && _toolsets.Contains(info.Toolset)
        && (_enabledTools is null || _enabledTools.Contains(toolName));

    internal static bool IsWrite(string toolName) => Tools.TryGetValue(toolName, out var info) && info.Writes;

    internal static McpToolsets FromConfiguration(IConfiguration configuration) {
        ArgumentNullException.ThrowIfNull(configuration);
        var toolsets = ParseToolsets(configuration[ToolsetsEnv], Defaults);
        var enabled = ParseEnabledTools(configuration[EnabledToolsEnv], toolsets);
        return new McpToolsets(toolsets, enabled);
    }

    private static HashSet<string> ParseToolsets(string? raw, string[] defaults) {
        var names = (raw ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (names.Length == 0) {
            return [.. defaults];
        }
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in names.Select(n => n.ToLowerInvariant())) {
            switch (name) {
                case "all":
                    result.UnionWith(All);
                    break;
                case "default":
                    result.UnionWith(defaults);
                    break;
                default:
                    if (!All.Contains(name, StringComparer.Ordinal)) {
                        throw new InvalidOperationException(
                            $"Unknown toolset '{name}' in {ToolsetsEnv}. Toolsets: {string.Join(", ", All)}; " +
                            "\"default\" adds the default ones and \"all\" every one.");
                    }
                    result.Add(name);
                    break;
            }
        }
        return result;
    }

    private static HashSet<string>? ParseEnabledTools(string? raw, HashSet<string> toolsets) {
        var names = (raw ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (names.Length == 0) {
            return null;
        }
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in names.Select(NormalizeName)) {
            if (!Tools.TryGetValue(name, out var info)) {
                throw new InvalidOperationException(
                    $"{EnabledToolsEnv} names '{name}', which isn't a tool on this server. " +
                    "See docs/MCP-SURFACE.md for the tool list.");
            }
            if (!toolsets.Contains(info.Toolset)) {
                throw new InvalidOperationException(
                    $"{EnabledToolsEnv} names '{name}' from the {info.Toolset} toolset, " +
                    $"which {ToolsetsEnv} doesn't enable.");
            }
            result.Add(name);
        }
        return result;
    }

    internal static string NormalizeName(string name) {
        if (name.StartsWith("meraki_", StringComparison.OrdinalIgnoreCase)) {
            return name.ToLowerInvariant();
        }
        if (name.StartsWith("Meraki", StringComparison.Ordinal)) {
            return ToSnakeCase(name);
        }
        return "meraki_" + ToSnakeCase(name);
    }

    private static string ToSnakeCase(string name) {
        var sb = new StringBuilder(name.Length + 8);
        for (var i = 0; i < name.Length; i++) {
            var c = name[i];
            if (char.IsUpper(c) && i > 0) {
                sb.Append('_');
            }
            sb.Append(char.ToLowerInvariant(c));
        }
        return sb.ToString();
    }

    private static Dictionary<string, McpToolInfo> BuildTools() {
        var tools = new Dictionary<string, McpToolInfo>(StringComparer.Ordinal);
        void Add(string toolset, bool writes, params string[] names) {
            foreach (var name in names) {
                tools["meraki_" + name] = new McpToolInfo(toolset, writes);
            }
        }

        Add(Core, false, "auth_status", "whoami", "sign_out", "clear_cache");
        Add(Api, false, "api_search", "api_describe", "api_get", "api_invoke");
        Add(Organizations, false, "list_organizations", "organization_summary", "list_networks", "get_network");
        Add(Devices, false, "list_devices", "get_device", "list_device_statuses");
        Add(Clients, false, "list_network_clients", "get_client", "find_client");
        Add(Alerts, false, "list_alerts", "get_alert");
        Add(Config, false, "list_ssids", "list_vlans", "list_firewall_rules", "list_switch_ports");
        Add(Monitoring, false, "list_uplinks", "list_uplink_quality", "list_vpn_statuses", "list_switch_port_statuses", "get_device_neighbors", "list_network_events");
        Add(Logs, false, "list_config_changes", "list_availability_changes", "list_firmware_upgrades", "license_overview");
        Add(Actions, true, "reboot_device", "blink_leds", "cable_test", "cycle_switch_ports", "update_switch_port", "ping_from_device");
        return tools;
    }
}
