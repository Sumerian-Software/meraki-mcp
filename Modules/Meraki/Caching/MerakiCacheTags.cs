namespace MerakiMcp.Modules.Meraki.Caching;

/// <summary>Invalidation tags for the organization, network or device a cached read is about.</summary>
internal static class MerakiCacheTags {
    internal const string Mutable = "c:mutable";

    /// <summary>The organization list and anything else that isn't about one organization.</summary>
    internal const string Organizations = "c:organizations";

    internal static string Organization(string id) => "o:" + id.Trim();

    internal static string Network(string id) => "n:" + id.Trim();

    /// <summary>Serials are written with or without lowercase letters, but always name the same device.</summary>
    internal static string Device(string serial) => "d:" + serial.Trim().ToUpperInvariant();

    internal static string Identity(string sessionId) => "i:" + sessionId;

    /// <summary>Tags for a path's values, keyed by their name in Meraki's spec.</summary>
    internal static List<string> ForPath(IReadOnlyDictionary<string, string> values) {
        var tags = new List<string>();
        if (values.TryGetValue("organizationId", out var organization)) {
            tags.Add(Organization(organization));
        }
        if (values.TryGetValue("networkId", out var network)) {
            tags.Add(Network(network));
        }
        if (values.TryGetValue("serial", out var serial)) {
            tags.Add(Device(serial));
        }
        return tags.Count == 0 ? [Organizations] : tags;
    }
}
