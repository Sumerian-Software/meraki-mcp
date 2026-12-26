using System.Diagnostics;
using MerakiMcp.Modules.Authentication.Services;
using MerakiMcp.Modules.Common;
using MerakiMcp.Modules.Common.Models;
using MerakiMcp.Modules.Common.Security;

namespace MerakiMcp.Modules.Authentication.Middleware;

/// <summary>
/// Authenticates MCP requests using opaque MCP session Bearer tokens.
/// Validation is purely local (ITokenStore lookup); the session id
/// goes into HttpContext.Items for downstream tool handlers.
/// </summary>
internal sealed class McpAuthenticationMiddleware {
    private readonly RequestDelegate _next;
    private readonly ILogger<McpAuthenticationMiddleware> _logger;

    public McpAuthenticationMiddleware(RequestDelegate next, ILogger<McpAuthenticationMiddleware> logger) {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(
        HttpContext context,
        McpAuthenticationService authService,
        ITokenStore tokenStorage,
        AppConfig appConfig) {
        // CORS preflight must not require auth (handled by UseCors; pass through if reached here).
        if (HttpMethods.IsOptions(context.Request.Method)) {
            await _next(context).ConfigureAwait(false);
            return;
        }

        var sw = Stopwatch.StartNew();
        var authHeader = context.Request.Headers.Authorization.FirstOrDefault();
        string? token = null;

        if (!string.IsNullOrEmpty(authHeader) &&
            authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) {
            token = authHeader.Substring(7);
        }

        if (string.IsNullOrEmpty(token)) {
            _logger.AuthNoBearer(LogValue.Clean(context.Request.Path), LogValue.Clean(context.Request.Method));
            await Reject401(context, appConfig, "unauthorized", "Bearer token required").ConfigureAwait(false);
            return;
        }

        var hint = SecretRedactor.Hint(token);
        var (isValid, _) = await authService.ValidateTokenWithCacheInfoAsync(token).ConfigureAwait(false);

        if (!isValid) {
            sw.Stop();
            _logger.AuthInvalidSession(hint, LogValue.Clean(context.Request.Path), sw.ElapsedMilliseconds);
            await Reject401(context, appConfig, "invalid_token", "Token is invalid or expired").ConfigureAwait(false);
            return;
        }

        sw.Stop();
        var entry = await tokenStorage.GetTokenAsync(token, context.RequestAborted).ConfigureAwait(false);
        if (entry is null) {
            await Reject401(context, appConfig, "invalid_token", "Session not found").ConfigureAwait(false);
            return;
        }

        var remaining = TimeSpan.FromMilliseconds(SessionValidity.SessionEndsAt(entry) - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        _logger.AuthOk(hint, (int)remaining.TotalMinutes, LogValue.Clean(context.Request.Path), sw.ElapsedMilliseconds);

        McpAuthenticationService.StoreSessionInContext(context, entry.SessionId);

        await _next(context).ConfigureAwait(false);
    }

    private static async Task Reject401(HttpContext context, AppConfig appConfig, string err, string desc) {
        context.Response.StatusCode = 401;
        var metadata = OAuthDiscovery.ProtectedResourceMetadataUrl(appConfig, pathSuffixed: true);
        context.Response.Headers.Append("WWW-Authenticate",
            $"Bearer error=\"{err}\", error_description=\"{EscapeChallenge(desc)}\", resource_metadata=\"{metadata}\"");
        await context.Response.WriteAsJsonAsync(
            new { error = err, error_description = desc }).ConfigureAwait(false);
    }

    private static string EscapeChallenge(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);
}
