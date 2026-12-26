using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using MerakiMcp.Modules.Common.Models;
using MerakiMcp.Modules.Meraki.Caching;
using MerakiMcp.Modules.Meraki.RawApi;
using MerakiMcp.Modules.Meraki.Services;

namespace MerakiMcp.Modules.Mcp;

/// <summary>
/// MCP tools. Each tool gets a <see cref="MerakiClient"/> for the caller's Meraki sign-in and renders
/// the trimmed, redacted result.
/// </summary>
internal partial class MerakiMcpTools {
    internal const int DefaultListLimit = 100;
    internal const int MaxListLimit = 1000;
    private const int MaxIdLength = 64;
    private const int MaxOrganizationsNamed = 25;

    private const string OrganizationHint = "Organization id; may be left out when the sign-in covers only one";
    private const string SerialHint = "Device serial, e.g. Q2XX-XXXX-XXXX";
    private const string LimitHint = "Max rows to return (1-1000, default 100)";

    private static readonly JsonSerializerOptions ToolJsonOptions = MerakiMcpConstants.ToolJsonOptions;

    private static string ToJson(object value) => JsonSerializer.Serialize(value, ToolJsonOptions);

    private static async Task<string> WithClient(
        MerakiClientFactory clientFactory, IHttpContextAccessor? httpContextAccessor, AppConfig appConfig,
        Func<MerakiClient, Task<string>> run, CancellationToken cancellationToken) {
        var client = await clientFactory.CreateClientAsync(GetContext(httpContextAccessor), cancellationToken).ConfigureAwait(false);
        if (client is null) {
            return MerakiMcpConstants.AuthRequiredMessage(appConfig);
        }
        try {
            return await run(client).ConfigureAwait(false);
        } catch (UnauthorizedAccessException) {
            return MerakiMcpConstants.AuthRequiredMessage(appConfig);
        } catch (MerakiApiException ex) when (ex.StatusCode == HttpStatusCode.NotFound) {
            throw new ToolInputException($"{ex.Message} Check the id, and that this sign-in covers its organization (meraki_list_organizations).");
        }
    }

    /// <summary>The given organization, or the only one the sign-in covers.</summary>
    internal static async Task<string> OrganizationAsync(MerakiClient client, string? organizationId, CancellationToken cancellationToken) {
        if (Blank(organizationId) is { } given) {
            return Id(given, "organization_id");
        }
        var organizations = Rows(await client.GetCachedAsync(
            MerakiCacheTier.Reference, "/organizations", null, [MerakiCacheTags.Organizations], cancellationToken).ConfigureAwait(false));
        return organizations.Count switch {
            1 when Str(organizations[0], "id") is { } only => Id(only, "organization_id"),
            0 => throw new ToolInputException("this sign-in covers no organization"),
            _ => throw new ToolInputException("organization_id is required, because this sign-in covers several: " +
                string.Join(", ", organizations.Take(MaxOrganizationsNamed).Select(o => $"{Str(o, "id")} ({Str(o, "name")})")) +
                (organizations.Count > MaxOrganizationsNamed ? ", …" : ""))
        };
    }

    /// <summary>Lists rows of an organization endpoint, following pages up to <paramref name="limit"/>.</summary>
    private static async Task<MerakiRows> OrganizationRowsAsync(
        MerakiClient client, string? organizationId, string path, MerakiQuery query, int limit, int maxPerPage,
        CancellationToken cancellationToken, Func<JsonElement, bool>? where = null) {
        var organization = await OrganizationAsync(client, organizationId, cancellationToken).ConfigureAwait(false);
        return await client.GetRowsAsync(MerakiCacheTier.List, $"/organizations/{organization}/{path}", query,
            [MerakiCacheTags.Organization(organization)], limit, maxPerPage, cancellationToken, where).ConfigureAwait(false);
    }

    internal static string RenderRows(
        string key, MerakiRows rows, string[]? fields, JsonObject? extra = null,
        string moreHint = "More rows match: narrow the filters or raise limit.") {
        var envelope = extra ?? [];
        envelope["count"] = rows.Rows.Count;
        if (rows.More) {
            envelope["more_available"] = true;
            envelope["hint"] = moreHint;
        }
        var array = new JsonArray([.. rows.Rows.Select(r => JsonSerializer.SerializeToNode(fields is null ? r : TrimFields(r, fields)))]);
        ApiRedactor.Redact(array);
        envelope[key] = array;
        return ApiOutputLimiter.Render(envelope, key);
    }

