using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using MerakiMcp.Modules.Authentication.Models;
using MerakiMcp.Modules.Authentication.Services;
using MerakiMcp.Modules.Common.Models;
using MerakiMcp.Modules.Hosting;
using MerakiMcp.Modules.Meraki.SignIn;
using MerakiMcp.Tests.TestDoubles;
using Xunit;

namespace MerakiMcp.Tests;

[Collection("ProcessState")]
public sealed class OAuthFlowTests : IAsyncLifetime {
    private const string RedirectUri = "https://client.example/callback";

    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "meraki-mcp-oauth-" + Guid.NewGuid().ToString("N"));
    private readonly Dictionary<string, string?> _priorEnv = [];
    private readonly bool _priorFallback = TokenStoreRuntime.DisableDefaultFallback;
    private readonly FakeDashboard _meraki = new();
    private readonly ManualTimeProvider _clock = new();
    private string _signedInClientId = "";
    private WebApplication? _app;
    private HttpClient _client = null!;

    public async Task InitializeAsync() {
        Directory.CreateDirectory(_tempDir);
        SetEnv("MCP_ALLOW_OPEN_DCR", "1");
        SetEnv("MCP_DCR_INITIAL_ACCESS_TOKEN", null);
        SetEnv("MCP_DCR_ALLOWED_REDIRECT_URIS", RedirectUri);
        SetEnv("MCP_HTTP_STATELESS", null);
        SetEnv("MCP_TOOLSETS", null);
        SetEnv("MERAKI_TOKEN_STORE_BACKEND", null);
        SetEnv("MERAKI_DPKEY_DIR", Path.Combine(_tempDir, "dp-keys"));
        SetEnv("MERAKI_WEBHOOK_SECRET", null);
        SetEnv("MERAKI_API_CATALOG", "off");

        var config = new AppConfig {
            AuthBaseUrl = "http://localhost",
            PublicBaseUrl = "http://localhost",
            HttpPort = 3000,
            Meraki = new MerakiSettings {
                Url = MerakiTestHelpers.DashboardUrl,
                TokenStorePath = Path.Combine(_tempDir, "tokens.json")
            }
        };
        _app = HttpHost.Build([], config, DateTime.UtcNow, "text", builder => {
            builder.WebHost.UseTestServer();
            builder.Services.AddSingleton<IHttpClientFactory>(new SingleHttpClientFactory(new HttpClient(_meraki)));
            builder.Services.AddSingleton<TimeProvider>(_clock);
        });
        await _app.StartAsync();
        _client = _app.GetTestClient();
    }

    public async Task DisposeAsync() {
        _client?.Dispose();
        if (_app is not null) {
            await _app.DisposeAsync();
        }
        foreach (var (name, value) in _priorEnv) {
            Environment.SetEnvironmentVariable(name, value);
        }
        TokenStoreRuntime.DisableDefaultFallback = _priorFallback;
        try {
            Directory.Delete(_tempDir, recursive: true);
        } catch (IOException) {
        }
    }

    private void SetEnv(string name, string? value) {
        _priorEnv.TryAdd(name, Environment.GetEnvironmentVariable(name));
        Environment.SetEnvironmentVariable(name, value);
    }

    private static (string Verifier, string Challenge) Pkce() {
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        return (verifier, Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))));
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');


    private async Task<string> RegisterClientAsync() {
        using var response = await _client.PostAsJsonAsync("/register",
            new { redirect_uris = new[] { RedirectUri }, client_name = "oauth-flow-test" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("client_id").GetString()!;
    }

    private async Task<string> AuthorizeAsync(string clientId, string challenge) {
        using var authorize = await _client.GetAsync(
            $"/authorize?client_id={clientId}&redirect_uri={Uri.EscapeDataString(RedirectUri)}" +
            $"&code_challenge={challenge}&code_challenge_method=S256&state=client-state");
        Assert.Equal(HttpStatusCode.Redirect, authorize.StatusCode);
        var signIn = authorize.Headers.Location!;
        Assert.Equal("/signin", signIn.AbsolutePath);
        return QueryHelpers.ParseQuery(signIn.Query)["state"].ToString();
    }

    private async Task<string> StartSignInAsync() => await AuthorizeAsync(await RegisterClientAsync(), Pkce().Challenge);

    private Task<HttpResponseMessage> PasswordAsync(string state, string password = FakeDashboard.Password, string email = FakeDashboard.Email) =>
        _client.PostAsync("/signin/password", new FormUrlEncodedContent(new Dictionary<string, string> {
            ["state"] = state, ["email"] = email, ["password"] = password
        }));

    private Task<HttpResponseMessage> CodeAsync(string state, string code = FakeDashboard.Code) =>
        _client.PostAsync("/signin/code", new FormUrlEncodedContent(new Dictionary<string, string> { ["state"] = state, ["code"] = code }));

    private static async Task<string> PageAsync(HttpResponseMessage response) =>
        WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());

    private int PasswordChecks => _meraki.Requests.Count(r => r.Path == "/login/login");

    private static string CodeFrom(HttpResponseMessage response) {
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var back = response.Headers.Location!;
        Assert.StartsWith(RedirectUri, back.ToString(), StringComparison.Ordinal);
        var query = QueryHelpers.ParseQuery(back.Query);
        Assert.Equal("client-state", query["state"].ToString());
        return query["code"].ToString();
    }

    private Task<HttpResponseMessage> ExchangeCodeAsync(string clientId, string code, string verifier) =>
        _client.PostAsync("/token", new FormUrlEncodedContent(new Dictionary<string, string> {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["code_verifier"] = verifier,
            ["client_id"] = clientId,
            ["redirect_uri"] = RedirectUri
        }));


    private async Task<HttpResponseMessage> RefreshAsync(string refresh, string? clientId) {
        var form = new Dictionary<string, string> { ["grant_type"] = "refresh_token", ["refresh_token"] = refresh };
        if (clientId is not null) {
            form["client_id"] = clientId;
        }
        return await _client.PostAsync("/token", new FormUrlEncodedContent(form));
    }

    private async Task<JsonElement> SignInAsync() {
        _signedInClientId = await RegisterClientAsync();
        var (verifier, challenge) = Pkce();
        using var signedIn = await PasswordAsync(await AuthorizeAsync(_signedInClientId, challenge));
        using var token = await ExchangeCodeAsync(_signedInClientId, CodeFrom(signedIn), verifier);
        Assert.Equal(HttpStatusCode.OK, token.StatusCode);
        return await token.Content.ReadFromJsonAsync<JsonElement>();
    }

    private Task<UserTokenEntry?> SessionAsync(string bearer) => _app!.Services.GetRequiredService<ITokenStore>().GetTokenAsync(bearer);

    private async Task<HttpResponseMessage> CallToolAsync(string? bearer, string tool, object? arguments = null) {
        var parameters = new Dictionary<string, object> {
            ["_meta"] = new Dictionary<string, object> {
                ["io.modelcontextprotocol/protocolVersion"] = "2026-07-28",
                ["io.modelcontextprotocol/clientCapabilities"] = new { },
                ["io.modelcontextprotocol/clientInfo"] = new { name = "t", version = "0" }
            },
            ["name"] = tool,
            ["arguments"] = arguments ?? new { }
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, "/mcp") {
            Content = new StringContent(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 1, method = "tools/call", @params = parameters }),
                Encoding.UTF8, "application/json")
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        request.Headers.Add("MCP-Protocol-Version", "2026-07-28");
        request.Headers.Add("Mcp-Method", "tools/call");
        request.Headers.Add("Mcp-Name", tool);
        if (bearer is not null) {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        }
        return await _client.SendAsync(request);
    }

    private static async Task<string> ToolTextAsync(HttpResponseMessage response) {
        var body = await response.Content.ReadAsStringAsync();
        var data = body.Split('\n').Select(l => l.Trim())
            .LastOrDefault(l => l.StartsWith("data:", StringComparison.Ordinal))?["data:".Length..] ?? body;
        return JsonElement.Parse(data).GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!;
    }

    [Fact]
    public async Task Password_sign_in_ends_with_a_bearer_that_acts_as_the_Meraki_user() {
        var bearer = (await SignInAsync()).GetProperty("access_token").GetString()!;

        Assert.StartsWith("mcp_", bearer, StringComparison.Ordinal);
        var session = await SessionAsync(bearer);
        Assert.Equal("Alice Example (alice@example.com)", session!.Principal);
        var login = MerakiSession.Parse(session.Credential)!;
        Assert.Equal(MerakiTestHelpers.ShardUrl, login.Origin);
        Assert.DoesNotContain(FakeDashboard.Password, session.Credential, StringComparison.Ordinal);

        using var tool = await CallToolAsync(bearer, "meraki_list_organizations");
        Assert.Contains("Acme", await ToolTextAsync(tool), StringComparison.Ordinal);
        Assert.Equal(Assert.Single(login.Cookies).Value, _meraki.Requests.Last(r => r.ApiPath == "/organizations").Session);
    }

    [Fact]
    public async Task The_sign_in_page_names_who_gets_access_and_cannot_be_framed_or_cached() {
        var state = await StartSignInAsync();

        using var response = await _client.GetAsync($"/signin?state={state}");
        var page = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Signing in lets <code>client.example</code> act as you", page, StringComparison.Ordinal);
        Assert.Contains("name=\"password\"", page, StringComparison.Ordinal);
        Assert.Contains("action=\"http://localhost/signin/password\"", page, StringComparison.Ordinal);
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
        Assert.Contains("frame-ancestors 'none'", response.Headers.GetValues("Content-Security-Policy").Single(), StringComparison.Ordinal);
        Assert.Equal("no-store", response.Headers.CacheControl!.ToString());
    }

    [Theory]
    [InlineData("two_factor", "/login/do_sms_auth", "authenticator app")]
    [InlineData("sms", "/login/do_sms_auth", "your phone")]
    [InlineData("one_time_password", "/login/do_otp_auth", "your email address")]
    public async Task A_verification_code_finishes_the_sign_in(string step, string endpoint, string hint) {
        _meraki.Step = step;
        var clientId = await RegisterClientAsync();
        var (verifier, challenge) = Pkce();
        var state = await AuthorizeAsync(clientId, challenge);

        using var password = await PasswordAsync(state);
        Assert.Equal(HttpStatusCode.OK, password.StatusCode);
        Assert.Contains(hint, await PageAsync(password), StringComparison.Ordinal);
        using var wrong = await CodeAsync(state, "000000");
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        Assert.Contains("didn't accept that code", await PageAsync(wrong), StringComparison.Ordinal);
        using var right = await CodeAsync(state);

        using var token = await ExchangeCodeAsync(clientId, CodeFrom(right), verifier);
        Assert.Equal(HttpStatusCode.OK, token.StatusCode);
        Assert.Equal(2, _meraki.Requests.Count(r => r.Path == endpoint));
    }

    [Fact]
    public async Task A_code_is_refused_before_the_password_and_a_second_password_after_it() {
        _meraki.Step = "two_factor";
        using var early = await CodeAsync(await StartSignInAsync());
        var state = await StartSignInAsync();
        using (await PasswordAsync(state)) {
        }
        using var again = await PasswordAsync(state);

        Assert.Contains("expired", await PageAsync(early), StringComparison.Ordinal);
        Assert.Contains("expired", await PageAsync(again), StringComparison.Ordinal);
        Assert.Equal(1, PasswordChecks);
        Assert.DoesNotContain(_meraki.Requests, r => r.Path == "/login/do_sms_auth");
    }

    [Fact]
    public async Task A_wrong_password_can_be_corrected_on_the_same_page() {
        var state = await StartSignInAsync();

        using var wrong = await PasswordAsync(state, "wrong");
        var page = await PageAsync(wrong);
        using var right = await PasswordAsync(state);

        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        Assert.Contains("didn't accept that email and password", page, StringComparison.Ordinal);
        Assert.Contains($"value=\"{FakeDashboard.Email}\"", page, StringComparison.Ordinal);
        Assert.DoesNotContain("value=\"wrong\"", page, StringComparison.Ordinal);
        Assert.NotEmpty(CodeFrom(right));
    }

    [Fact]
    public async Task An_sso_account_is_refused_before_its_password_is_sent() {
        _meraki.AuthMethod = "saml";

        using var refused = await PasswordAsync(await StartSignInAsync());

        Assert.Contains("through SSO", await PageAsync(refused), StringComparison.Ordinal);
        Assert.Equal(0, PasswordChecks);
    }

    [Theory]
    [InlineData("captcha", "CAPTCHA")]
    [InlineData("two_factor_setup", "set up two-factor")]
    [InlineData("reset_password", "new password")]
    [InlineData("something_new", "doesn't recognise")]
    public async Task Steps_this_server_cannot_do_are_explained_and_not_counted_as_failures(string step, string message) {
        _meraki.Step = step;
        var state = await StartSignInAsync();

        for (var i = 0; i <= SignInThrottle.MaxFailures; i++) {
            using var page = await PasswordAsync(state);
            Assert.Contains(message, await PageAsync(page), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_sign_in_that_leaves_Merakis_hosts_is_stopped() {
        _meraki.LandingUrl = "https://attacker.example/o/1/manage/home";

        using var stopped = await PasswordAsync(await StartSignInAsync());

        Assert.Contains("to another site", await PageAsync(stopped), StringComparison.Ordinal);
        Assert.DoesNotContain(_meraki.Requests, r => r.Url.Host == "attacker.example");
    }

    [Theory]
    [InlineData(1, HttpStatusCode.Redirect)]
    [InlineData(2, HttpStatusCode.BadRequest)]
    public async Task Opening_the_first_organization_is_tried_twice(int failures, HttpStatusCode expected) {
        _meraki.FailedOrganizationChoices = failures;

        using var response = await PasswordAsync(await StartSignInAsync());

        Assert.Equal(expected, response.StatusCode);
        Assert.Equal(2, _meraki.Requests.Count(r => r.Path == "/login/org_choose"));
    }

    [Fact]
    public async Task An_email_with_five_recent_failures_is_refused_before_reaching_Meraki_until_the_window_passes() {
        for (var i = 0; i < SignInThrottle.MaxFailures; i++) {
            using (await PasswordAsync(await StartSignInAsync(), "wrong")) {
            }
        }
        var checks = PasswordChecks;

        using var locked = await PasswordAsync(await StartSignInAsync());
        Assert.Contains("Too many attempts for this account", await PageAsync(locked), StringComparison.Ordinal);
        Assert.Equal(checks, PasswordChecks);

        _clock.Advance(SignInThrottle.Window + TimeSpan.FromSeconds(1));
        using var ok = await PasswordAsync(await StartSignInAsync());
        Assert.Equal(HttpStatusCode.Redirect, ok.StatusCode);
    }

    [Fact]
    public async Task Wrong_codes_count_against_the_account() {
        _meraki.Step = "two_factor";
        var state = await StartSignInAsync();
        using (await PasswordAsync(state)) {
        }
        for (var i = 1; i < SignInThrottle.MaxFailures; i++) {
            using (await CodeAsync(state, "000000")) {
            }
        }

        using var locked = await CodeAsync(state);

        Assert.Contains("Too many attempts for this account", await PageAsync(locked), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("timeout")]
    [InlineData("refused")]
    [InlineData("outage")]
    public async Task Failures_on_Merakis_side_are_not_counted_as_wrong_passwords(string failure) {
        var state = await StartSignInAsync();
        _meraki.Unreachable = failure switch {
            "timeout" => new TaskCanceledException("Timed out.", new TimeoutException()),
            "refused" => new HttpRequestException("Connection refused"),
            _ => null
        };
        _meraki.Outage = failure == "outage" ? HttpStatusCode.BadGateway : null;
        for (var i = 0; i <= SignInThrottle.MaxFailures; i++) {
            using var page = await PasswordAsync(state);
            Assert.Equal(HttpStatusCode.BadRequest, page.StatusCode);
        }

        _meraki.Unreachable = null;
        _meraki.Outage = null;
        using var ok = await PasswordAsync(state);

        Assert.Equal(HttpStatusCode.Redirect, ok.StatusCode);
    }

    [Fact]
    public async Task An_unknown_state_shows_the_expired_page() {
        using var page = await _client.GetAsync("/signin?state=nope");
        using var password = await PasswordAsync("nope");

        Assert.Equal(HttpStatusCode.BadRequest, page.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, password.StatusCode);
        Assert.Empty(_meraki.Requests);
    }

    [Fact]
    public async Task Refresh_works_until_the_session_reaches_its_maximum_age() {
        var refresh = (await SignInAsync()).GetProperty("refresh_token").GetString()!;

        using var refreshed = await RefreshAsync(refresh, _signedInClientId);
        Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);
        var next = (await refreshed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("refresh_token").GetString()!;

        _clock.Advance(TimeSpan.FromDays(31));
        using var lapsed = await RefreshAsync(next, _signedInClientId);
        Assert.Equal(HttpStatusCode.BadRequest, lapsed.StatusCode);
        Assert.Equal("invalid_grant", (await lapsed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
    }

    [Theory]
    [InlineData("other-client")]
    [InlineData(null)]
    public async Task A_refresh_token_presented_by_another_client_or_none_revokes_the_session(string? presentedBy) {
        var tokens = await SignInAsync();
        var bearer = tokens.GetProperty("access_token").GetString()!;

        using var stolen = await RefreshAsync(tokens.GetProperty("refresh_token").GetString()!, presentedBy);

        Assert.Equal(HttpStatusCode.BadRequest, stolen.StatusCode);
        Assert.Equal("invalid_grant", (await stolen.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
        Assert.Null(await _app!.Services.GetRequiredService<ITokenStore>().GetTokenAsync(bearer));
    }

    [Fact]
    public async Task Sign_out_ends_the_login_at_Meraki_with_every_open_organization_and_the_session() {
        var bearer = (await SignInAsync()).GetProperty("access_token").GetString()!;
        using (await CallToolAsync(bearer, "meraki_list_networks")) {
        }

        using var signOut = await CallToolAsync(bearer, "meraki_sign_out");

        Assert.Contains("\"ended_at_meraki\":true", (await ToolTextAsync(signOut)).Replace(" ", "", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Equal(["login", "org"], _meraki.Requests.Where(r => r.Path == "/login/logout").Select(r => r.Session!.Split('-')[0]).Order());
        using var after = await CallToolAsync(bearer, "meraki_list_organizations");
        Assert.Equal(HttpStatusCode.Unauthorized, after.StatusCode);
    }

    [Fact]
    public async Task Exchanging_a_code_marks_the_client_as_used_and_the_code_works_once() {
        var clientId = await RegisterClientAsync();
        var (verifier, challenge) = Pkce();
        using var signedIn = await PasswordAsync(await AuthorizeAsync(clientId, challenge));
        var clients = _app!.Services.GetRequiredService<ClientRegistrationStore>();
        Assert.False(clients.Get(clientId)!.HasSignedIn);

        using var token = await ExchangeCodeAsync(clientId, CodeFrom(signedIn), verifier);
        using var replay = await ExchangeCodeAsync(clientId, CodeFrom(signedIn), verifier);

        Assert.Equal(HttpStatusCode.OK, token.StatusCode);
        Assert.True(clients.Get(clientId)!.HasSignedIn);
        Assert.Equal(HttpStatusCode.BadRequest, replay.StatusCode);
    }

    [Fact]
    public async Task A_bearer_without_sign_in_is_refused() {
        using var response = await CallToolAsync(null, "meraki_list_organizations");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Code_exchange_rejects_a_wrong_verifier() {
        var clientId = await RegisterClientAsync();
        var (_, challenge) = Pkce();
        var state = await AuthorizeAsync(clientId, challenge);
        using var signedIn = await PasswordAsync(state);

        using var wrong = await ExchangeCodeAsync(clientId, CodeFrom(signedIn), Pkce().Verifier);

        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
    }

    [Fact]
    public async Task Authorize_rejects_an_unregistered_redirect_uri() {
        var clientId = await RegisterClientAsync();

        using var response = await _client.GetAsync(
            $"/authorize?client_id={clientId}&redirect_uri={Uri.EscapeDataString("https://attacker.example/cb")}" +
            $"&code_challenge={Pkce().Challenge}&code_challenge_method=S256");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Login_in_http_mode_says_to_reconnect_and_starts_no_flow() {
        using var response = await _client.GetAsync("/login");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("reconnect the Meraki connector", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Empty(_meraki.Requests);
    }

    [Fact]
    public async Task Registration_limits_the_number_and_size_of_redirect_uris_and_the_body() {
        Task<HttpResponseMessage> Register(IEnumerable<string> uris) => _client.PostAsJsonAsync("/register", new { redirect_uris = uris });

        using var many = await Register(Enumerable.Repeat(RedirectUri, 11));
        using var longUri = await Register(["https://claude.ai/" + new string('a', 2048)]);
        using var huge = await _client.PostAsync("/register", new StringContent(
            JsonSerializer.Serialize(new { redirect_uris = Enumerable.Repeat(RedirectUri, 5000) }), Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.BadRequest, many.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, longUri.StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, huge.StatusCode);
    }

    [Fact]
    public async Task Pages_load_their_stylesheets_from_the_auth_base_url() {
        using var expired = await _client.GetAsync("/signin?state=nope");
        var page = await expired.Content.ReadAsStringAsync();
        var hrefs = Regex.Matches(page, "rel=\"stylesheet\" href=\"([^\"]+)\"").Select(m => m.Groups[1].Value).ToList();

        Assert.Equal(2, hrefs.Count);
        Assert.DoesNotContain("<style", page, StringComparison.Ordinal);
        foreach (var href in hrefs) {
            Assert.StartsWith("http://localhost/signin/assets/", href, StringComparison.Ordinal);
            using var css = await _client.GetAsync(href);
            Assert.Equal(HttpStatusCode.OK, css.StatusCode);
            Assert.Equal("text/css", css.Content.Headers.ContentType!.MediaType);
            Assert.True(css.Headers.CacheControl!.Public);
        }
    }

    [Fact]
    public async Task Fonts_named_in_the_stylesheet_load_from_another_origin() {
        var css = await _client.GetStringAsync("/signin/assets/pages.css");
        var fonts = Regex.Matches(css, "url\\(\"([^\"]+)\"\\)").Select(m => m.Groups[1].Value).ToList();

        Assert.Equal(3, fonts.Count);
        foreach (var font in fonts) {
            using var response = await _client.GetAsync("/signin/assets/" + font);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("font/woff2", response.Content.Headers.ContentType!.MediaType);
            Assert.Equal("*", response.Headers.GetValues("Access-Control-Allow-Origin").Single());
        }
        using var missing = await _client.GetAsync("/signin/assets/nope.css");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }
}
