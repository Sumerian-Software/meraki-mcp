using System.Globalization;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Mvc;
using MerakiMcp.Modules.Authentication.Models;
using MerakiMcp.Modules.Authentication.Services;
using MerakiMcp.Modules.Common.Models;
using MerakiMcp.Modules.Meraki.SignIn;
using MerakiMcp.Modules.Web;

namespace MerakiMcp.Modules.Authentication.Endpoints;

/// <summary>Browser sign-in: the user's Meraki email and password, then a verification code when Meraki asks for one.</summary>
internal static class SignInEndpoints {
    internal const long PendingLifetimeMs = 10 * 60 * 1000;
    private const int MaxEmailChars = 128;
    private const int MaxCodeChars = 32;

    public static void MapSignIn(this IEndpointRouteBuilder app) {
        app.MapGet("/signin", Page).RequireRateLimiting("oauth");
        app.MapPost("/signin/password", Password).DisableAntiforgery().RequireRateLimiting("oauth");
        app.MapPost("/signin/code", Code).DisableAntiforgery().RequireRateLimiting("oauth");
    }

    internal static string NewState() =>
        Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLower(CultureInfo.InvariantCulture);

    internal static string SignInUrl(AppConfig config, string state) =>
        $"{AppConfigRuntime.ResolveAuthBaseUrl(config)}/signin?state={Uri.EscapeDataString(state)}";

    internal static string PasswordUrl(AppConfig config) => AppConfigRuntime.ResolveAuthBaseUrl(config) + "/signin/password";

    internal static string CodeUrl(AppConfig config) => AppConfigRuntime.ResolveAuthBaseUrl(config) + "/signin/code";

    private static IResult Page(AppConfig config, IOAuthFlowStore flowStore, [FromQuery] string? state) {
        if (!TryTake(flowStore, state, out var pending)) {
            return ServerPages.Expired(config);
        }
        flowStore.AddPending(state!, pending);
        return pending.Login is null
            ? ServerPages.Password(config, state!, Requester(pending))
            : ServerPages.Code(config, state!, pending.CodeSource);
    }

    /// <summary>Where the sign-in will hand its access: shown so a user can spot a sign-in link someone else started.</summary>
    internal static string? Requester(PendingAuth pending) =>
        pending.IsDirectLogin ? null
        : Uri.TryCreate(pending.ClientRedirectUri, UriKind.Absolute, out var uri) ? uri.Authority : pending.ClientRedirectUri;

