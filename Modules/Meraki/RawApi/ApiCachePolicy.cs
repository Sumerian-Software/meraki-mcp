using MerakiMcp.Modules.Meraki.Caching;
using MerakiMcp.Modules.Meraki.Catalog;

namespace MerakiMcp.Modules.Meraki.RawApi;

internal sealed record ApiReadCaching(MerakiCacheTier Tier, IReadOnlyList<string> Tags);

/// <summary>Per-operation read caching. Writes evict everything, since one Meraki setting can show up in many reads.</summary>
internal sealed class ApiCachePolicy(ApiCatalogOverlay overlay) {
    /// <summary>How a GET is cached, or null when it never is: secrets, and results a caller polls for.</summary>
    internal ApiReadCaching? Read(ApiOperation op, ApiPathMatch match) {
        if (op.Tier != ApiRiskTier.Read || op.Path.Contains("/liveTools/", StringComparison.OrdinalIgnoreCase)) {
            return null;
        }
        var tier = overlay.ReferencePaths.Exists(p => ApiText.GlobMatch(p, op.Path)) ? MerakiCacheTier.Reference
            : op.Path.EndsWith('}') ? MerakiCacheTier.Entity
            : MerakiCacheTier.List;
        return new ApiReadCaching(tier, MerakiCacheTags.ForPath(match.PathValues));
    }
}
