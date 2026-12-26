using System.Collections.Concurrent;
using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using ModelContextProtocol.Server;
using MerakiMcp.Modules.Authentication.Models;
using MerakiMcp.Modules.Authentication.Services;
using MerakiMcp.Modules.Common.Models;
using MerakiMcp.Modules.Meraki.Caching;
using MerakiMcp.Modules.Meraki.Services;
using MerakiMcp.Modules.Meraki.SignIn;

namespace MerakiMcp.Modules.Mcp;

internal partial class MerakiMcpTools {
    [McpServerTool(ReadOnly = true, Idempotent = true, OpenWorld = true)]
    [Description(MerakiMcpConstants.MerakiAuthStatusDescription)]
    public static async Task<string> MerakiAuthStatus(
        MerakiClientFactory clientFactory,
        IHttpContextAccessor? httpContextAccessor,
        ITokenStore tokenStore,
        AppConfig appConfig,
        CancellationToken cancellationToken = default) {
        var client = await clientFactory.CreateClientAsync(GetContext(httpContextAccessor), cancellationToken).ConfigureAwait(false);
        if (client == null) {
            return MerakiMcpConstants.AuthErrorMessage(appConfig);
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(10));

        try {
            var organizations = Rows(await client.GetAsync("/organizations", cancellationToken: cts.Token).ConfigureAwait(false));
            var session = await CurrentSessionAsync(httpContextAccessor, tokenStore, cancellationToken).ConfigureAwait(false);
            return JsonSerializer.Serialize(new {
                authenticated = true,
                signed_in_as = session?.Principal,
                organizations = organizations.Take(MaxOrganizationsNamed).Select(o => new { id = Str(o, "id"), name = Str(o, "name") }),
                organization_count = organizations.Count,
                message = MerakiMcpConstants.AuthenticatedMessage,
                login_url = MerakiMcpConstants.GetLoginUrl(appConfig)
            }, ToolJsonOptions);
        } catch (UnauthorizedAccessException) {
            return MerakiMcpConstants.AuthRequiredMessage(appConfig);
        } catch (TaskCanceledException) {
            return JsonSerializer.Serialize(new {
                authenticated = false,
                error = MerakiMcpConstants.AuthTimeoutError,
                login_url = MerakiMcpConstants.GetLoginUrl(appConfig)
            }, ToolJsonOptions);
        } catch (HttpRequestException ex) {
            return JsonSerializer.Serialize(new {
                authenticated = false,
                error = string.Format(CultureInfo.InvariantCulture, MerakiMcpConstants.AuthNetworkErrorFormat, ex.Message),
                login_url = MerakiMcpConstants.GetLoginUrl(appConfig)
            }, ToolJsonOptions);
        }
    }

    [McpServerTool(ReadOnly = true, Idempotent = true, OpenWorld = true)]
    [Description("Show the Meraki user this MCP session is signed in as, and since when. Calls run as that user, with their Meraki role.")]
    public static async Task<string> MerakiWhoami(
        AppConfig appConfig,
        IHttpContextAccessor? httpContextAccessor,
        ITokenStore tokenStore,
        CancellationToken cancellationToken = default) {
        var session = await CurrentSessionAsync(httpContextAccessor, tokenStore, cancellationToken).ConfigureAwait(false);
        if (session is null) {
            return MerakiMcpConstants.AuthRequiredMessage(appConfig);
        }
        return JsonSerializer.Serialize(new {
            authenticated = true,
            signed_in_as = session.Principal,
            meraki_url = appConfig.Meraki.Url,
            session_started_at = session.CreatedAt > 0
                ? DateTimeOffset.FromUnixTimeMilliseconds(session.CreatedAt).ToString("O", CultureInfo.InvariantCulture)
                : null
        }, ToolJsonOptions);
    }

    [McpServerTool(ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = true)]
    [Description("Sign out: end this Meraki login and the MCP session. The MCP client must sign in again afterwards.")]
    public static async Task<string> MerakiSignOut(
        AppConfig appConfig,
        IHttpContextAccessor? httpContextAccessor,
        ITokenStore tokenStore,
        MerakiLogin login,
        MerakiOrganizations organizations,
        CancellationToken cancellationToken = default) {
        var session = await CurrentSessionAsync(httpContextAccessor, tokenStore, cancellationToken).ConfigureAwait(false);
        if (session is null) {
            return MerakiMcpConstants.AuthRequiredMessage(appConfig);
        }
        var removed = await tokenStore.InvalidateSessionAsync(session.SessionId).ConfigureAwait(false);
        var logins = organizations.Close(session.SessionId).Prepend(MerakiSession.Parse(session.Credential)).OfType<MerakiSession>().ToList();
        var signedOut = new ConcurrentBag<bool>();
        await Parallel.ForEachAsync(logins, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = cancellationToken },
            async (meraki, ct) => signedOut.Add(await login.SignOutAsync(meraki, ct).ConfigureAwait(false))).ConfigureAwait(false);
        var ended = !signedOut.IsEmpty && signedOut.All(done => done);
        return JsonSerializer.Serialize(new {
            success = removed,
            ended_at_meraki = ended,
            message = ended
                ? "Signed out of Meraki. Reconnect the connector (or open the login URL) to sign in again."
                : "This MCP session is ended, but Meraki didn't confirm that its login is too. It may stay active until Meraki expires it.",
            login_url = MerakiMcpConstants.GetLoginUrl(appConfig)
        }, ToolJsonOptions);
    }

    [McpServerTool(Name = MerakiCacheObservation.ClearCacheToolName, ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Clear this session's cached Meraki reads so the next calls fetch fresh data. Use when a result says it was served from cache and you need current values.")]
    public static async Task<string> MerakiClearCache(
        MerakiClientFactory clientFactory,
        IHttpContextAccessor? httpContextAccessor,
        AppConfig appConfig,
        CancellationToken cancellationToken = default) {
        var client = await clientFactory.CreateClientAsync(GetContext(httpContextAccessor), cancellationToken).ConfigureAwait(false);
        if (client == null) {
            return MerakiMcpConstants.AuthRequiredMessage(appConfig);
        }
        var cleared = await client.ClearSessionCacheAsync(cancellationToken).ConfigureAwait(false);
        return JsonSerializer.Serialize(new {
            success = cleared,
            message = cleared
                ? "Cached reads for this session were cleared. Repeat the request to fetch fresh data."
                : "The cache could not be cleared. Results marked as cached expire on their own within their TTL."
        }, ToolJsonOptions);
    }

    private static async Task<UserTokenEntry?> CurrentSessionAsync(
        IHttpContextAccessor? httpContextAccessor, ITokenStore tokenStore, CancellationToken cancellationToken) {
        var ctx = httpContextAccessor?.HttpContext;
        if (ctx != null) {
            var authHeader = ctx.Request.Headers.Authorization.ToString();
            return authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
                ? await tokenStore.GetTokenAsync(authHeader[7..], cancellationToken).ConfigureAwait(false)
                : null;
        }
        return await tokenStore.GetDefaultTokenAsync(cancellationToken).ConfigureAwait(false);
    }
}
