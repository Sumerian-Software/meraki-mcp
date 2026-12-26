using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MerakiMcp.Modules.Meraki.Catalog;

/// <summary>Hand-maintained corrections and additions applied on top of Meraki's OpenAPI spec.</summary>
internal sealed class ApiCatalogOverlay {
    internal const string ResourceName = "MerakiMcp.Modules.Meraki.Catalog.api-overlay.json";

    internal static readonly JsonSerializerOptions JsonOptions = new() {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        PreferredObjectCreationHandling = JsonObjectCreationHandling.Populate,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.KebabCaseLower) }
    };

    public Dictionary<string, List<string>> AreaSynonyms { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public OverlayScope Sensitive { get; init; } = new();
    public OverlayScope Admin { get; init; } = new();
    public List<string> SideEffectKeywords { get; init; } = [];
    /// <summary>Path globs whose reads are cached in the reference tier.</summary>
    public List<string> ReferencePaths { get; init; } = [];
    public List<OverlayTierOverride> TierOverrides { get; init; } = [];
    public List<OverlayPattern> Blocked { get; init; } = [];
    public List<string> CommonFields { get; init; } = [];

    /// <summary>SHA-256 of the overlay source, so a changed overlay rebuilds cached catalogs.</summary>
    [JsonIgnore]
    public string Hash { get; private set; } = "";

    internal static ApiCatalogOverlay LoadEmbedded() {
        using var stream = typeof(ApiCatalogOverlay).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"Embedded resource {ResourceName} is missing.");
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return Parse(buffer.ToArray());
    }

    internal static ApiCatalogOverlay Parse(ReadOnlySpan<byte> json) {
        var overlay = JsonSerializer.Deserialize<ApiCatalogOverlay>(json, JsonOptions)
            ?? throw new InvalidOperationException("API catalog overlay is empty.");
        overlay.Hash = Convert.ToHexStringLower(SHA256.HashData(json));
        return overlay;
    }
}

internal sealed class OverlayScope {
    public List<string> Areas { get; init; } = [];
    public List<string> Paths { get; init; } = [];
}

internal sealed class OverlayPattern {
    public string Pattern { get; init; } = "";
    public string? Reason { get; init; }
}

internal sealed class OverlayTierOverride {
    public string Pattern { get; init; } = "";
    public ApiRiskTier Tier { get; init; }
}
