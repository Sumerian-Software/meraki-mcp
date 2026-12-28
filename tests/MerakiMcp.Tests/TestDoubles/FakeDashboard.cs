using System.Net;
using System.Text;
using System.Text.Json;
using MerakiMcp.Modules.Common.Models;

namespace MerakiMcp.Tests.TestDoubles;

internal sealed record DashboardRequest(string Method, Uri Url, string? Session, string? Csrf, string? Body) {
    internal string Path => Url.AbsolutePath;
    internal string Call => $"{Method} {ApiPath}";
    internal string ApiPath => Path.StartsWith(MerakiSettings.ApiPath, StringComparison.Ordinal) ? Path[MerakiSettings.ApiPath.Length..] : Path;
}

/// <summary>Stands in for Meraki's dashboard: its login page, its organizations and its API.</summary>
internal sealed class FakeDashboard : HttpMessageHandler {
    internal const string Email = "alice@example.com";
    internal const string Password = "right";
    internal const string Code = "123456";
    internal const string Serial = "Q2XX-XXXX-XXXX";
    internal const string SessionCookie = "dash_auth";

    private readonly Lock _gate = new();
    private readonly List<DashboardRequest> _requests = [];
    private readonly HashSet<string> _ended = [];
    private readonly Dictionary<string, string> _csrf = [];
    private int _issued;

    /// <summary>Organization names by id.</summary>
    internal Dictionary<string, string> Organizations { get; } = new() { ["1"] = "Acme" };

    /// <summary>The organization of each <c>networks/{id}</c> or <c>devices/{serial}</c>.</summary>
    internal Dictionary<string, string> Places { get; } = new() { [$"devices/{Serial}"] = "1", ["networks/N_1"] = "1" };

    /// <summary>Organizations that send the browser back to the login page.</summary>
    internal HashSet<string> Closed { get; } = [];

    /// <summary>Answers API calls of an open organization; null falls back to an empty list or the device.</summary>
    internal Func<DashboardRequest, HttpResponseMessage?>? Api { get; set; }

    /// <summary>Answers API calls before the session is checked; null handles them as usual.</summary>
    internal Func<DashboardRequest, HttpResponseMessage?>? Front { get; set; }

    internal string AuthMethod { get; set; } = "password";

    /// <summary>The step Meraki asks for after the right password, such as <c>two_factor</c>.</summary>
    internal string? Step { get; set; }

    internal string LandingUrl { get; set; } = MerakiTestHelpers.ShardUrl + "/o/1/manage/home";

    internal int FailedOrganizationChoices { get; set; }

    internal Exception? Unreachable { get; set; }

    internal TimeSpan Delay { get; set; }

    internal HttpStatusCode? Outage { get; set; }

    internal IReadOnlyList<DashboardRequest> Requests {
        get {
            lock (_gate) {
                return [.. _requests];
            }
        }
    }

    /// <summary>API calls about an organization, network or device.</summary>
    internal IReadOnlyList<DashboardRequest> ApiCalls => [.. Requests.Where(r =>
        r.Path.StartsWith(MerakiSettings.ApiPath, StringComparison.Ordinal) && r.ApiPath is not ("/organizations" or "/administered/identities/me"))];

    internal IReadOnlyList<DashboardRequest> Writes => [.. ApiCalls.Where(r => r.Method != "GET")];

    internal void End(string session) {
        lock (_gate) {
            _ended.Add(session);
        }
    }

    internal void EndAll() {
        lock (_gate) {
            _ended.UnionWith(_requests.Select(r => r.Session).OfType<string>());
        }
    }

    internal static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    internal static HttpResponseMessage Redirect(string location, HttpStatusCode status = HttpStatusCode.Found) {
        var response = new HttpResponseMessage(status);
        response.Headers.Location = new Uri(location, UriKind.RelativeOrAbsolute);
        return response;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
        cancellationToken.ThrowIfCancellationRequested();
        await Task.Delay(Delay, cancellationToken);
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        var received = new DashboardRequest(request.Method.Method, request.RequestUri!, Cookie(request),
            request.Headers.TryGetValues("X-CSRF-Token", out var csrf) ? csrf.First() : null, body);
        lock (_gate) {
            _requests.Add(received);
            if (Unreachable is { } failure) {
                throw failure;
            }
            return Outage is { } outage ? new HttpResponseMessage(outage) : Respond(received);
        }
    }

