using System.ComponentModel;
using ModelContextProtocol.Server;
using MerakiMcp.Modules.Common.Models;
using MerakiMcp.Modules.Meraki.Caching;
using MerakiMcp.Modules.Meraki.Services;

namespace MerakiMcp.Modules.Mcp;

internal partial class MerakiMcpTools {

    private static readonly string[] SsidFields = [
        "number", "name", "enabled", "visible", "authMode", "encryptionMode", "wpaEncryptionMode", "splashPage", "ipAssignmentMode", "useVlanTagging",
        "defaultVlanId", "bandSelection", "minBitrate", "availableOnAllAps", "availabilityTags", "radiusServers", "lanIsolationEnabled",
        "perClientBandwidthLimitUp", "perClientBandwidthLimitDown"
    ];
    private static readonly string[] VlanFields = [
        "id", "name", "subnet", "applianceIp", "dhcpHandling", "dhcpLeaseTime", "dhcpRelayServerIps", "dnsNameservers", "fixedIpAssignments",
        "reservedIpRanges", "dhcpOptions", "groupPolicyId", "vpnNatSubnet"
    ];
    private static readonly string[] SwitchPortFields = [
        "portId", "name", "enabled", "type", "vlan", "voiceVlan", "allowedVlans", "poeEnabled", "isolationEnabled", "rstpEnabled", "stpGuard",
        "linkNegotiation", "accessPolicyType", "tags", "udld", "portScheduleId"
    ];

    [McpServerTool(ReadOnly = true, Idempotent = true, OpenWorld = true)]
    [Description("List a wireless network's 15 SSID slots: name, whether enabled, authentication, encryption, VLAN and splash page. Pre-shared keys are never returned.")]
    public static Task<string> MerakiListSsids(
        MerakiClientFactory clientFactory,
        IHttpContextAccessor? httpContextAccessor,
        AppConfig appConfig,
        [Description("Network id")] string network_id,
        CancellationToken cancellationToken = default) {
        var id = Id(network_id, "network_id");
        return WithClient(clientFactory, httpContextAccessor, appConfig, async client => {
            var data = await client.GetCachedAsync(
                MerakiCacheTier.List, $"/networks/{id}/wireless/ssids", null, [MerakiCacheTags.Network(id)], cancellationToken).ConfigureAwait(false);
            return RenderAll("ssids", data, SsidFields);
        }, cancellationToken);
    }

    [McpServerTool(ReadOnly = true, Idempotent = true, OpenWorld = true)]
    [Description("List the VLANs of a network's security appliance (MX): subnet, appliance IP, DHCP and DNS settings.")]
    public static Task<string> MerakiListVlans(
        MerakiClientFactory clientFactory,
        IHttpContextAccessor? httpContextAccessor,
        AppConfig appConfig,
        [Description("Network id")] string network_id,
        CancellationToken cancellationToken = default) {
        var id = Id(network_id, "network_id");
        return WithClient(clientFactory, httpContextAccessor, appConfig, async client => {
            var data = await client.GetCachedAsync(
                MerakiCacheTier.List, $"/networks/{id}/appliance/vlans", null, [MerakiCacheTags.Network(id)], cancellationToken).ConfigureAwait(false);
            return RenderAll("vlans", data, VlanFields);
        }, cancellationToken);
    }

    [McpServerTool(ReadOnly = true, Idempotent = true, OpenWorld = true)]
    [Description("List a security appliance's outbound layer 3 firewall rules in the order they apply.")]
    public static Task<string> MerakiListFirewallRules(
        MerakiClientFactory clientFactory,
        IHttpContextAccessor? httpContextAccessor,
        AppConfig appConfig,
        [Description("Network id")] string network_id,
        CancellationToken cancellationToken = default) {
        var id = Id(network_id, "network_id");
        return WithClient(clientFactory, httpContextAccessor, appConfig, async client => {
            var data = await client.GetCachedAsync(MerakiCacheTier.List, $"/networks/{id}/appliance/firewall/l3FirewallRules", null,
                [MerakiCacheTags.Network(id)], cancellationToken).ConfigureAwait(false);
            return RenderAll("rules", data.TryGetProperty("rules", out var rules) ? rules : data, null);
        }, cancellationToken);
    }

    [McpServerTool(ReadOnly = true, Idempotent = true, OpenWorld = true)]
    [Description("List how a switch's ports are configured: enabled, access or trunk, VLANs, PoE and STP. Use meraki_list_switch_port_statuses for link state.")]
    public static Task<string> MerakiListSwitchPorts(
        MerakiClientFactory clientFactory,
        IHttpContextAccessor? httpContextAccessor,
        AppConfig appConfig,
        [Description(SerialHint)] string serial,
        CancellationToken cancellationToken = default) {
        var id = Serial(serial);
        return WithClient(clientFactory, httpContextAccessor, appConfig, async client => {
            var data = await client.GetCachedAsync(
                MerakiCacheTier.List, $"/devices/{id}/switch/ports", null, [MerakiCacheTags.Device(id)], cancellationToken).ConfigureAwait(false);
            return RenderAll("ports", data, SwitchPortFields);
        }, cancellationToken);
    }
}
