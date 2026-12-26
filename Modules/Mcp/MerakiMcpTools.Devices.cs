using System.ComponentModel;
using ModelContextProtocol.Server;
using MerakiMcp.Modules.Common.Models;
using MerakiMcp.Modules.Meraki.Caching;
using MerakiMcp.Modules.Meraki.Services;

namespace MerakiMcp.Modules.Mcp;

internal partial class MerakiMcpTools {

    private static readonly string[] DeviceFields = [
        "serial", "name", "model", "productType", "networkId", "mac", "lanIp", "firmware", "address", "tags", "notes", "configurationUpdatedAt"
    ];
    private static readonly string[] DeviceStatusFields = [
        "serial", "name", "model", "productType", "networkId", "status", "lastReportedAt", "publicIp", "lanIp", "gateway", "ipType", "tags", "components"
    ];
    private static readonly string[] DeviceStatuses = ["online", "alerting", "offline", "dormant"];

    [McpServerTool(ReadOnly = true, Idempotent = true, OpenWorld = true)]
    [Description("List an organization's Meraki devices (inventory in networks): serial, name, model, network, firmware and addresses. Use meraki_list_device_statuses for what is online.")]
    public static Task<string> MerakiListDevices(
        MerakiClientFactory clientFactory,
        IHttpContextAccessor? httpContextAccessor,
        AppConfig appConfig,
        [Description(OrganizationHint)] string? organization_id = null,
        [Description("Optional comma-separated network ids")] string? network_ids = null,
        [Description("Optional comma-separated product types: appliance, switch, wireless, camera, sensor, cellularGateway, systemsManager, campusGateway, wirelessController, secureConnect")] string? product_types = null,
        [Description("Optional name, or part of it")] string? name = null,
        [Description("Optional model, or part of it, e.g. MX68 or MR")] string? model = null,
        [Description("Optional MAC address, or part of it")] string? mac = null,
        [Description(LimitHint)] int limit = DefaultListLimit,
        CancellationToken cancellationToken = default) {
        var max = Limit(limit);
        var query = new MerakiQuery()
            .AddArray("networkIds", Ids(network_ids, "network_ids"))
            .AddArray("productTypes", Choices(product_types, "product_types", ProductTypes))
            .Add("name", Blank(name))
            .Add("model", Blank(model))
            .Add("mac", Blank(mac));
        return WithClient(clientFactory, httpContextAccessor, appConfig, async client => {
            var rows = await OrganizationRowsAsync(client, organization_id, "devices", query, max, MaxListLimit, cancellationToken).ConfigureAwait(false);
            return RenderRows("devices", rows, DeviceFields);
        }, cancellationToken);
    }

    [McpServerTool(ReadOnly = true, Idempotent = true, OpenWorld = true)]
    [Description("Get one Meraki device by serial: name, model, network, address, LAN IP, firmware and tags.")]
    public static Task<string> MerakiGetDevice(
        MerakiClientFactory clientFactory,
        IHttpContextAccessor? httpContextAccessor,
        AppConfig appConfig,
        [Description(SerialHint)] string serial,
        CancellationToken cancellationToken = default) {
        var id = Serial(serial);
        return WithClient(clientFactory, httpContextAccessor, appConfig, async client => {
            var data = await client.GetCachedAsync(
                MerakiCacheTier.Entity, $"/devices/{id}", null, [MerakiCacheTags.Device(id)], cancellationToken).ConfigureAwait(false);
            return RenderData(data);
        }, cancellationToken);
    }

    [McpServerTool(ReadOnly = true, Idempotent = true, OpenWorld = true)]
    [Description("List device status (online, alerting, offline, dormant) with when each last reported and its addresses. Pass statuses=offline,alerting to find problems.")]
    public static Task<string> MerakiListDeviceStatuses(
        MerakiClientFactory clientFactory,
        IHttpContextAccessor? httpContextAccessor,
        AppConfig appConfig,
        [Description(OrganizationHint)] string? organization_id = null,
        [Description("Optional comma-separated network ids")] string? network_ids = null,
        [Description("Optional comma-separated statuses: online, alerting, offline, dormant")] string? statuses = null,
        [Description("Optional comma-separated product types: appliance, switch, wireless, camera, sensor, cellularGateway, systemsManager, campusGateway, wirelessController, secureConnect")] string? product_types = null,
        [Description("Optional comma-separated serials")] string? serials = null,
        [Description(LimitHint)] int limit = DefaultListLimit,
        CancellationToken cancellationToken = default) {
        var max = Limit(limit);
        var query = new MerakiQuery()
            .AddArray("networkIds", Ids(network_ids, "network_ids"))
            .AddArray("statuses", Choices(statuses, "statuses", DeviceStatuses))
            .AddArray("productTypes", Choices(product_types, "product_types", ProductTypes))
            .AddArray("serials", Csv(serials)?.ConvertAll(Serial));
        return WithClient(clientFactory, httpContextAccessor, appConfig, async client => {
            var rows = await OrganizationRowsAsync(client, organization_id, "devices/statuses", query, max, MaxListLimit, cancellationToken).ConfigureAwait(false);
            return RenderRows("devices", rows, DeviceStatusFields);
        }, cancellationToken);
    }
}
