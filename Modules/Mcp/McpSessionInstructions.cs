using MerakiMcp.Modules.Authentication.Services;
using MerakiMcp.Modules.Common.Models;

namespace MerakiMcp.Modules.Mcp;

internal static class McpSessionInstructions {
    private static readonly System.Text.CompositeFormat HttpUnauthenticatedFormat = System.Text.CompositeFormat.Parse(HttpUnauthenticatedTemplate);
    private static readonly System.Text.CompositeFormat DesktopUnauthenticatedFormat = System.Text.CompositeFormat.Parse(DesktopUnauthenticatedTemplate);
    private static readonly System.Text.CompositeFormat AuthenticatedFormat = System.Text.CompositeFormat.Parse(AuthenticatedTemplate);

    internal static string Build(AppConfig config, bool authenticated, McpHostMode mode, bool readOnly = false) {
        var loginUrl = MerakiMcpConstants.GetLoginUrl(config);
        if (authenticated) {
            return Authenticated(config, readOnly);
        }

        return mode == McpHostMode.DesktopStdio
            ? string.Format(System.Globalization.CultureInfo.InvariantCulture, DesktopUnauthenticatedFormat, loginUrl)
            : string.Format(System.Globalization.CultureInfo.InvariantCulture, HttpUnauthenticatedFormat, loginUrl);
    }

    internal static async Task<string> BuildForHttpSessionAsync(
        HttpContext context, AppConfig config, ITokenStore tokenStore, bool readOnly, CancellationToken cancellationToken) {
        if (await IsBearerSessionValidAsync(context, tokenStore, cancellationToken).ConfigureAwait(false)) {
            return Authenticated(config, readOnly);
        }

        var authenticated = await tokenStore.HasValidTokensAsync(cancellationToken).ConfigureAwait(false);
        return Build(config, authenticated, McpHostMode.Http, readOnly);
    }

    internal static async Task<bool> IsBearerSessionValidAsync(
        HttpContext context, ITokenStore tokenStore, CancellationToken cancellationToken) {
        var authHeader = context.Request.Headers.Authorization.FirstOrDefault();
        if (string.IsNullOrEmpty(authHeader) ||
            !authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) {
            return false;
        }

        var token = authHeader["Bearer ".Length..];
        return await tokenStore.IsValidSessionAsync(token, cancellationToken).ConfigureAwait(false);
    }

    private static string Authenticated(AppConfig config, bool readOnly) =>
        string.Format(System.Globalization.CultureInfo.InvariantCulture, AuthenticatedFormat, config.Meraki.Url)
        + (readOnly ? ReadOnlyNote : WriteNote)
        + TimeZoneNote();

    private static string TimeZoneNote() =>
        OrgTimeZone.Configured is { } zone
            ? $"\nThe organisation's time zone is {zone.Id}. Meraki stores datetimes in UTC: convert users' local times to UTC."
            : "";

    private const string AuthenticatedTemplate = """
        Meraki MCP session is active for {0}.
        Call meraki_auth_status to confirm who is signed in and which organizations they can reach before sensitive operations.
        """;

    private const string WriteNote = """

        Calls run as the signed-in Meraki user, with their role. Networks are identified by id and devices by serial, not by name: find them with meraki_list_networks and meraki_list_devices. Changes preview first and need the user's explicit approval: name the network or device and exactly what changes.
        Meraki allows ten API calls a second per organization: prefer organization-wide lists with filters over one call per device.
        """;

    private const string ReadOnlyNote = """

        This server is read-only (MERAKI_READ_ONLY=true): tools that change Meraki are not listed.
        Networks are identified by id and devices by serial, not by name: find them with meraki_list_networks and meraki_list_devices.
        """;

    private const string DesktopUnauthenticatedTemplate = """
        AUTHENTICATION REQUIRED — no Meraki session is active.

        On this first connection you must help the user sign in before any other Meraki tool:
        1. Immediately tell the user they need to sign in to Meraki.
        2. Give them this login URL: {0}
        3. Ask them to open it in a browser and complete sign-in (a browser window may already have opened).
        4. After they confirm sign-in, call meraki_auth_status; proceed only when authenticated=true.

        Do not call other Meraki tools until authentication succeeds.
        """;

    private const string HttpUnauthenticatedTemplate = """
        AUTHENTICATION REQUIRED — authorize this MCP connection before using Meraki tools.
        Your MCP client should complete OAuth using the server's protected-resource metadata.
        Browser login URL: {0}
        After connecting, call meraki_auth_status to verify authenticated=true.
        """;
}
