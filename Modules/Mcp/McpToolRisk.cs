using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using MerakiMcp.Modules.Meraki.Catalog;
using MerakiMcp.Modules.Meraki.RawApi;

namespace MerakiMcp.Modules.Mcp;

/// <summary>What a tool call changes when it is not a read.</summary>
internal enum McpToolTarget {
    Meraki,
    Server
}

internal sealed record McpToolRiskInfo(ApiRiskTier Tier, McpToolTarget Target);

/// <summary>Adds the call's risk tier, what it changes and whether it was only a preview to a tool result's <c>_meta</c>.</summary>
internal static class McpToolRisk {
    internal const string MetaKey = "meraki/risk";

    /// <summary>Every tool that is not read-only, and the read-only tools that are not plain reads.</summary>
    internal static readonly IReadOnlyDictionary<string, McpToolRiskInfo> Tools = BuildTools();

    private static Dictionary<string, McpToolRiskInfo> BuildTools() {
        var tools = new Dictionary<string, McpToolRiskInfo>(StringComparer.Ordinal);
        void Add(ApiRiskTier tier, McpToolTarget target, params string[] names) {
            foreach (var name in names) {
                tools["meraki_" + name] = new McpToolRiskInfo(tier, target);
            }
        }

        Add(ApiRiskTier.Write, McpToolTarget.Meraki, "sign_out", "update_switch_port");
        Add(ApiRiskTier.SideEffect, McpToolTarget.Meraki, "blink_leds", "ping_from_device", "cable_test", "cycle_switch_ports", "reboot_device");
        Add(ApiRiskTier.Destructive, McpToolTarget.Meraki, "api_invoke");
        Add(ApiRiskTier.Write, McpToolTarget.Server, "clear_cache");
        return tools;
    }

    internal static void Annotate(CallToolResult result, Tool tool, IDictionary<string, JsonElement>? arguments) {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(tool);
        var readOnly = tool.Annotations?.ReadOnlyHint ?? false;
        var risk = new JsonObject {
            ["tier"] = ApiTiers.Name(Tier(result, tool.Name, readOnly, arguments)),
            ["read_only"] = readOnly,
            ["destructive"] = !readOnly && (tool.Annotations?.DestructiveHint ?? true)
        };
        if (Info(tool.Name, readOnly) is { Tier: not (ApiRiskTier.Read or ApiRiskTier.ReadSensitive) } info) {
            risk["changes"] = info.Target switch {
                McpToolTarget.Server => "server",
                _ => "meraki"
            };
        }
        if (tool.Name == ApiRawAccess.InvokeTool && Reported(result)?.DryRun == true) {
            risk["preview"] = true;
        }
        result.Meta ??= [];
        result.Meta[MetaKey] = risk;
    }

    internal static ApiRiskTier Tier(CallToolResult result, string tool, bool readOnly, IDictionary<string, JsonElement>? arguments) {
        if (tool is ApiRawAccess.GetTool or ApiRawAccess.InvokeTool && Reported(result) is { } reported
            && ApiTiers.Parse(reported.Tier) is { } tier) {
            return tier;
        }
        var info = Info(tool, readOnly) ?? new McpToolRiskInfo(ApiRiskTier.Destructive, McpToolTarget.Meraki);
        return info.Tier;
    }

    private static McpToolRiskInfo? Info(string tool, bool readOnly) =>
        Tools.TryGetValue(tool, out var info) ? info
        : readOnly ? new McpToolRiskInfo(ApiRiskTier.Read, McpToolTarget.Meraki)
        : null;

    private static (string? Tier, bool DryRun)? Reported(CallToolResult result) {
        if (result.Content.FirstOrDefault() is not TextContentBlock { Text: { } text }) {
            return null;
        }
        try {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) {
                return null;
            }
            var tier = root.TryGetProperty("tier", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
            var dryRun = root.TryGetProperty("dry_run", out var d) && d.ValueKind == JsonValueKind.True;
            return (tier, dryRun);
        } catch (JsonException) {
            return null;
        }
    }
}
