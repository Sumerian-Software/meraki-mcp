using MerakiMcp.Modules.Authentication.Models;
using MerakiMcp.Modules.Authentication.Services;
using MerakiMcp.Modules.Common.Models;
using MerakiMcp.Modules.Web;

namespace MerakiMcp.Modules.Authentication.Endpoints;

/// <summary>
/// Direct browser login for desktop stdio mode (no MCP client PKCE).
/// </summary>
internal static class DirectLoginEndpoint {
    public static void MapDirectLogin(this IEndpointRouteBuilder app) {
        app.MapGet("/login", DirectLogin)
            .RequireRateLimiting("oauth");
        app.MapGet("/success", ServerPages.Success);
        app.MapDesktopStatus();
    }

    private static IResult DirectLogin(AppConfig config, IOAuthFlowStore flowStore) {
        flowStore.CleanExpiredEntries();

        var state = SignInEndpoints.NewState();
        flowStore.AddPending(state, new PendingAuth {
            ClientRedirectUri = $"{AppConfigRuntime.ResolveAuthBaseUrl(config)}/success",
            ClientState = null,
            ClientCodeChallenge = string.Empty,
            ClientCode = string.Empty,
            Expires = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + SignInEndpoints.PendingLifetimeMs,
            IsDirectLogin = true
        });

        return Results.Redirect(SignInEndpoints.SignInUrl(config, state));
    }
}
