using Serilog;
using MerakiMcp.Modules.Authentication.Services;
using MerakiMcp.Modules.Common.Models;
using MerakiMcp.Modules.Common.Security;
using MerakiMcp.Modules.Mcp;

namespace MerakiMcp.Modules.Hosting;

/// <summary>Desktop host: MCP over stdio, with a local OAuth listener for sign-in.</summary>
internal static class StdioHost {
    public static async Task<int> RunAsync(string[] args, AppConfig appConfig, DateTime startedAt, string logFormat) {
        Directory.CreateDirectory("logs");
        UnixFilePermissions.TrySetDirectoryUserOnly("logs");

        var builder = WebApplication.CreateBuilder(args);
        builder.Configuration.AddUserSecretsAndEnvironment(args);

        builder.UseMerakiMcpSerilog(logFormat, McpHostMode.DesktopStdio);
        builder.AddMerakiMcpCore(appConfig, McpHostMode.DesktopStdio)
            .WithStdioServerTransport();
        builder.Services.AddHostedService<DesktopLoginBootstrapService>();

        var actualHttpPort = HostingSetup.ProbePort(appConfig.HttpPort);
        if (actualHttpPort != appConfig.HttpPort) {
            AppConfigRuntime.EffectivePublicBaseUrl = $"http://localhost:{actualHttpPort}";
            AppConfigRuntime.PortFallbackActive = true;
            Log.Warning("Port {Port} is in use; the sign-in page is on {Fallback}", appConfig.HttpPort, AppConfigRuntime.EffectivePublicBaseUrl);
        }

        builder.WebHost.ConfigureKestrel(options => {
            if (HttpStartupGuards.StdioOAuthBindAllInterfaces()) {
                options.ListenAnyIP(actualHttpPort);
            } else {
                options.ListenLocalhost(actualHttpPort);
            }
        });

        var app = builder.Build();
        app.UseMiddleware<SecurityHeadersMiddleware>();
        // A web page using DNS rebinding reaches this listener under its own host name; only loopback names and AUTH_BASE_URL are ours.
        var ownHost = new Uri(appConfig.AuthBaseUrl).Host;
        app.Use((context, next) => context.Request.Host.Host is "localhost" or "127.0.0.1" or "[::1]" or "::1"
                || string.Equals(context.Request.Host.Host, ownHost, StringComparison.OrdinalIgnoreCase)
            ? next(context)
            : Results.StatusCode(StatusCodes.Status421MisdirectedRequest).ExecuteAsync(context));
        app.MapMerakiMcpCommon(startedAt, McpHostMode.DesktopStdio);

        var loginUrl = MerakiMcpConstants.GetLoginUrl(appConfig);
        Log.Information("Meraki MCP ready (desktop stdio)");
        Log.Information("Sign in: {LoginUrl}", loginUrl);
        Log.Information("Status page: {BaseUrl}/", AppConfigRuntime.ResolvePublicBaseUrl(appConfig));

        await app.RunAsync().ConfigureAwait(false);
        return 0;
    }
}
