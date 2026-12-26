using Microsoft.AspNetCore.Mvc;
using MerakiMcp.Modules.Authentication.Models;
using MerakiMcp.Modules.Authentication.Services;
using MerakiMcp.Modules.Common.Models;

namespace MerakiMcp.Modules.Authentication.Endpoints;

/// <summary>
/// OAuth 2.1 token endpoint. Supports two grants:
/// - authorization_code: completes the PKCE flow and issues an opaque MCP session token (mcp_xxx).
/// - refresh_token: rotates the session's mcp_ access and mcr_ refresh tokens.
/// In both cases the Meraki session stays server-side.
/// </summary>
internal static class TokenExchangeEndpoint {
    public static void MapTokenExchange(this IEndpointRouteBuilder app) {
        app.MapPost("/token", TokenExchange)
            .DisableAntiforgery()
            .RequireRateLimiting("oauth");
    }

    private static async Task<IResult> TokenExchange(
        HttpContext http,
        AppConfig config,
        ITokenStore tokenStorage,
        IOAuthFlowStore flowStore,
        ClientRegistrationStore clients,
        ILogger<TokenMarker> logger,
        [FromForm] string? grant_type,
        [FromForm] string? code,
        [FromForm] string? code_verifier,
        [FromForm] string? refresh_token,
        [FromForm] string? client_id,
        [FromForm] string? redirect_uri,
        [FromForm] string? resource) {
        return (grant_type ?? "authorization_code") switch {
            "authorization_code" => await HandleAuthorizationCode(
                config, tokenStorage, flowStore, clients, logger, code, code_verifier, client_id, redirect_uri, resource)
                .ConfigureAwait(false),
            "refresh_token" => await HandleRefreshToken(
                config, tokenStorage, clients, logger, refresh_token, client_id, resource,
                (http.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow().ToUnixTimeMilliseconds())
                .ConfigureAwait(false),
            _ => Results.BadRequest(new {
                error = "unsupported_grant_type",
                error_description = $"grant_type '{grant_type}' is not supported"
            })
        };
    }

    private static async Task<IResult> HandleAuthorizationCode(
        AppConfig config,
        ITokenStore tokenStorage,
        IOAuthFlowStore flowStore,
        ClientRegistrationStore clients,
        ILogger logger,
        string? code,
        string? code_verifier,
        string? client_id,
        string? redirect_uri,
        string? resource) {
        if (string.IsNullOrEmpty(code) || string.IsNullOrEmpty(code_verifier)) {
            return Results.BadRequest(new {
                error = "invalid_request", error_description = "Missing code or code_verifier"
            });
        }

        if (!OAuthResourceValidation.IsValid(config, resource)) {
            return Results.BadRequest(new {
                error = "invalid_target",
                error_description = "Requested resource is not supported by this authorization server"
            });
        }

        if (!flowStore.TryRemoveCompleted(code, out var completed) || completed is null ||
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() > completed.Expires) {
            logger.LogWarning("Token rejected — code expired/unknown | codeHint={CodeHint}",
                SecretRedactor.Hint(code));
            return Results.BadRequest(new {
                error = "invalid_grant", error_description = "Code expired or unknown"
            });
        }

        if (!string.IsNullOrEmpty(completed.ClientId) &&
            !string.Equals(client_id, completed.ClientId, StringComparison.Ordinal)) {
            logger.LogWarning("Token rejected — client_id mismatch | codeHint={CodeHint}",
                SecretRedactor.Hint(code));
            return Results.BadRequest(new {
                error = "invalid_grant", error_description = "client_id mismatch"
            });
        }

        if (!string.IsNullOrEmpty(completed.ClientRedirectUri) && !string.IsNullOrEmpty(redirect_uri) &&
            !string.Equals(
                RedirectUriNormalizer.Normalize(redirect_uri),
                completed.ClientRedirectUri,
                StringComparison.Ordinal)) {
            logger.LogWarning("Token rejected — redirect_uri mismatch | codeHint={CodeHint}",
                SecretRedactor.Hint(code));
            return Results.BadRequest(new {
                error = "invalid_grant", error_description = "redirect_uri mismatch"
            });
        }

        var boundResource = completed.Resource ?? OAuthResourceValidation.ExpectedResource(config);
        if (!string.IsNullOrEmpty(resource) &&
            !string.Equals(
                OAuthResourceValidation.NormalizeResourceUri(resource),
                OAuthResourceValidation.NormalizeResourceUri(boundResource),
                StringComparison.OrdinalIgnoreCase)) {
            return Results.BadRequest(new {
                error = "invalid_grant", error_description = "resource mismatch"
            });
        }

        var challenge = PkceHelper.GenerateCodeChallenge(code_verifier);
        if (challenge != completed.ClientCodeChallenge) {
            logger.LogWarning("Token rejected — PKCE mismatch | codeHint={CodeHint}",
                SecretRedactor.Hint(code));
            return Results.BadRequest(new {
                error = "invalid_grant", error_description = "PKCE verification failed"
            });
        }

        var issued = await tokenStorage.CreateSessionAsync(
            completed.Credential, completed.Principal, clientId: completed.ClientId).ConfigureAwait(false);
        clients.MarkSignedIn(completed.ClientId);

        return Results.Ok(new {
            access_token = issued.AccessToken,
            token_type = "Bearer",
            expires_in = AccessTokenExpiresIn,
            refresh_token = issued.RefreshToken,
            resource = boundResource
        });
    }

    private static async Task<IResult> HandleRefreshToken(
        AppConfig config,
        ITokenStore tokenStorage,
        ClientRegistrationStore clients,
        ILogger logger,
        string? refresh_token,
        string? client_id,
        string? resource,
        long nowMs) {
        if (string.IsNullOrEmpty(refresh_token)) {
            return Results.BadRequest(new {
                error = "invalid_request", error_description = "Missing refresh_token"
            });
        }

        if (!OAuthResourceValidation.IsValid(config, resource)) {
            return Results.BadRequest(new {
                error = "invalid_target",
                error_description = "Requested resource is not supported by this authorization server"
            });
        }

        // One-time-use rotation: the supplied refresh_token is now invalid; client
        // must use the new value we return.
        var redemption = await tokenStorage.RedeemRefreshTokenAsync(refresh_token).ConfigureAwait(false);
        if (redemption is not { Status: RefreshRedemptionStatus.Rotated, Tokens: { } tokens, Session: { } session }) {
            switch (redemption.Status) {
                case RefreshRedemptionStatus.Reused:
                    logger.LogWarning("Refresh token reuse detected; session revoked | mcr={Hint}",
                        SecretRedactor.Hint(refresh_token));
                    return InvalidGrant("Unknown or already-rotated refresh token");
                case RefreshRedemptionStatus.SessionExpired:
                    logger.LogInformation("Refresh rejected — session exceeded its maximum age | mcr={Hint}",
                        SecretRedactor.Hint(refresh_token));
                    return InvalidGrant("Session expired; sign in again");
                default:
                    logger.LogWarning("Refresh rejected — unknown refresh token | mcr={Hint}",
                        SecretRedactor.Hint(refresh_token));
                    return InvalidGrant("Unknown or already-rotated refresh token");
            }
        }

        // Public clients must send client_id (RFC 6749 3.2.1); another client holding this token means it leaked.
        if (session.ClientId is { } issuedTo && !string.Equals(client_id, issuedTo, StringComparison.Ordinal)) {
            await tokenStorage.InvalidateSessionAsync(session.SessionId).ConfigureAwait(false);
            logger.LogWarning("Refresh token presented by another client; session revoked | mcr={Hint}", SecretRedactor.Hint(refresh_token));
            return InvalidGrant("The refresh token was issued to a different client; sign in again");
        }

        if (!SessionValidity.IsUsable(session, nowMs)) {
            await tokenStorage.InvalidateSessionAsync(session.SessionId).ConfigureAwait(false);
            return InvalidGrant("The Meraki sign-in expired; sign in again");
        }

        clients.MarkSignedIn(session.ClientId);
        logger.LogInformation("Refresh OK | mcp={Hint} expiresIn={Seconds}s",
            SecretRedactor.Hint(tokens.AccessToken), AccessTokenExpiresIn);

        return Results.Ok(new {
            access_token = tokens.AccessToken,
            token_type = "Bearer",
            expires_in = AccessTokenExpiresIn,
            refresh_token = tokens.RefreshToken,
            resource = OAuthResourceValidation.BindResource(config, resource)
        });
    }

    private static int AccessTokenExpiresIn => (int)TokenLifetime.AccessTokenTtl.TotalSeconds;

    private static IResult InvalidGrant(string description) =>
        Results.BadRequest(new { error = "invalid_grant", error_description = description });

    internal sealed class TokenMarker { }
}
