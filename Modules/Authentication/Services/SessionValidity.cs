using MerakiMcp.Modules.Authentication.Models;
using MerakiMcp.Modules.Mcp;

namespace MerakiMcp.Modules.Authentication.Services;

/// <summary>
/// MCP sessions stay usable until their maximum age, unless Meraki ends the login first.
/// </summary>
internal static class SessionValidity {
    internal static long NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    internal static bool IsUsable(UserTokenEntry entry, long? nowMs = null) => !IsPastMaxAge(entry, nowMs ?? NowMs());

    internal static bool IsPastMaxAge(UserTokenEntry entry, long nowMs) =>
        (entry.CreatedAt > 0 && nowMs >= SessionEndsAt(entry)) || SessionVersion.IsRetired(entry.ServerVersion, McpRuntime.Version);

    internal static long SessionEndsAt(UserTokenEntry entry) =>
        entry.CreatedAt + (long)TokenLifetime.SessionMaxAge.TotalMilliseconds;

    internal static bool HasCurrentAccessToken(UserTokenEntry entry, long nowMs) => entry.AccessExpiresAt > nowMs;
}
