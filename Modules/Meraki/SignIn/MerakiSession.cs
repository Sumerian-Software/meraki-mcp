using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Net.Http.Headers;

namespace MerakiMcp.Modules.Meraki.SignIn;

internal sealed record MerakiCookie(string Name, string Value, string Domain, bool HostOnly, string Path) {
    internal bool Matches(Uri url) =>
        (url.Host.Equals(Domain, StringComparison.OrdinalIgnoreCase)
            || (!HostOnly && url.Host.EndsWith("." + Domain, StringComparison.OrdinalIgnoreCase)))
        && (Path == "/" || url.AbsolutePath.Equals(Path, StringComparison.Ordinal)
            || url.AbsolutePath.StartsWith(Path.TrimEnd('/') + "/", StringComparison.Ordinal));
}

/// <summary>A user's signed-in dashboard session: the host it lives on and its cookies.</summary>
internal sealed record MerakiSession(string Origin, IReadOnlyList<MerakiCookie> Cookies) {
    internal string Serialize() => JsonSerializer.Serialize(this);

    internal static MerakiSession? Parse(string? credential) {
        try {
            return string.IsNullOrEmpty(credential) ? null : JsonSerializer.Deserialize<MerakiSession>(credential);
        } catch (JsonException) {
            return null;
        }
    }
}

/// <summary>The cookies of one conversation with Meraki's dashboard.</summary>
internal sealed class MerakiCookieJar(IEnumerable<MerakiCookie>? cookies = null) {
    private readonly List<MerakiCookie> _cookies = [.. cookies ?? []];

    /// <summary>Everything but Cloudflare's short-lived cookies, which it issues again when they are missing.</summary>
    internal IReadOnlyList<MerakiCookie> Lasting => [.. _cookies.Where(IsLasting)];

    internal string HeaderFor(Uri url) => string.Join("; ", _cookies.Where(c => c.Matches(url)).Select(c => $"{c.Name}={c.Value}"));

    /// <summary>Takes in a response's cookies; true when a lasting one changed.</summary>
    internal bool Absorb(Uri from, HttpResponseHeaders headers) {
        if (!headers.TryGetValues("Set-Cookie", out var values)) {
            return false;
        }
        var changed = false;
        foreach (var value in values) {
            if (!SetCookieHeaderValue.TryParse(value, out var set) || set.Name.Value is not { Length: > 0 } name) {
                continue;
            }
            var domain = set.Domain.Value?.TrimStart('.');
            var hostOnly = string.IsNullOrEmpty(domain);
            if (!hostOnly && !from.Host.Equals(domain, StringComparison.OrdinalIgnoreCase)
                && !from.Host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase)) {
                continue;
            }
            var path = set.Path.Value is { } p && p.StartsWith('/') ? p : "/";
            var cookie = new MerakiCookie(name, set.Value.Value ?? "", hostOnly ? from.Host : domain!, hostOnly, path);
            var previous = _cookies.Find(c => c.Name == cookie.Name && c.Domain == cookie.Domain && c.Path == cookie.Path);
            var expired = set.MaxAge <= TimeSpan.Zero || set.Expires <= DateTimeOffset.UtcNow;
            if (previous == cookie && !expired) {
                continue;
            }
            if (previous is not null) {
                _cookies.Remove(previous);
            }
            if (!expired) {
                _cookies.Add(cookie);
            }
            changed |= IsLasting(cookie) && (previous is not null || !expired);
        }
        return changed;
    }

    private static bool IsLasting(MerakiCookie cookie) => !cookie.Name.StartsWith("__cf", StringComparison.Ordinal);
}
