using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using MerakiMcp.Modules.Mcp;
using MerakiMcp.Modules.Meraki.Caching;
using MerakiMcp.Modules.Meraki.Services;
using MerakiMcp.Modules.Meraki.SignIn;
using MerakiMcp.Tests.TestDoubles;
using Xunit;

namespace MerakiMcp.Tests;

public sealed class MerakiClientTests {
    private const string Device = "/devices/" + FakeDashboard.Serial;

    private readonly FakeDashboard _meraki = new();

    private static string SessionId(MerakiTestHelpers.Fixture fixture) =>
        (string)fixture.ContextAccessor.HttpContext!.Items[Modules.Authentication.Services.McpAuthenticationService.McpSessionIdContextKey]!;

    [Fact]
    public async Task Calls_go_to_the_organization_with_its_own_cookies_and_the_login_keeps_its_own() {
        _meraki.Organizations["2"] = "Globex";
        var (fixture, client) = await MerakiTestHelpers.SignedInAsync(_meraki);
        await using var _ = fixture;

        await client.GetAsync("/organizations/1/devices");
        await client.GetAsync("/organizations/2/devices");
        await client.GetAsync("/organizations/1/devices");

        Assert.Equal(["org-1", "org-2", "org-1"], _meraki.ApiCalls.Select(r => r.Session![..5]));
        Assert.Equal(2, _meraki.Requests.Count(r => r.Path.StartsWith("/o/", StringComparison.Ordinal)));
        Assert.Equal(MerakiTestHelpers.Session().Serialize(), (await fixture.TokenStore.GetSessionAsync(SessionId(fixture)))!.Credential);
    }

