using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using MerakiMcp.Modules.Common.Models;
using MerakiMcp.Modules.Common.Security;
using MerakiMcp.Modules.Mcp;

namespace MerakiMcp.Modules.Meraki.SignIn;

internal enum MerakiCodeSource {
    Authenticator,
    Sms,
    Email
}

/// <summary>Either a finished sign-in (<see cref="Principal"/> set) or one that waits for a code (<see cref="Code"/> set).</summary>
internal sealed record MerakiLoginResult(MerakiSession Session, string? Principal, MerakiCodeSource? Code);

internal sealed class MerakiSignInException : Exception {
    public MerakiSignInException() {
    }

    public MerakiSignInException(string message) : base(message) {
    }

    public MerakiSignInException(string message, Exception innerException) : base(message, innerException) {
    }

    internal MerakiSignInException(string message, MerakiSession session) : base(message) {
        Session = session;
    }

    /// <summary>Meraki checked the password or code and refused it.</summary>
    public bool Rejected => Session is not null;

    /// <summary>The login can't go on; the user has to start again with the password.</summary>
    internal bool StartOver { get; init; }

    /// <summary>The login as it stands after a refusal, for the next try.</summary>
    internal MerakiSession? Session { get; }
}

/// <summary>
/// Signs a user in the way Meraki's dashboard login page does (an undocumented interface): email lookup, password,
/// verification code, then the redirects to the user's dashboard host.
/// </summary>
internal sealed class MerakiLogin(MerakiSettings settings, IHttpClientFactory httpClientFactory, ILogger<MerakiLogin> logger) {
    internal const string HttpClientName = "meraki-login";
    internal static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);
    internal static readonly string UserAgent = $"Mozilla/5.0 (compatible; meraki-mcp/{McpRuntime.Version})";
    private const int MaxRedirects = 10;
    private const int MaxReasonChars = 300;

    internal async Task<MerakiLoginResult> StartAsync(string email, string password, CancellationToken cancellationToken) {
        var jar = new MerakiCookieJar();
        var page = await SendAsync(jar, HttpMethod.Get, new Uri(settings.Url + "/login/dashboard_login"), null, null, cancellationToken).ConfigureAwait(false);
        var origin = page.Url.GetLeftPart(UriPartial.Authority);

        var lookup = await CallAsync(jar, origin, "/login/email_lookup?email=" + Uri.EscapeDataString(email), null, cancellationToken).ConfigureAwait(false);
        var method = Text(lookup, "auth_method") ?? "";
        if (!method.Contains("password", StringComparison.Ordinal)) {
            logger.LogInformation("Sign-in refused: the account has no Meraki password | method={Method}", LogValue.Clean(method));
            throw new MerakiSignInException(
                "This account signs in to Meraki through SSO, which this server can't use. Use a Meraki account that has its own password.");
        }

        var reply = await CallAsync(jar, origin, "/login/login", new { email, password, go = "" }, cancellationToken).ConfigureAwait(false);
        return await AdvanceAsync(jar, origin, reply, verifying: false, cancellationToken).ConfigureAwait(false);
    }

    internal async Task<MerakiLoginResult> VerifyAsync(
        MerakiSession session, MerakiCodeSource source, string code, CancellationToken cancellationToken) {
        var jar = new MerakiCookieJar(session.Cookies);
        var reply = source == MerakiCodeSource.Email
            ? await CallAsync(jar, session.Origin, "/login/do_otp_auth", new { code, go = "" }, cancellationToken).ConfigureAwait(false)
            : await CallAsync(jar, session.Origin, "/login/do_sms_auth", new { code, remember = false, go = "" }, cancellationToken).ConfigureAwait(false);
        return await AdvanceAsync(jar, session.Origin, reply, verifying: true, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Opens one of the user's organizations from its dashboard address; the login passed in keeps working.</summary>
    internal async Task<MerakiSession> OpenOrganizationAsync(MerakiSession session, Uri address, CancellationToken cancellationToken) {
        var jar = new MerakiCookieJar(session.Cookies);
        var page = await SendAsync(jar, HttpMethod.Get, address, null, null, cancellationToken).ConfigureAwait(false);
        if (page.Status != HttpStatusCode.OK || page.Url.AbsolutePath.StartsWith("/login", StringComparison.Ordinal)) {
            logger.LogWarning("Meraki didn't open an organization | host={Host} status={Status}", LogValue.Clean(page.Url.Host), (int)page.Status);
            throw new MerakiSignInException(
                "Meraki didn't open this organization for your sign-in. It may ask for its own sign-in: open it in the Meraki dashboard to check.");
        }
        return new MerakiSession(page.Url.GetLeftPart(UriPartial.Authority), jar.Lasting);
    }

    /// <summary>Signs the session out at Meraki; false when it may still be active there.</summary>
    internal async Task<bool> SignOutAsync(MerakiSession session, CancellationToken cancellationToken) {
        try {
            var jar = new MerakiCookieJar(session.Cookies);
            await SendAsync(jar, HttpMethod.Get, new Uri(session.Origin + "/login/logout"), null, null, cancellationToken).ConfigureAwait(false);
            // The original cookies, because signing out clears the jar's.
            var (status, _) = await IdentityAsync(new MerakiCookieJar(session.Cookies), session.Origin, cancellationToken).ConfigureAwait(false);
            if (status == HttpStatusCode.Unauthorized) {
                return true;
            }
            logger.LogWarning("Meraki session still answers after sign-out | status={Status}", (int)status);
        } catch (Exception ex) when (ex is HttpRequestException or MerakiSignInException
            || (ex is TaskCanceledException && !cancellationToken.IsCancellationRequested)) {
            logger.LogWarning("Meraki sign-out failed | error={Error}", ex.GetType().Name);
        }
        return false;
    }

    private async Task<MerakiLoginResult> AdvanceAsync(
        MerakiCookieJar jar, string origin, JsonElement reply, bool verifying, CancellationToken cancellationToken) {
        if (Text(reply, "mode") == "org_choose" && Text(reply, "eid") is { } organization) {
            var choose = $"/login/org_choose?eid={Uri.EscapeDataString(organization)}&go=%2Fmanage%2Foverviews&magnetic_login=true";
            reply = await CallAsync(jar, origin, choose, null, cancellationToken).ConfigureAwait(false);
            if (Text(reply, "url") is null) {
                logger.LogWarning("Meraki didn't open the first organization; trying once more | mode={Mode}", LogValue.Clean(Text(reply, "mode")));
                await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);
                reply = await CallAsync(jar, origin, choose, null, cancellationToken).ConfigureAwait(false);
            }
            if (Text(reply, "url") is null) {
                throw new MerakiSignInException("Meraki accepted your sign-in but didn't finish it. Sign in again.") { StartOver = true };
            }
        }
        if (Text(reply, "url") is { } url) {
            return await FinishAsync(jar, new Uri(new Uri(origin), url), cancellationToken).ConfigureAwait(false);
        }
        var mode = Text(reply, "mode");
        logger.LogInformation("Meraki sign-in step | mode={Mode}", LogValue.Clean(mode));
        MerakiLoginResult Wait(MerakiCodeSource source) => new(new MerakiSession(origin, jar.Lasting), null, source);
        return mode switch {
            "two_factor" => Wait(MerakiCodeSource.Authenticator),
            "sms" => Wait(MerakiCodeSource.Sms),
            "one_time_password" => Wait(MerakiCodeSource.Email),
            "captcha" => throw new MerakiSignInException(
                "Meraki asked for a CAPTCHA, which this server can't show. Check that you can sign in at Meraki's own dashboard, wait a few minutes, then try again."),
            "two_factor_setup" => throw new MerakiSignInException(
                "Meraki wants this account to set up two-factor authentication. Sign in to the Meraki dashboard once to finish, then try again."),
            "reset_password" => throw new MerakiSignInException(
                "Meraki wants a new password for this account. Sign in to the Meraki dashboard to change it, then try again."),
            "login" when verifying => throw new MerakiSignInException(
                "Meraki ended this sign-in before it was finished. Sign in again.", new MerakiSession(origin, jar.Lasting)) { StartOver = true },
            _ when Text(reply, "error") is { } error => throw Refused(error, verifying, new MerakiSession(origin, jar.Lasting)),
            _ => throw new MerakiSignInException("Meraki answered with a sign-in step this server doesn't recognise.")
        };
    }

    private async Task<MerakiLoginResult> FinishAsync(MerakiCookieJar jar, Uri url, CancellationToken cancellationToken) {
        var landing = await SendAsync(jar, HttpMethod.Get, url, null, null, cancellationToken).ConfigureAwait(false);
        var origin = landing.Url.GetLeftPart(UriPartial.Authority);
        var (status, me) = await IdentityAsync(jar, origin, cancellationToken).ConfigureAwait(false);
        if (status != HttpStatusCode.OK) {
            logger.LogWarning("Meraki's API refused a new sign-in | status={Status}", (int)status);
            throw new MerakiSignInException("Meraki accepted the sign-in, but its API didn't. Try again.");
        }
        var name = Text(me, "name");
        var email = Text(me, "email") ?? "unknown";
        return new MerakiLoginResult(
            new MerakiSession(origin, jar.Lasting), LogValue.Clean(string.IsNullOrWhiteSpace(name) ? email : $"{name} ({email})"), null);
    }

    private async Task<(HttpStatusCode Status, JsonElement Body)> IdentityAsync(MerakiCookieJar jar, string origin, CancellationToken cancellationToken) {
        var reply = await SendAsync(jar, HttpMethod.Get, new Uri(origin + MerakiSettings.ApiPath + "/administered/identities/me"), "", null, cancellationToken).ConfigureAwait(false);
        return (reply.Status, reply.Status == HttpStatusCode.OK ? Parse(reply.Body) : default);
    }

    /// <summary>One step of the login page's JSON interface; a null body sends a GET.</summary>
    private async Task<JsonElement> CallAsync(MerakiCookieJar jar, string origin, string path, object? body, CancellationToken cancellationToken) {
        var csrf = await CsrfAsync(jar, origin, cancellationToken).ConfigureAwait(false);
        var reply = await SendAsync(jar, body is null ? HttpMethod.Get : HttpMethod.Post, new Uri(origin + path), csrf,
            body is null ? null : JsonSerializer.Serialize(body), cancellationToken).ConfigureAwait(false);
        var json = Parse(reply.Body);
        if (reply.Status != HttpStatusCode.OK && Text(json, "error") is null) {
            logger.LogWarning("Meraki refused a sign-in step | path={Path} status={Status}", LogValue.Path(path), (int)reply.Status);
            throw new MerakiSignInException(reply.Status == HttpStatusCode.TooManyRequests
                ? "Meraki is limiting sign-in attempts. Wait a few minutes, then try again."
                : $"Meraki refused the sign-in ({(int)reply.Status}).");
        }
        return json;
    }

    private async Task<string> CsrfAsync(MerakiCookieJar jar, string origin, CancellationToken cancellationToken) {
        var reply = await SendAsync(jar, HttpMethod.Get, new Uri(origin + "/csrf/token"), "", null, cancellationToken).ConfigureAwait(false);
        return Text(Parse(reply.Body), "csrf_token")
            ?? throw new MerakiSignInException("Meraki's sign-in page has changed in a way this server doesn't recognise.");
    }

    /// <param name="jar">Cookies to send and collect.</param>
    /// <param name="method">GET, or POST with <paramref name="json"/>.</param>
    /// <param name="url">First address; redirects are followed on Meraki's hosts only.</param>
    /// <param name="csrf">Null asks for a page; otherwise asks for JSON, with this token unless empty.</param>
    /// <param name="json">Request body.</param>
    /// <param name="cancellationToken">Cancels the exchange.</param>
    private async Task<(HttpStatusCode Status, Uri Url, string Body)> SendAsync(
        MerakiCookieJar jar, HttpMethod method, Uri url, string? csrf, string? json, CancellationToken cancellationToken) {
        var http = httpClientFactory.CreateClient(HttpClientName);
        for (var hops = 0; ; hops++) {
            if (!settings.IsMerakiHost(url)) {
                logger.LogWarning("Meraki sign-in left Meraki's hosts | host={Host}", LogValue.Clean(url.Host));
                throw new MerakiSignInException("Meraki sent this sign-in to another site, which this server can't follow.");
            }
            using var request = new HttpRequestMessage(method, url);
            request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(csrf is null ? "text/html" : "application/json"));
            if (jar.HeaderFor(url) is { Length: > 0 } cookies) {
                request.Headers.TryAddWithoutValidation("Cookie", cookies);
            }
            if (!string.IsNullOrEmpty(csrf)) {
                request.Headers.TryAddWithoutValidation("X-CSRF-Token", csrf);
            }
            if (json is not null) {
                request.Content = new StringContent(json, Encoding.UTF8, "application/json");
            }
            using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            jar.Absorb(url, response.Headers);
            if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } location && method == HttpMethod.Get && hops < MaxRedirects) {
                url = new Uri(url, location);
                csrf = string.IsNullOrEmpty(csrf) ? csrf : "";
                continue;
            }
            return (response.StatusCode, url, await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
        }
    }

    private MerakiSignInException Refused(string reason, bool verifying, MerakiSession session) {
        var clean = LogValue.Clean(reason).Trim();
        logger.LogWarning("Meraki refused a sign-in | step={Step} reason={Reason}",
            verifying ? "code" : "password", clean.Length <= MaxReasonChars ? clean : clean[..MaxReasonChars] + "…");
        return new MerakiSignInException(verifying
            ? "Meraki didn't accept that code. Enter the current one from your app or message."
            : "Meraki didn't accept that email and password. Check them, then try again.", session);
    }

    private static JsonElement Parse(string body) {
        try {
            return JsonElement.Parse(body);
        } catch (JsonException) {
            return default;
        }
    }

    private static string? Text(JsonElement e, string name) =>
        e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v) ? null
        : v.ValueKind switch {
            JsonValueKind.String when v.GetString() is { Length: > 0 } text => text,
            JsonValueKind.Number => v.GetRawText(),
            _ => null
        };
}