    private static async Task<IResult> Password(
        AppConfig config,
        IOAuthFlowStore flowStore,
        ITokenStore tokenStore,
        MerakiLogin login,
        SignInThrottle throttle,
        ILogger<SignInMarker> logger,
        [FromForm] string? state,
        [FromForm] string? email,
        [FromForm] string? password,
        CancellationToken cancellationToken) {
        if (!TryTake(flowStore, state, out var pending) || pending.Login is not null) {
            return ServerPages.Expired(config);
        }
        email = email?.Trim();
        IResult Retry(string error, MerakiSession? current = null) {
            flowStore.AddPending(state!, pending);
            return ServerPages.Password(config, state!, Requester(pending), email, error);
        }
        if (string.IsNullOrEmpty(email) || email.Length > MaxEmailChars || string.IsNullOrEmpty(password)) {
            return Retry("Enter your email and password.");
        }
        return await AttemptAsync(
            ct => login.StartAsync(email, password, ct), pending, state!, email, Retry,
            config, flowStore, tokenStore, throttle, logger, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<IResult> Code(
        AppConfig config,
        IOAuthFlowStore flowStore,
        ITokenStore tokenStore,
        MerakiLogin login,
        SignInThrottle throttle,
        ILogger<SignInMarker> logger,
        [FromForm] string? state,
        [FromForm] string? code,
        CancellationToken cancellationToken) {
        if (!TryTake(flowStore, state, out var pending) || pending.Login is not { } session || pending.Email is not { } email) {
            return ServerPages.Expired(config);
        }
        code = code?.Trim();
        IResult Retry(string error, MerakiSession? current = null) {
            flowStore.AddPending(state!, pending with { Login = current ?? session });
            return ServerPages.Code(config, state!, pending.CodeSource, error);
        }
        if (string.IsNullOrEmpty(code) || code.Length > MaxCodeChars) {
            return Retry("Enter the code.");
        }
        return await AttemptAsync(
            ct => login.VerifyAsync(session, pending.CodeSource, code, ct), pending, state!, email, Retry,
            config, flowStore, tokenStore, throttle, logger, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<IResult> AttemptAsync(
        Func<CancellationToken, Task<MerakiLoginResult>> attempt, PendingAuth pending, string state, string email, Func<string, MerakiSession?, IResult> retry,
        AppConfig config, IOAuthFlowStore flowStore, ITokenStore tokenStore, SignInThrottle throttle, ILogger logger,
        CancellationToken cancellationToken) {
        if (!throttle.TryReserve(email)) {
            logger.LogWarning("Sign-in blocked after repeated failures | state={StateHint}", SecretRedactor.Hint(state));
            return retry($"Too many attempts for this account. Wait {SignInThrottle.Window.TotalMinutes:0} minutes, then try again.", null);
        }
        MerakiLoginResult result;
        try {
            result = await attempt(cancellationToken).ConfigureAwait(false);
        } catch (MerakiSignInException ex) {
            if (!ex.Rejected) {
                throttle.Refund(email);
            }
            logger.LogWarning("Meraki sign-in refused | rejected={Rejected} state={StateHint}", ex.Rejected, SecretRedactor.Hint(state));
            if (ex.StartOver) {
                flowStore.AddPending(state, pending with { Login = null });
                return ServerPages.Password(config, state, Requester(pending), email, ex.Message);
            }
            return retry(ex.Message, ex.Session);
        } catch (Exception ex) when (ex is HttpRequestException || (ex is TaskCanceledException && !cancellationToken.IsCancellationRequested)) {
            throttle.Refund(email);
            logger.LogWarning("Meraki sign-in failed | error={Error} state={StateHint}", ex.GetType().Name, SecretRedactor.Hint(state));
            return retry("Meraki could not be reached. Try again.", null);
        }
        if (result.Code is { } source) {
            flowStore.AddPending(state, pending with { Login = result.Session, CodeSource = source, Email = email });
            return ServerPages.Code(config, state, source);
        }
        throttle.Succeeded(email);
        return await SignInCompletion.CompleteAsync(pending, result.Session, result.Principal, tokenStore, flowStore, logger).ConfigureAwait(false);
    }

    private static bool TryTake(IOAuthFlowStore flowStore, string? state, out PendingAuth pending) {
        pending = null!;
        if (string.IsNullOrEmpty(state) || !flowStore.TryRemovePending(state, out var found) || found is null) {
            return false;
        }
        if (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() > found.Expires) {
            return false;
        }
        pending = found;
        return true;
    }

    internal sealed class SignInMarker { }
}

internal static class SignInCompletion {
    internal static async Task<IResult> CompleteAsync(
        PendingAuth pending, MerakiSession session, string? principal, ITokenStore tokenStore, IOAuthFlowStore flowStore,
        ILogger logger) {
        if (pending.IsDirectLogin) {
            var prior = await tokenStore.GetDefaultTokenAsync().ConfigureAwait(false);
            var issued = await tokenStore.CreateSessionAsync(session.Serialize(), principal, desktop: true).ConfigureAwait(false);
            if (prior is not null) {
                await tokenStore.InvalidateSessionAsync(prior.SessionId).ConfigureAwait(false);
                logger.LogInformation("Direct login replaced prior session | prior={Hint}", SecretRedactor.Hint(prior.SessionId));
            }
            logger.LogInformation("Direct login OK | mcpToken={Hint}", SecretRedactor.Hint(issued.AccessToken));
            return Results.Redirect(pending.ClientRedirectUri);
        }

        flowStore.AddCompleted(pending.ClientCode, new CompletedAuth {
            Credential = session.Serialize(),
            Principal = principal,
            ClientCodeChallenge = pending.ClientCodeChallenge,
            ClientId = pending.ClientId,
            ClientRedirectUri = pending.ClientRedirectUri,
            Resource = pending.Resource,
            Expires = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + SignInEndpoints.PendingLifetimeMs
        });

        var redirectUri = new UriBuilder(pending.ClientRedirectUri);
        var query = System.Web.HttpUtility.ParseQueryString(redirectUri.Query);
        query["code"] = pending.ClientCode;
        if (!string.IsNullOrEmpty(pending.ClientState)) {
            query["state"] = pending.ClientState;
        }
        redirectUri.Query = query.ToString();

        logger.LogInformation("Sign-in complete | client={ClientId} codeHint={CodeHint}",
            SecretRedactor.Hint(pending.ClientId), SecretRedactor.Hint(pending.ClientCode));
        return Results.Redirect(redirectUri.ToString());
    }
}