    /// <summary>Renders a list Meraki returns whole.</summary>
    private static string RenderAll(string key, JsonElement data, string[]? fields, JsonObject? extra = null) =>
        RenderRows(key, new MerakiRows(Rows(data), More: false), fields, extra);

    internal static string RenderData(JsonElement data, string[]? fields = null, JsonObject? extra = null) {
        var envelope = extra ?? [];
        var node = JsonSerializer.SerializeToNode(fields is null ? data : TrimFields(data, fields));
        ApiRedactor.Redact(node);
        envelope["data"] = node;
        return ApiOutputLimiter.Render(envelope, "data");
    }

    private static HttpContext? GetContext(IHttpContextAccessor? accessor) => accessor?.HttpContext;

    /// <summary>Keeps only the named top-level fields of an object, or of each object in an array.</summary>
    internal static JsonElement TrimFields(JsonElement element, string[] fields) => element.ValueKind switch {
        JsonValueKind.Array => JsonSerializer.SerializeToElement(element.EnumerateArray().Select(e => TrimFields(e, fields))),
        JsonValueKind.Object => JsonSerializer.SerializeToElement(new JsonObject(element.EnumerateObject()
            .Where(p => fields.Contains(p.Name, StringComparer.Ordinal))
            .Select(p => KeyValuePair.Create(p.Name, JsonSerializer.SerializeToNode(p.Value))))),
        _ => element
    };

    internal static List<JsonElement> Rows(JsonElement data) => data.ValueKind switch {
        JsonValueKind.Array => [.. data.EnumerateArray()],
        JsonValueKind.Object when data.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array => [.. items.EnumerateArray()],
        _ => []
    };

    internal static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static int Limit(int limit) =>
        limit is >= 1 and <= MaxListLimit ? limit : throw new ToolInputException($"limit must be 1-{MaxListLimit}");

    private static int Seconds(int hours, int maxDays) =>
        hours >= 1 && hours <= maxDays * 24 ? hours * 3600 : throw new ToolInputException($"hours must be 1-{maxDays * 24}");

    /// <summary>An id that is safe to put in a path.</summary>
    internal static string Id(string? value, string name) =>
        Blank(value) is { Length: <= MaxIdLength } id && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
            ? id
            : throw new ToolInputException($"{name} isn't a valid Meraki id");

    internal static string Serial(string? value) => Id(value, "serial").ToUpperInvariant();

    /// <summary>Meraki accepts a client's id, MAC or IP address here.</summary>
    internal static string ClientKey(string? value) =>
        Blank(value) is { Length: <= MaxIdLength } id && id.Any(char.IsAsciiLetterOrDigit)
        && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or ':' or '.')
            ? Uri.EscapeDataString(id)
            : throw new ToolInputException("client must be a client id, MAC address or IP address");

    /// <summary>A comma-separated list, or null when empty.</summary>
    private static List<string>? Csv(string? value) =>
        (value ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) is { Length: > 0 } items ? [.. items] : null;

    private static List<string>? Ids(string? value, string name) => Csv(value)?.ConvertAll(v => Id(v, name));

    /// <summary>A comma-separated list whose values must be among <paramref name="allowed"/>, in Meraki's spelling.</summary>
    private static List<string>? Choices(string? value, string name, string[] allowed) =>
        Csv(value)?.ConvertAll(v => allowed.FirstOrDefault(a => a.Equals(v, StringComparison.OrdinalIgnoreCase))
            ?? throw new ToolInputException($"{name} must be {string.Join(", ", allowed)}"));

    private static string? Choice(string? value, string name, string[] allowed) =>
        Choices(value, name, allowed) switch {
            null => null,
            [var one] => one,
            _ => throw new ToolInputException($"{name} takes one value")
        };

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool Contains(string? haystack, string needle) =>
        haystack?.Contains(needle, StringComparison.OrdinalIgnoreCase) == true;
}
