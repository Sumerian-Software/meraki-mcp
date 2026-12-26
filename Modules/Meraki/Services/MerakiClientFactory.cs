using MerakiMcp.Modules.Authentication.Services;
using MerakiMcp.Modules.Common.Models;
using MerakiMcp.Modules.Meraki.Caching;
using MerakiMcp.Modules.Meraki.SignIn;

namespace MerakiMcp.Modules.Meraki.Services;

/// <summary>Creates a <see cref="MerakiClient"/> for the caller: the MCP session in HTTP mode, the desktop session in stdio mode.</summary>
internal sealed class MerakiClientFactory(
    MerakiSettings settings,
    ITokenStore tokenStore,
    IHttpClientFactory httpClientFactory,
    ILoggerFactory loggerFactory,
    MerakiOrganizations organizations,
    MerakiReadCache? readCache = null,
    TimeProvider? time = null) {
    internal const string HttpClientName = "meraki";

    /// <summary>Returns null when no authenticated session is available.</summary>
    public async Task<MerakiClient?> CreateClientAsync(HttpContext? context, CancellationToken cancellationToken = default) {
        if (await SessionIdAsync(context, cancellationToken).ConfigureAwait(false) is not { Length: > 0 } sessionId) {
            return null;
        }
        return new MerakiClient(
            settings,
            httpClientFactory.CreateClient(HttpClientName),
            tokenStore,
            sessionId,
            organizations.For(sessionId),
            loggerFactory.CreateLogger<MerakiClient>(),
            readCache,
            time);
    }

    private async Task<string?> SessionIdAsync(HttpContext? context, CancellationToken cancellationToken) {
        if (context is null) {
            return (await tokenStore.GetDefaultTokenAsync(cancellationToken).ConfigureAwait(false))?.SessionId;
        }
        if (McpAuthenticationService.GetSessionIdFromContext(context) is { } sessionId) {
            return sessionId;
        }
        var header = context.Request.Headers.Authorization.ToString();
        return header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
            ? (await tokenStore.GetTokenAsync(header[7..], cancellationToken).ConfigureAwait(false))?.SessionId
            : null;
    }
}
