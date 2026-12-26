using MerakiMcp.Modules.Authentication.Services;
using MerakiMcp.Modules.Common.Models;
using MerakiMcp.Modules.Mcp;
using MerakiMcp.Modules.Web;

namespace MerakiMcp.Modules.Authentication.Endpoints;

internal static class DesktopStatusEndpoint {
    public static void MapDesktopStatus(this IEndpointRouteBuilder app) {
        app.MapGet("/", DesktopStatus);
    }

    private static async Task<IResult> DesktopStatus(AppConfig config, ITokenStore tokenStore, CancellationToken cancellationToken) {
        var loginUrl = MerakiMcpConstants.GetLoginUrl(config);
        var authenticated = await tokenStore.HasValidTokensAsync(cancellationToken).ConfigureAwait(false);
        return ServerPages.DesktopStatus(config, authenticated, loginUrl);
    }
}
