namespace MerakiMcp.Modules.Common.Models;

internal sealed class MerakiSettings {
    internal const string DefaultUrl = "https://dashboard.meraki.com";
    /// <summary>Where every dashboard host serves the Dashboard API.</summary>
    internal const string ApiPath = "/api/v1";

    /// <summary>Address of the Meraki dashboard users sign in to.</summary>
    public string Url { get; set; } = DefaultUrl;

    /// <summary>file (default) or redis.</summary>
    public string TokenStoreBackend { get; set; } = "file";
    public string TokenStorePath { get; set; } = string.Empty;
    /// <summary>StackExchange.Redis connection string when <see cref="TokenStoreBackend"/> is redis.</summary>
    public string? RedisConnection { get; set; }

    /// <summary>
    /// True for the configured dashboard and, over https, its sibling hosts (n66.dashboard.meraki.com, account.meraki.com).
    /// Passwords and session cookies go nowhere else.
    /// </summary>
    internal bool IsMerakiHost(Uri url) {
        var configured = new Uri(Url);
        if (url.GetLeftPart(UriPartial.Authority).Equals(configured.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase)) {
            return true;
        }
        var parts = configured.Host.Split('.', 2);
        return configured.HostNameType == UriHostNameType.Dns && parts.Length == 2 && parts[1].Contains('.', StringComparison.Ordinal)
            && url.Scheme == Uri.UriSchemeHttps && url.IsDefaultPort
            && url.Host.EndsWith("." + parts[1], StringComparison.OrdinalIgnoreCase);
    }
}
