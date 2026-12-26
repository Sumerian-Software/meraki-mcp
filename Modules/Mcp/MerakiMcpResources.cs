using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using MerakiMcp.Modules.Common.Models;
using MerakiMcp.Modules.Meraki.Caching;
using MerakiMcp.Modules.Meraki.RawApi;
using MerakiMcp.Modules.Meraki.Services;

namespace MerakiMcp.Modules.Mcp;

/// <summary>MCP resource templates for Meraki networks and devices, gated by <see cref="McpToolsets"/>.</summary>
[McpServerResourceType]
internal sealed class MerakiMcpResources {
    internal const string NetworkTemplate = NetworkPrefix + "{network_id}";
    internal const string DeviceTemplate = DevicePrefix + "{serial}";
    internal const string NetworkName = "network";
    internal const string DeviceName = "device";
    private const string NetworkPrefix = "meraki://networks/";
    private const string DevicePrefix = "meraki://devices/";

    internal static readonly IReadOnlyDictionary<string, string> ResourceToolsets =
        new Dictionary<string, string>(StringComparer.Ordinal) {
            [NetworkName] = McpToolsets.Organizations,
            [DeviceName] = McpToolsets.Devices
        };

    internal static bool IsNameAllowed(string? name, McpToolsets toolsets) =>
        name is not null
        && ResourceToolsets.TryGetValue(name, out var required)
        && toolsets.EnabledToolsets.Contains(required);

    internal static bool IsUriAllowed(string? uri, McpToolsets toolsets) =>
        RequiredToolsetForUri(uri) is { } required && toolsets.EnabledToolsets.Contains(required);

    internal static string? RequiredToolsetForUri(string? uri) =>
        uri is null ? null
        : uri.StartsWith(NetworkPrefix, StringComparison.Ordinal) ? McpToolsets.Organizations
        : uri.StartsWith(DevicePrefix, StringComparison.Ordinal) ? McpToolsets.Devices
        : null;

    internal static string NetworkUri(string networkId) => NetworkPrefix + networkId;

    internal static string DeviceUri(string serial) => DevicePrefix + serial.ToUpperInvariant();

    [McpServerResource(UriTemplate = NetworkTemplate, Name = NetworkName, Title = "Meraki Network", MimeType = "application/json")]
    [Description("Read a Meraki network by id.")]
    public static Task<ResourceContents> ReadNetwork(
        MerakiClientFactory clientFactory,
        IHttpContextAccessor? httpContextAccessor,
        AppConfig appConfig,
        string network_id,
        CancellationToken cancellationToken) =>
        ReadAsync(clientFactory, httpContextAccessor, appConfig, NetworkPrefix + network_id, cancellationToken);

    [McpServerResource(UriTemplate = DeviceTemplate, Name = DeviceName, Title = "Meraki Device", MimeType = "application/json")]
    [Description("Read a Meraki device by serial.")]
    public static Task<ResourceContents> ReadDevice(
        MerakiClientFactory clientFactory,
        IHttpContextAccessor? httpContextAccessor,
        AppConfig appConfig,
        string serial,
        CancellationToken cancellationToken) =>
        ReadAsync(clientFactory, httpContextAccessor, appConfig, DevicePrefix + serial, cancellationToken);

    /// <summary>Reads the record a resource URI names, which also proves the signed-in user can see it.</summary>
    internal static async Task<ResourceContents> ReadAsync(
        MerakiClientFactory clientFactory, IHttpContextAccessor? httpContextAccessor, AppConfig appConfig, string uri,
        CancellationToken cancellationToken) {
        var (canonical, endpoint, tag) = Target(uri);
        var client = await clientFactory.CreateClientAsync(httpContextAccessor?.HttpContext, cancellationToken).ConfigureAwait(false)
            ?? throw new McpException($"Authentication required. Sign in at {MerakiMcpConstants.GetLoginUrl(appConfig)}");
        try {
            var data = await client.GetCachedAsync(MerakiCacheTier.Entity, endpoint, null, [tag], cancellationToken).ConfigureAwait(false);
            var node = JsonSerializer.SerializeToNode(data);
            ApiRedactor.Redact(node);
            return new TextResourceContents {
                Uri = canonical,
                MimeType = "application/json",
                Text = ApiOutputLimiter.Render(new JsonObject { ["data"] = node }, "data")
            };
        } catch (MerakiApiException ex) {
            throw new McpException($"Meraki error: {ex.Message}");
        } catch (UnauthorizedAccessException) {
            throw new McpException($"Authentication required. Sign in at {MerakiMcpConstants.GetLoginUrl(appConfig)}");
        }
    }

    internal static (string Uri, string Endpoint, string Tag) Target(string uri) {
        try {
            if (uri.StartsWith(NetworkPrefix, StringComparison.Ordinal)) {
                var network = MerakiMcpTools.Id(uri[NetworkPrefix.Length..], "network_id");
                return (NetworkUri(network), $"/networks/{network}", MerakiCacheTags.Network(network));
            }
            if (uri.StartsWith(DevicePrefix, StringComparison.Ordinal)) {
                var serial = MerakiMcpTools.Serial(uri[DevicePrefix.Length..]);
                return (DeviceUri(serial), $"/devices/{serial}", MerakiCacheTags.Device(serial));
            }
        } catch (ToolInputException ex) {
            throw new McpException(ex.Message);
        }
        throw new McpException($"Resource '{uri}' is not available on this deployment.");
    }
}