    private static string? Cookie(HttpRequestMessage request) =>
        request.Headers.TryGetValues("Cookie", out var values)
            ? values.SelectMany(v => v.Split("; ")).Select(p => p.Split('=', 2)).Where(p => p[0] == SessionCookie).Select(p => p[1]).LastOrDefault()
            : null;

    private bool SignedIn(DashboardRequest request) => request.Session is { Length: > 0 } session && !_ended.Contains(session);

    private HttpResponseMessage Respond(DashboardRequest request) => request.Path switch {
        "/csrf/token" => Json($$"""{"csrf_token":"{{_csrf[request.Url.Host] = "csrf-" + ++_issued}}"}"""),
        "/login/logout" => Logout(request),
        _ when request.Path.StartsWith("/login/", StringComparison.Ordinal) => Login(request),
        _ when request.Path.StartsWith("/o/", StringComparison.Ordinal) => Open(request),
        _ => CallApi(request)
    };

    private bool HasToken(DashboardRequest request) => request.Csrf is { } token && _csrf.GetValueOrDefault(request.Url.Host) == token;

    private HttpResponseMessage Logout(DashboardRequest request) {
        _ended.Add(request.Session ?? "");
        return new HttpResponseMessage(HttpStatusCode.OK);
    }

    private HttpResponseMessage Login(DashboardRequest request) {
        if (request.Path == "/login/dashboard_login") {
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html></html>", Encoding.UTF8, "text/html") };
        }
        if (!HasToken(request)) {
            return new HttpResponseMessage(HttpStatusCode.Forbidden);
        }
        return request.Path switch {
            "/login/email_lookup" => Json($$"""{"auth_method":"{{AuthMethod}}"}"""),
            "/login/login" => Field(request, "password") != Password ? Json("""{"mode":"login","error":"Invalid email or password"}""")
                : Step is { } step ? Json($$"""{"mode":"{{step}}"}""")
                : Json("""{"mode":"org_choose","eid":"1"}"""),
            "/login/do_sms_auth" or "/login/do_otp_auth" => Field(request, "code") == Code
                ? Json("""{"mode":"org_choose","eid":"1"}""")
                : Json("""{"error":"Invalid code"}"""),
            "/login/org_choose" => FailedOrganizationChoices-- > 0 ? Json("""{"mode":"org_choose"}""") : Json($$"""{"url":"{{LandingUrl}}"}"""),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound)
        };
    }

    private static string? Field(DashboardRequest request, string name) =>
        JsonElement.Parse(request.Body!).GetProperty(name).GetString();

    private HttpResponseMessage Open(DashboardRequest request) {
        var parts = request.Path.Split('/');
        var landing = parts[^1] == "home";
        if (Closed.Contains(parts[2]) || (!landing && !SignedIn(request))) {
            return Redirect("/login/dashboard_login");
        }
        var response = new HttpResponseMessage(HttpStatusCode.OK);
        response.Headers.Add("Set-Cookie", $"{SessionCookie}={(landing ? "login" : "org-" + parts[2])}-{++_issued}; Path=/; Secure; HttpOnly");
        return response;
    }

    private HttpResponseMessage CallApi(DashboardRequest request) {
        if (Front?.Invoke(request) is { } answer) {
            return answer;
        }
        if (!SignedIn(request)) {
            return Json("""{"errors":["Invalid API key"]}""", HttpStatusCode.Unauthorized);
        }
        switch (request.ApiPath) {
            case "/administered/identities/me":
                return Json($$"""{"name":"Alice Example","email":"{{Email}}"}""");
            case "/organizations" when request.Method == "GET":
                return Json(JsonSerializer.Serialize(Organizations.Select(o => new {
                    id = o.Key, name = o.Value, url = $"{MerakiTestHelpers.ShardUrl}/o/{o.Key}/manage/organization/overview"
                })));
        }
        var parts = request.ApiPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var organization = parts[0] == "organizations" ? parts[1] : Places.GetValueOrDefault($"{parts[0]}/{parts[1]}");
        if (organization is null || !request.Session!.StartsWith($"org-{organization}-", StringComparison.Ordinal)) {
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
        if (request.Method != "GET" && !HasToken(request)) {
            return Json("""{"errors":["Invalid CSRF token"]}""", HttpStatusCode.Forbidden);
        }
        return Api?.Invoke(request)
            ?? (parts is ["devices", var serial]
                ? Json($$"""{"serial":"{{serial}}","name":"Core switch","model":"MS225-48","networkId":"N_1"}""")
                : Json("[]"));
    }
}
