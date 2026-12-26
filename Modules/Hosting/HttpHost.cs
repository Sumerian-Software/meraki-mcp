using Serilog;
using MerakiMcp.Modules.Authentication.Middleware;
using MerakiMcp.Modules.Authentication.Services;
using MerakiMcp.Modules.Common.Middleware;
using MerakiMcp.Modules.Common.Models;
using MerakiMcp.Modules.Common.Security;
using MerakiMcp.Modules.Mcp;
using MerakiMcp.Modules.Meraki.Endpoints;

namespace MerakiMcp.Modules.Hosting;

/// <summary>Streamable HTTP host for multi-user deployments (Docker, Kubernetes).</summary>
internal static class HttpHost {
    public static async Task<int> RunAsync(string[] args, AppConfig appConfig, DateTime startedAt, string logFormat) {
        var app = Build(args, appConfig, startedAt, logFormat);

        Log.Information("Meraki MCP server running on http://localhost:{Port}", appConfig.HttpPort);
        Log.Information("MCP HTTP transport | sessionMode={SessionMode}", McpHttpTransportConfiguration.ResolveSessionMode());
        Log.Information("MCP endpoint: http://localhost:{Port}/mcp", appConfig.HttpPort);

        await app.RunAsync().ConfigureAwait(false);
        return 0;
    }

    internal static WebApplication Build(
        string[] args, AppConfig appConfig, DateTime startedAt, string logFormat,
        Action<WebApplicationBuilder>? configure = null) {
        HttpStartupGuards.EnsureHttpModeSecurity();
        DataProtectionKeyRing.EnsureProtectedForServer();
        HttpStartupGuards.EnsureUrlsUseTls(
            ("MERAKI_URL", appConfig.Meraki.Url),
            ("AUTH_BASE_URL", appConfig.AuthBaseUrl),
            ("PUBLIC_BASE_URL", appConfig.PublicBaseUrl));

        var builder = WebApplication.CreateBuilder(args);
        builder.Configuration.AddUserSecretsAndEnvironment(args);

        // HTTP/AKS mode: never silently fall back to "default" session for handlers
        // that lack an HttpContext. Each request must carry its own bearer.
        TokenStoreRuntime.DisableDefaultFallback = true;

        builder.UseMerakiMcpSerilog(logFormat, McpHostMode.Http);
        builder.AddMerakiMcpCore(appConfig, McpHostMode.Http)
            .WithHttpTransport(McpHttpTransportConfiguration.Configure);

        // Trust X-Forwarded-* only from TRUSTED_PROXY_CIDRS (private ranges by default).
        TrustedProxyConfiguration.Configure(builder.Services);
        builder.Services.AddHsts(o => {
            o.Preload = true;
            o.IncludeSubDomains = true;
            o.MaxAge = TimeSpan.FromDays(180);
        });
        builder.Services.AddMcpCors();
        builder.WebHost.ConfigureKestrel(options => {
            options.ListenAnyIP(appConfig.HttpPort);
        });
        configure?.Invoke(builder);

        var app = builder.Build();

        app.UseForwardedHeaders();
        app.UseHsts();
        app.UseMiddleware<SecurityHeadersMiddleware>();
        app.UseCors(McpCorsConfiguration.PolicyName);
        app.MapMerakiMcpCommon(startedAt, McpHostMode.Http);
        app.MapMerakiWebhook();

        app.UseWhen(
            ctx => ctx.Request.Path.StartsWithSegments("/mcp"),
            branch => {
                branch.UseMiddleware<RequestLoggingMiddleware>();
                branch.UseMiddleware<McpAuthenticationMiddleware>();
            });

        app.MapMcp("/mcp").DisableAntiforgery();
        return app;
    }
}
