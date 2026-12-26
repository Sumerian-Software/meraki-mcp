using System.Security.Cryptography;
using System.Text;
using MerakiMcp.Modules.Common.Models;
using MerakiMcp.Modules.Common.Security;
using MerakiMcp.Modules.Mcp;
using MerakiMcp.Modules.Meraki.Caching;

namespace MerakiMcp.Modules.Meraki.Endpoints;

/// <summary>
/// Receives Meraki webhooks, checked by the shared secret in their body, evicts the cached reads they affect and tells
/// subscribed MCP clients that the network or device changed.
/// </summary>
internal static class MerakiWebhookEndpoint {
    internal const string WebhookSecretEnv = "MERAKI_WEBHOOK_SECRET";
    internal const string RateLimitPolicy = "meraki-webhook";
    internal const int MinSecretLength = 32;
    private const int MaxBodyBytes = 256 * 1024;

    internal static bool IsEnabled => SecretEnv.IsSet(WebhookSecretEnv);

    internal static void MapMerakiWebhook(this IEndpointRouteBuilder app) {
        if (!IsEnabled) {
            return;
        }
        if (SecretEnv.Get(WebhookSecretEnv)!.Length < MinSecretLength) {
            throw new InvalidOperationException(
                $"{WebhookSecretEnv} must be at least {MinSecretLength} characters (e.g. openssl rand -hex 24): the webhook is reachable by anyone who can reach this server.");
        }
        app.MapPost("/webhooks/meraki", HandleAsync)
            .RequireRateLimiting(RateLimitPolicy)
            .DisableAntiforgery();
    }

    private static async Task<IResult> HandleAsync(
        HttpContext http, MerakiReadCache cache, MerakiSettings config, ILoggerFactory loggerFactory,
        IMcpResourceNotifier resourceNotifier) {
        var logger = loggerFactory.CreateLogger(typeof(MerakiWebhookEndpoint));
        if (http.Request.ContentLength > MaxBodyBytes
            || await ReadBodyAsync(http.Request, http.RequestAborted).ConfigureAwait(false) is not { } body) {
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }
        var received = MerakiWebhookEvent.Parse(body);
        if (!IsAuthorized(received?.SharedSecret)) {
            logger.LogWarning("Meraki webhook rejected — bad shared secret | ip={Ip}",
                LogValue.Clean(http.Connection.RemoteIpAddress?.ToString()));
            return Results.Unauthorized();
        }

        await EvictAsync(cache, MerakiReadCache.TenantKey(config), received!, http.RequestAborted).ConfigureAwait(false);
        logger.LogInformation("Meraki webhook | type={Type} organization={Organization} network={Network} device={Device}",
            received!.AlertTypeId ?? "-", received.OrganizationId ?? "-", received.NetworkId ?? "-", received.DeviceSerial ?? "-");

        var uris = new List<string>();
        if (received.NetworkId is { } network) {
            uris.Add(MerakiMcpResources.NetworkUri(network));
        }
        if (received.DeviceSerial is { } serial) {
            uris.Add(MerakiMcpResources.DeviceUri(serial));
        }
        if (uris.Count > 0) {
            await resourceNotifier.NotifyUpdatedAsync(uris, http.RequestAborted).ConfigureAwait(false);
        }
        return Results.NoContent();
    }

    internal static Task<bool> EvictAsync(MerakiReadCache cache, string tenant, MerakiWebhookEvent received, CancellationToken cancellationToken) {
        var tags = new List<string>();
        if (received.OrganizationId is { } organization) {
            tags.Add(MerakiCacheTags.Organization(organization));
        }
        if (received.NetworkId is { } network) {
            tags.Add(MerakiCacheTags.Network(network));
        }
        if (received.DeviceSerial is { } serial) {
            tags.Add(MerakiCacheTags.Device(serial));
        }
        return tags.Count == 0
            ? cache.InvalidateAfterWriteAsync(tenant, sessionId: null, cancellationToken)
            : cache.InvalidateAsync(tenant, tags, cancellationToken);
    }

    internal static bool IsAuthorized(string? presented) =>
        SecretEnv.Get(WebhookSecretEnv) is { Length: > 0 } secret && !string.IsNullOrEmpty(presented)
        && CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(presented)), SHA256.HashData(Encoding.UTF8.GetBytes(secret)));

    private static async Task<byte[]?> ReadBodyAsync(HttpRequest request, CancellationToken cancellationToken) {
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int read;
        while ((read = await request.Body.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0) {
            if (buffer.Length + read > MaxBodyBytes) {
                return null;
            }
            await buffer.WriteAsync(chunk.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }
        return buffer.ToArray();
    }
}
