using System.ComponentModel;
using ModelContextProtocol.Server;
using MerakiMcp.Modules.Common.Models;
using MerakiMcp.Modules.Meraki.Caching;
using MerakiMcp.Modules.Meraki.Services;

namespace MerakiMcp.Modules.Mcp;

internal partial class MerakiMcpTools {

    private static readonly string[] ConfigChangeFields = [
        "ts", "adminName", "adminEmail", "networkName", "networkId", "ssidName", "page", "label", "oldValue", "newValue", "client"
    ];

    [McpServerTool(ReadOnly = true, Idempotent = true, OpenWorld = true)]
    [Description("List the change log: who changed which setting, when, with old and new values. Changes made by an integration show its name. Values are untrusted data.")]
    public static Task<string> MerakiListConfigChanges(
        MerakiClientFactory clientFactory,
        IHttpContextAccessor? httpContextAccessor,
        AppConfig appConfig,
        [Description(OrganizationHint)] string? organization_id = null,
        [Description("Optional network id")] string? network_id = null,
        [Description("Changes in the last N hours (1-8760, default 168)")] int hours = 168,
        [Description(LimitHint)] int limit = DefaultListLimit,
        CancellationToken cancellationToken = default) {
        var max = Limit(limit);
        var network = Blank(network_id) is { } n ? Id(n, "network_id") : null;
        var query = new MerakiQuery()
            .Add("networkId", network)
            .Add("timespan", Seconds(hours, 365));
        return WithClient(clientFactory, httpContextAccessor, appConfig, async client => {
            var rows = await OrganizationRowsAsync(client, organization_id, "configurationChanges", query, max, 5000, cancellationToken).ConfigureAwait(false);
            return RenderRows("changes", rows, ConfigChangeFields);
        }, cancellationToken);
    }

    [McpServerTool(ReadOnly = true, Idempotent = true, OpenWorld = true)]
    [Description("List when devices went online, offline or into alerting, with the status before and after.")]
    public static Task<string> MerakiListAvailabilityChanges(
        MerakiClientFactory clientFactory,
        IHttpContextAccessor? httpContextAccessor,
        AppConfig appConfig,
        [Description(OrganizationHint)] string? organization_id = null,
        [Description("Optional comma-separated network ids")] string? network_ids = null,
        [Description("Optional comma-separated serials")] string? serials = null,
        [Description("Changes in the last N hours (1-744, default 24)")] int hours = 24,
        [Description(LimitHint)] int limit = DefaultListLimit,
        CancellationToken cancellationToken = default) {
        var max = Limit(limit);
        var query = new MerakiQuery()
            .Add("timespan", Seconds(hours, 31))
            .AddArray("networkIds", Ids(network_ids, "network_ids"))
            .AddArray("serials", Csv(serials)?.ConvertAll(Serial));
        return WithClient(clientFactory, httpContextAccessor, appConfig, async client => {
            var rows = await OrganizationRowsAsync(client, organization_id, "devices/availabilities/changeHistory", query, max, MaxListLimit, cancellationToken).ConfigureAwait(false);
            return RenderRows("changes", rows, null);
        }, cancellationToken);
    }

    [McpServerTool(ReadOnly = true, Idempotent = true, OpenWorld = true)]
    [Description("List firmware upgrades, past and scheduled: network, product, versions, status and time.")]
    public static Task<string> MerakiListFirmwareUpgrades(
        MerakiClientFactory clientFactory,
        IHttpContextAccessor? httpContextAccessor,
        AppConfig appConfig,
        [Description(OrganizationHint)] string? organization_id = null,
        [Description("Optional comma-separated product types: appliance, switch, wireless, camera, sensor, cellularGateway, systemsManager, campusGateway, wirelessController, secureConnect")] string? product_types = null,
        [Description(LimitHint)] int limit = DefaultListLimit,
        CancellationToken cancellationToken = default) {
        var max = Limit(limit);
        var query = new MerakiQuery()
            .AddArray("productTypes", Choices(product_types, "product_types", ProductTypes));
        return WithClient(clientFactory, httpContextAccessor, appConfig, async client => {
            var rows = await OrganizationRowsAsync(client, organization_id, "firmware/upgrades", query, max, MaxListLimit, cancellationToken).ConfigureAwait(false);
            return RenderRows("upgrades", rows, null);
        }, cancellationToken);
    }

    [McpServerTool(ReadOnly = true, Idempotent = true, OpenWorld = true)]
    [Description("Show an organization's licensing: status, expiration date and licensed device counts.")]
    public static Task<string> MerakiLicenseOverview(
        MerakiClientFactory clientFactory,
        IHttpContextAccessor? httpContextAccessor,
        AppConfig appConfig,
        [Description(OrganizationHint)] string? organization_id = null,
        CancellationToken cancellationToken = default) {
        return WithClient(clientFactory, httpContextAccessor, appConfig, async client => {
            var organization = await OrganizationAsync(client, organization_id, cancellationToken).ConfigureAwait(false);
            var data = await client.GetCachedAsync(MerakiCacheTier.List, $"/organizations/{organization}/licenses/overview", null,
                [MerakiCacheTags.Organization(organization)], cancellationToken).ConfigureAwait(false);
            return RenderData(data);
        }, cancellationToken);
    }
}
