using MerakiMcp.Modules.Common.Models;

namespace MerakiMcp.Modules.Mcp;

internal static class DesktopSetupEvaluator {
    internal sealed record SetupCheck(string Id, bool Ok, string Detail);

    internal sealed record SetupStatus(
        string Mode,
        bool ReadyForTools,
        bool Authenticated,
        string LoginUrl,
        string? NextStep,
        IReadOnlyList<SetupCheck> Checks,
        string DesktopSetupHint);

    internal static SetupStatus Evaluate(AppConfig config, bool authenticated) {
        var loginUrl = MerakiMcpConstants.GetLoginUrl(config);
        var checks = new List<SetupCheck> {
            new("meraki_url", !string.IsNullOrWhiteSpace(config.Meraki.Url),
                string.IsNullOrWhiteSpace(config.Meraki.Url) ? "MERAKI_URL is not set" : config.Meraki.Url),
            new("token_store", Directory.Exists(Path.GetDirectoryName(Path.GetFullPath(config.Meraki.TokenStorePath)) ?? "./data"),
                $"sessions stored at {config.Meraki.TokenStorePath}"),
            new("sign_in_page", true, AppConfigRuntime.PortFallbackActive
                ? $"port {config.HttpPort} was busy; using {AppConfigRuntime.EffectivePublicBaseUrl}"
                : loginUrl),
            new("session", authenticated,
                authenticated ? "active Meraki session found"
                : "no session — browser login required")
        };

        string? nextStep = authenticated
            ? null
            : $"Ask the user to open {loginUrl} in a browser, sign in to Meraki, then retry.";

        var desktopHint =
            "Desktop stdio: set MERAKI_* settings with dotnet user-secrets (not the MCP host config env block when using WSL). "
            + "Restart the MCP host after changing them or the MCP binary.";

        return new SetupStatus(
            Mode: "desktop_stdio",
            ReadyForTools: checks.Where(c => c.Id is "meraki_url").All(c => c.Ok),
            Authenticated: authenticated,
            LoginUrl: loginUrl,
            NextStep: nextStep,
            Checks: checks,
            DesktopSetupHint: desktopHint);
    }
}
