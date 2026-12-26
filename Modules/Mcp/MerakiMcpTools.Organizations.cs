using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Server;
using MerakiMcp.Modules.Common.Models;
using MerakiMcp.Modules.Meraki.Caching;
using MerakiMcp.Modules.Meraki.Services;

namespace MerakiMcp.Modules.Mcp;

internal partial class MerakiMcpTools {

    private static readonly string[] OrganizationFields = ["id", "name", "url", "api", "licensing", "cloud"];
    private static readonly string[] NetworkFields = ["id", "organizationId", "name", "productTypes", "timeZone", "tags", "notes", "isBoundToConfigTemplate", "url"];

    internal static readonly string[] ProductTypes = [
        "appliance", "switch", "wireless", "camera", "sensor", "cellularGateway", "systemsManager", "campusGateway", "wirelessController", "secureConnect"
    ];

    [McpServerTool(ReadOnly = true, Idempotent = true, OpenWorld = true)]
    [Description("List the Meraki organizations this sign-in covers, with their ids. Start here when you need an organization_id.")]
    public static Task<string> MerakiListOrganizations(
        MerakiClientFactory clientFactory,
        IHttpContextAccessor? httpContextAccessor,
        AppConfig appConfig,
        CancellationToken cancellationToken = default) {
        return WithClient(clientFactory, httpContextAccessor, appConfig, async client => {
            var data = await client.GetCachedAsync(
                MerakiCacheTier.Reference, "/organizations", null, [MerakiCacheTags.Organizations], cancellationToken).ConfigureAwait(false);
            return RenderAll("organizations", data, OrganizationFields);
        }, cancellationToken);
    }

    [McpServerTool(ReadOnly = true, Idempotent = true, OpenWorld = true)]
    [Description("Health of an organization, or some of its networks, in one call: devices online, alerting, offline and dormant, and active alerts by severity. Good first look before listing devices or alerts.")]
    public static Task<string> MerakiOrganizationSummary(
        MerakiClientFactory clientFactory,
        IHttpContextAccessor? httpContextAccessor,
        AppConfig appConfig,
        [Description(OrganizationHint)] string? organization_id = null,
        [Description("Optional network id to narrow to")] string? network_id = null,
        CancellationToken cancellationToken = default) {
        var network = Blank(network_id) is { } n ? Id(n, "network_id") : null;
        return WithClient(clientFactory, httpContextAccessor, appConfig, async client => {
            var organization = await OrganizationAsync(client, organization_id, cancellationToken).ConfigureAwait(false);
            string[] tags = [MerakiCacheTags.Organization(organization)];
            var devices = client.GetCachedAsync(MerakiCacheTier.List, $"/organizations/{organization}/devices/statuses/overview",
                new MerakiQuery().AddArray("networkIds", network is null ? null : [network]), tags, cancellationToken);
            var alerts = client.GetCachedAsync(MerakiCacheTier.List, $"/organizations/{organization}/assurance/alerts/overview",
                new MerakiQuery().Add("active", true).Add("networkId", network), tags, cancellationToken);
            await Task.WhenAll(devices, alerts).ConfigureAwait(false);
            return ToJson(new {
                organization_id = organization,
                network_id = network,
                devices = Counts(await devices.ConfigureAwait(false)),
                active_alerts = Counts(await alerts.ConfigureAwait(false))
            });
        }, cancellationToken);
    }

    [McpServerTool(ReadOnly = true, Idempotent = true, OpenWorld = true)]
    [Description("List an organization's networks (sites) with their ids, product types and tags. Filter by name, tag or product type.")]
    public static Task<string> MerakiListNetworks(
        MerakiClientFactory clientFactory,
        IHttpContextAccessor? httpContextAccessor,
        AppConfig appConfig,
        [Description(OrganizationHint)] string? organization_id = null,
        [Description("Optional case-insensitive substring of the network name")] string? search = null,
        [Description("Optional comma-separated tags; a network with any of them matches")] string? tags = null,
        [Description("Optional comma-separated product types: appliance, switch, wireless, camera, sensor, cellularGateway, systemsManager, campusGateway, wirelessController, secureConnect")] string? product_types = null,
        [Description(LimitHint)] int limit = DefaultListLimit,
        CancellationToken cancellationToken = default) {
        var max = Limit(limit);
        var needle = Blank(search);
        var tagList = Csv(tags);
        var query = new MerakiQuery()
            .AddArray("productTypes", Choices(product_types, "product_types", ProductTypes))
            .AddArray("tags", tagList)
            .Add("tagsFilterType", tagList is null ? null : "withAnyTags");
        return WithClient(clientFactory, httpContextAccessor, appConfig, async client => {
            var rows = await OrganizationRowsAsync(client, organization_id, "networks", query, max, MaxListLimit, cancellationToken, needle is null ? null : n => Contains(Str(n, "name"), needle)).ConfigureAwait(false);
            return RenderRows("networks", rows, NetworkFields);
        }, cancellationToken);
    }

    [McpServerTool(ReadOnly = true, Idempotent = true, OpenWorld = true)]
    [Description("Get one Meraki network by id: name, organization, product types, time zone, tags and notes.")]
    public static Task<string> MerakiGetNetwork(
        MerakiClientFactory clientFactory,
        IHttpContextAccessor? httpContextAccessor,
        AppConfig appConfig,
        [Description("Network id")] string network_id,
        CancellationToken cancellationToken = default) {
        var id = Id(network_id, "network_id");
        return WithClient(clientFactory, httpContextAccessor, appConfig, async client => {
            var data = await client.GetCachedAsync(
                MerakiCacheTier.Entity, $"/networks/{id}", null, [MerakiCacheTags.Network(id)], cancellationToken).ConfigureAwait(false);
            return RenderData(data, NetworkFields);
        }, cancellationToken);
    }

    private static JsonNode? Counts(JsonElement overview) =>
        overview.ValueKind == JsonValueKind.Object && overview.TryGetProperty("counts", out var counts) ? JsonSerializer.SerializeToNode(counts) : null;
}