    [Fact]
    public async Task A_device_nothing_has_listed_is_looked_up_in_every_organization_once() {
        _meraki.Organizations["2"] = "Globex";
        _meraki.Places[$"devices/{FakeDashboard.Serial}"] = "2";
        var (fixture, client) = await MerakiTestHelpers.SignedInAsync(_meraki);
        await using var _ = fixture;

        await client.GetAsync(Device);
        var lookups = _meraki.ApiCalls.Count;
        await client.GetAsync(Device + "/clients");

        Assert.Equal(lookups + 1, _meraki.ApiCalls.Count);
        Assert.StartsWith("org-2-", _meraki.ApiCalls[^1].Session, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Listed_devices_are_not_looked_up_again() {
        _meraki.Organizations["2"] = "Globex";
        _meraki.Api = r => r.ApiPath == "/organizations/1/devices" ? FakeDashboard.Json($$"""[{"serial":"{{FakeDashboard.Serial}}","networkId":"N_1"}]""") : null;
        var (fixture, client) = await MerakiTestHelpers.SignedInAsync(_meraki);
        await using var _ = fixture;

        await client.GetAsync("/organizations/1/devices");
        await client.GetAsync(Device);
        await client.GetAsync("/networks/N_1");

        Assert.Equal(["GET /organizations/1/devices", "GET " + Device, "GET /networks/N_1"], _meraki.ApiCalls.Select(r => r.Call));
    }

    [Fact]
    public async Task An_unknown_device_or_organization_is_not_found_and_keeps_the_session() {
        var (fixture, client) = await MerakiTestHelpers.SignedInAsync(_meraki);
        await using var _ = fixture;

        var device = await Assert.ThrowsAsync<MerakiApiException>(() => client.GetAsync("/devices/Q2ZZ-ZZZZ-ZZZZ"));
        var organization = await Assert.ThrowsAsync<MerakiApiException>(() => client.GetAsync("/organizations/9/devices"));

        Assert.Equal(HttpStatusCode.NotFound, device.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, organization.StatusCode);
        Assert.NotNull(await fixture.TokenStore.GetSessionAsync(SessionId(fixture)));
    }

    [Fact]
    public async Task An_organization_that_wants_its_own_sign_in_is_explained_and_the_others_keep_working() {
        _meraki.Organizations["2"] = "Globex";
        _meraki.Closed.Add("2");
        var (fixture, client) = await MerakiTestHelpers.SignedInAsync(_meraki);
        await using var _ = fixture;

        var ex = await Assert.ThrowsAsync<MerakiApiException>(() => client.GetAsync("/organizations/2/devices"));
        await client.GetAsync("/organizations/1/devices");

        Assert.Contains("didn't open this organization", ex.Message, StringComparison.Ordinal);
        _meraki.Closed.Clear();
        await client.GetAsync("/organizations/2/devices");
    }

    [Fact]
    public async Task An_organization_session_that_lapsed_is_opened_again() {
        var (fixture, client) = await MerakiTestHelpers.SignedInAsync(_meraki);
        await using var _ = fixture;
        await client.GetAsync("/organizations/1/devices");
        _meraki.End(_meraki.ApiCalls[^1].Session!);

        await client.GetAsync("/organizations/1/devices");

        Assert.Equal(2, _meraki.Requests.Count(r => r.Path.StartsWith("/o/", StringComparison.Ordinal)));
        Assert.NotNull(await fixture.TokenStore.GetSessionAsync(SessionId(fixture)));
    }

    [Fact]
    public async Task A_login_Meraki_ended_removes_the_session_and_the_tools_ask_to_sign_in() {
        var (fixture, client) = await MerakiTestHelpers.SignedInAsync(_meraki);
        await using var _ = fixture;
        await client.GetAsync("/organizations/1/devices");
        _meraki.EndAll();

        var text = await MerakiMcpTools.MerakiListDevices(fixture.Factory, fixture.ContextAccessor, fixture.Config);

        Assert.Contains("\"authenticated\":false", text.Replace(" ", "", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Null(await fixture.TokenStore.GetSessionAsync(SessionId(fixture)));
    }

    [Fact]
    public async Task A_redirect_to_the_login_page_ends_the_session_only_when_Meraki_confirms_it() {
        _meraki.Api = _ => FakeDashboard.Redirect("/login/dashboard_login");
        var (fixture, client) = await MerakiTestHelpers.SignedInAsync(_meraki);
        await using var _ = fixture;

        var ex = await Assert.ThrowsAsync<MerakiApiException>(() => client.GetAsync("/organizations/1/devices"));

        Assert.Contains("the sign-in is still valid", ex.Message, StringComparison.Ordinal);
        Assert.NotNull(await fixture.TokenStore.GetSessionAsync(SessionId(fixture)));
    }

    [Theory]
    [InlineData("/organizations", "/organizations", false)]
    [InlineData("/organizations", "/organizations/1/devices", false)]
    [InlineData("/organizations", "/organizations/1/devices", true)]
    [InlineData("/organizations", Device, false)]
    [InlineData("/organizations/1/devices", "/organizations/1/devices", false)]
    public async Task A_refused_call_ends_the_session_only_when_the_sign_in_is_over(string refused, string endpoint, bool redirected) {
        _meraki.Front = r => r.ApiPath != refused ? null
            : redirected ? FakeDashboard.Redirect("/login/dashboard_login")
            : new HttpResponseMessage(HttpStatusCode.Forbidden);
        var (fixture, client) = await MerakiTestHelpers.SignedInAsync(_meraki);
        await using var _ = fixture;

        var valid = await Assert.ThrowsAsync<MerakiApiException>(() => client.GetAsync(endpoint));
        Assert.Equal(redirected ? HttpStatusCode.Found : HttpStatusCode.Forbidden, valid.StatusCode);
        Assert.Equal(!redirected, valid.Message.Contains(MerakiResponseSanitizer.ForbiddenReason, StringComparison.Ordinal));
        Assert.NotNull(await fixture.TokenStore.GetSessionAsync(SessionId(fixture)));

        _meraki.EndAll();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => client.GetAsync(endpoint));
        Assert.Null(await fixture.TokenStore.GetSessionAsync(SessionId(fixture)));
    }

    [Fact]
    public async Task A_refused_write_is_not_repeated() {
        _meraki.Api = r => r.Method == "POST" ? new HttpResponseMessage(HttpStatusCode.Forbidden) : null;
        var (fixture, client) = await MerakiTestHelpers.SignedInAsync(_meraki);
        await using var _ = fixture;

        await Assert.ThrowsAsync<MerakiApiException>(() => client.WriteAsync(HttpMethod.Post, Device + "/reboot", null));

        Assert.Single(_meraki.Writes);
    }

    [Theory]
    [InlineData("https://n2.example.com/api/v1/organizations/1/devices", true)]
    [InlineData("https://attacker.example/collect", false)]
    [InlineData("http://n2.example.com/api/v1/organizations/1/devices", false)]
    public async Task Redirects_are_followed_only_to_Merakis_own_hosts(string location, bool followed) {
        _meraki.Api = r => r.Url.Host == "n1.example.com" ? FakeDashboard.Redirect(location, HttpStatusCode.PermanentRedirect) : null;
        var (fixture, client) = await MerakiTestHelpers.SignedInAsync(_meraki);
        await using var _ = fixture;

        await Assert.ThrowsAnyAsync<Exception>(() => client.GetAsync("/organizations/1/devices"));

        Assert.Equal(followed, _meraki.Requests.Any(r => r.Url.ToString() == location));
        Assert.All(_meraki.Requests.Where(r => r.Url.Host != "n1.example.com"), r => Assert.Null(r.Session));
    }

    [Fact]
    public async Task A_write_is_not_repeated_when_a_redirect_would_change_its_method() {
        _meraki.Api = r => r.Method == "POST" ? FakeDashboard.Redirect("https://n2.example.com/api/v1" + r.ApiPath) : null;
        var (fixture, client) = await MerakiTestHelpers.SignedInAsync(_meraki);
        await using var _ = fixture;

        await Assert.ThrowsAsync<MerakiApiException>(() => client.WriteAsync(HttpMethod.Post, Device + "/reboot", null));

        Assert.Single(_meraki.Writes);
    }

    [Fact]
    public async Task Every_write_carries_a_fresh_csrf_token() {
        var (fixture, client) = await MerakiTestHelpers.SignedInAsync(_meraki);
        await using var _ = fixture;

        await client.WriteAsync(HttpMethod.Post, Device + "/reboot", null);
        await client.WriteAsync(HttpMethod.Put, Device, new { name = "Lobby" });

        Assert.Equal(2, _meraki.Writes.Select(w => w.Csrf).Distinct().Count());
        Assert.Equal("""{"name":"Lobby"}""", _meraki.Writes[1].Body);
        Assert.All(_meraki.ApiCalls.Where(r => r.Method == "GET"), r => Assert.Null(r.Csrf));
    }

    [Fact]
    public async Task A_rate_limited_call_waits_and_is_repeated() {
        var limited = 1;
        _meraki.Api = _ => {
            if (limited-- <= 0) {
                return null;
            }
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(1));
            return response;
        };
        var (fixture, client) = await MerakiTestHelpers.SignedInAsync(_meraki);
        await using var _ = fixture;

        await client.GetAsync("/organizations/1/devices");

        Assert.Equal(2, _meraki.ApiCalls.Count);
    }

    [Fact]
    public async Task A_long_rate_limit_is_reported_instead_of_waited_out() {
        _meraki.Api = _ => {
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(MerakiClient.MaxRetryAfter + TimeSpan.FromSeconds(1));
            return response;
        };
        var (fixture, client) = await MerakiTestHelpers.SignedInAsync(_meraki);
        await using var _ = fixture;

        var ex = await Assert.ThrowsAsync<MerakiApiException>(() => client.GetAsync("/organizations/1/devices"));

        Assert.Contains("Try again in 31 s", ex.Message, StringComparison.Ordinal);
        Assert.Single(_meraki.ApiCalls);
    }

    [Fact]
    public async Task Changed_cookies_are_kept_for_the_next_call_but_not_from_a_failed_one() {
        var calls = 0;
        _meraki.Api = _ => {
            var response = ++calls == 1 ? new HttpResponseMessage(HttpStatusCode.BadRequest) : FakeDashboard.Json("[]");
            response.Headers.Add("Set-Cookie", $"{FakeDashboard.SessionCookie}=org-1-changed-{calls}; Path=/");
            return response;
        };
        var (fixture, client) = await MerakiTestHelpers.SignedInAsync(_meraki);
        await using var _ = fixture;

        await Assert.ThrowsAsync<MerakiApiException>(() => client.GetAsync("/organizations/1/devices"));
        await client.GetAsync("/organizations/1/devices");
        await client.GetAsync("/organizations/1/devices");

        Assert.Equal([false, false, true], _meraki.ApiCalls.Select(r => r.Session == "org-1-changed-2"));
        Assert.DoesNotContain(_meraki.ApiCalls, r => r.Session == "org-1-changed-1");
    }

    [Fact]
    public async Task Rows_are_gathered_over_pages_up_to_the_limit() {
        _meraki.Api = r => {
            var start = r.Url.Query.Contains("startingAfter=2", StringComparison.Ordinal) ? 3 : 1;
            var response = FakeDashboard.Json($$"""[{"id":"{{start}}"},{"id":"{{start + 1}}"}]""");
            if (start == 1) {
                response.Headers.Add("Link", "<https://n1.example.com/x?startingAfter=0>; rel=first, <https://n1.example.com/x?perPage=10&startingAfter=2>; rel=next");
            }
            return response;
        };
        var (fixture, client) = await MerakiTestHelpers.SignedInAsync(_meraki);
        await using var _ = fixture;
        Task<MerakiRows> Rows(int limit) => client.GetRowsAsync(
            MerakiCacheTier.List, "/organizations/1/devices", null, [MerakiCacheTags.Organization("1")], limit, 1000, CancellationToken.None);

        var all = await Rows(100);
        var three = await Rows(3);

        Assert.Equal(["1", "2", "3", "4"], all.Rows.Select(r => r.GetProperty("id").GetString()));
        Assert.False(all.More);
        Assert.Equal(3, three.Rows.Count);
        Assert.True(three.More);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("<https://n1.example.com/x?startingAfter=a>; rel=prev", null)]
    [InlineData("<https://n1.example.com/x?other=a>; rel=next", null)]
    [InlineData("<https://n1.example.com/x?startingAfter=a%2Fb&token=t>; rel=\"next\"", "a/b")]
    public void Only_cursor_parameters_of_the_next_link_are_used(string? link, string? startingAfter) {
        var cursor = MerakiClient.NextCursor(link);

        Assert.Equal(startingAfter, cursor?["startingAfter"]);
        Assert.Equal(startingAfter is null ? 0 : 1, cursor?.Count ?? 0);
    }

    [Fact]
    public async Task Merakis_reason_reaches_the_user_without_the_response_body() {
        _meraki.Api = _ => FakeDashboard.Json("""{"errors":["'perPage' must be at most 1000"],"trace":"internal"}""", HttpStatusCode.BadRequest);
        var (fixture, client) = await MerakiTestHelpers.SignedInAsync(_meraki);
        await using var _ = fixture;

        var ex = await Assert.ThrowsAsync<MerakiApiException>(() => client.GetAsync("/organizations/1/devices"));

        Assert.Equal("GET /organizations/1/devices failed (400): 'perPage' must be at most 1000", ex.Message);
    }

    [Fact]
    public void Cookies_go_only_to_the_host_domain_and_path_they_were_set_for() {
        var jar = new MerakiCookieJar();
        using var response = new HttpResponseMessage();
        response.Headers.Add("Set-Cookie", [
            "host=a; Path=/", "wide=b; Domain=example.com; Path=/", "path=c; Path=/manage", "foreign=d; Domain=attacker.example", "__cf_bm=e; Path=/"
        ]);

        jar.Absorb(new Uri("https://n1.example.com/"), response.Headers);

        Assert.Equal("host=a; wide=b; __cf_bm=e", jar.HeaderFor(new Uri("https://n1.example.com/x")));
        Assert.Equal("host=a; wide=b; path=c; __cf_bm=e", jar.HeaderFor(new Uri("https://n1.example.com/manage/x")));
        Assert.Equal("wide=b", jar.HeaderFor(new Uri("https://n2.example.com/")));
        Assert.Equal("", jar.HeaderFor(new Uri("https://attacker.example/")));
        Assert.DoesNotContain(jar.Lasting, c => c.Name == "__cf_bm");
    }

    [Theory]
    [InlineData("https://dashboard.example.com/x", true)]
    [InlineData("https://n142.example.com/x", true)]
    [InlineData("http://n142.example.com/x", false)]
    [InlineData("https://n142.example.com:8443/x", false)]
    [InlineData("https://example.com.attacker.example/", false)]
    [InlineData("https://notexample.com/", false)]
    public void Only_hosts_beside_the_dashboard_are_Merakis(string url, bool expected) =>
        Assert.Equal(expected, MerakiTestHelpers.Config().Meraki.IsMerakiHost(new Uri(url)));

    [Fact]
    public async Task Without_a_session_no_client_is_created_and_nothing_is_sent() {
        await using var fixture = await MerakiTestHelpers.Fixture.CreateAsync(_meraki);

        Assert.Null(await fixture.Factory.CreateClientAsync(new Microsoft.AspNetCore.Http.DefaultHttpContext()));
        var text = await MerakiMcpTools.MerakiListDevices(fixture.Factory, fixture.ContextAccessor, fixture.Config);

        Assert.False(JsonElement.Parse(text).GetProperty("authenticated").GetBoolean());
        Assert.Empty(_meraki.Requests);
    }
}
