using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using MerakiMcp.Modules.Authentication.Services;
using MerakiMcp.Modules.Common.Models;
using MerakiMcp.Modules.Hosting;
using MerakiMcp.Modules.Mcp;
using MerakiMcp.Modules.Meraki.Caching;
using MerakiMcp.Modules.Meraki.Endpoints;
using MerakiMcp.Tests.TestDoubles;
using Xunit;

namespace MerakiMcp.Tests;

[Collection("ProcessState")]
public sealed class WebhookTests : IAsyncLifetime {
    private const string WebhookSecret = "webhook-test-secret-0123456789abcdef";

    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "meraki-mcp-webhook-" + Guid.NewGuid().ToString("N"));
    private readonly Dictionary<string, string?> _priorEnv = [];
    private readonly bool _priorFallback = TokenStoreRuntime.DisableDefaultFallback;
    private readonly McpHostMode _priorMode = McpRuntime.HostMode;
    private readonly ManualTimeProvider _clock = new();
    private readonly RecordingNotifier _notifier = new();
    private WebApplication? _app;
    private HttpClient _client = null!;

    private static readonly string[] HttpRoutes = [
        "/.well-known/mcp/schema",
        "/.well-known/oauth-authorization-server",
        "/.well-known/oauth-authorization-server/{*resourcePath}",
        "/.well-known/oauth-protected-resource",
        "/.well-known/oauth-protected-resource/{*resourcePath}",
        "/authorize",
        "/health",
        "/login",
        "/mcp/",
        "/ready",
        "/register",
        "/signin",
        "/signin/assets/{file}",
        "/signin/code",
        "/signin/password",
        "/token",
        "/webhooks/meraki"
    ];

    private async Task StartAsync(params (string Name, string? Value)[] env) {
        Directory.CreateDirectory(_tempDir);
        SetEnv("MERAKI_API_CATALOG", "off");
        SetEnv("MERAKI_TOKEN_STORE_BACKEND", null);
        SetEnv("MERAKI_CACHE", null);
        SetEnv("MERAKI_CACHE_TIERS", null);
        SetEnv("MERAKI_DPKEY_DIR", Path.Combine(_tempDir, "dp-keys"));
        SetEnv("MCP_HTTP_STATELESS", null);
        SetEnv("MCP_ALLOW_OPEN_DCR", "1");
        SetEnv("MCP_DCR_INITIAL_ACCESS_TOKEN", null);
        SetEnv("MCP_DCR_ALLOWED_REDIRECT_URIS", "https://client.example/callback");
        SetEnv("MERAKI_WEBHOOK_SECRET", WebhookSecret);
        foreach (var name in new[] { "MCP_TOOLSETS", "MCP_ENABLED_TOOLS", "MERAKI_READ_ONLY" }) {
            SetEnv(name, null);
        }
        foreach (var (name, value) in env) {
            SetEnv(name, value);
        }

        _app = HttpHost.Build([], new AppConfig {
            AuthBaseUrl = "http://localhost",
            PublicBaseUrl = "http://localhost",
            HttpPort = 3000,
            Meraki = new MerakiSettings { Url = MerakiTestHelpers.DashboardUrl, TokenStorePath = Path.Combine(_tempDir, "tokens.json") }
        }, DateTime.UtcNow, "text", builder => {
            builder.WebHost.UseTestServer();
            builder.Services.AddSingleton<IHttpClientFactory>(new SingleHttpClientFactory(new HttpClient(new FakeDashboard())));
            builder.Services.AddSingleton<TimeProvider>(_clock);
            builder.Services.AddSingleton<IMcpResourceNotifier>(_notifier);
        });
        await _app.StartAsync();
        _client = _app.GetTestClient();
    }

    private void SetEnv(string name, string? value) {
        _priorEnv.TryAdd(name, Environment.GetEnvironmentVariable(name));
        Environment.SetEnvironmentVariable(name, value);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() {
        _client?.Dispose();
        if (_app is not null) {
            await _app.DisposeAsync();
        }
        foreach (var (name, value) in _priorEnv) {
            Environment.SetEnvironmentVariable(name, value);
        }
        TokenStoreRuntime.DisableDefaultFallback = _priorFallback;
        McpRuntime.HostMode = _priorMode;
        if (Directory.Exists(_tempDir)) {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private Task<HttpResponseMessage> PostWebhookAsync(string json) =>
        _client.PostAsync("/webhooks/meraki", new StringContent(json, Encoding.UTF8, "application/json"));

    private static string Delivery(string? secret = WebhookSecret) => JsonSerializer.Serialize(new {
        sharedSecret = secret, organizationId = "1", networkId = "N_1", deviceSerial = FakeDashboard.Serial, alertTypeId = "stopped_reporting"
    });

    [Fact]
    public async Task Only_deliveries_with_the_shared_secret_are_accepted() {
        await StartAsync();

        using var right = await PostWebhookAsync(Delivery());
        using var wrong = await PostWebhookAsync(Delivery("nope"));
        using var missing = await PostWebhookAsync(Delivery(null));
        using var broken = await PostWebhookAsync("not json");

        Assert.Equal(HttpStatusCode.NoContent, right.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, missing.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, broken.StatusCode);
        Assert.Equal(2, _notifier.Uris.Count);
    }

    [Fact]
    public async Task A_delivery_evicts_cached_reads_of_what_it_names_and_nothing_else() {
        await StartAsync(("MERAKI_CACHE_TIERS", "reference,entity,list"));
        var cache = _app!.Services.GetRequiredService<MerakiReadCache>();
        var tenant = MerakiReadCache.TenantKey(_app.Services.GetRequiredService<MerakiSettings>());
        string[] tags = [MerakiCacheTags.Organization("1"), MerakiCacheTags.Network("N_1"), MerakiCacheTags.Device(FakeDashboard.Serial), MerakiCacheTags.Organization("2")];
        var fetches = new int[tags.Length];
        async Task ReadAll() {
            for (var i = 0; i < tags.Length; i++) {
                var n = i;
                await cache.GetOrFetchAsync(tenant, "s", MerakiCacheTier.Entity, "GET /" + n, "", [tags[n]],
                    _ => Task.FromResult(++fetches[n]), CancellationToken.None);
            }
        }
        await ReadAll();

        using var refused = await PostWebhookAsync(Delivery("nope"));
        await ReadAll();
        Assert.Equal([1, 1, 1, 1], fetches);
        using var accepted = await PostWebhookAsync(Delivery());
        await ReadAll();

        Assert.Equal([2, 2, 2, 1], fetches);
    }

    [Fact]
    public async Task A_delivery_notifies_subscribers_of_the_network_and_device_it_names() {
        await StartAsync();

        using var response = await PostWebhookAsync(Delivery());

        Assert.Equal(["meraki://networks/N_1", "meraki://devices/" + FakeDashboard.Serial], _notifier.Uris);
    }

    [Fact]
    public async Task An_oversized_delivery_is_refused() {
        await StartAsync();

        using var response = await PostWebhookAsync(Delivery() + new string(' ', 256 * 1024));

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Empty(_notifier.Uris);
    }

    [Fact]
    public async Task A_short_secret_stops_startup() {
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => StartAsync((MerakiWebhookEndpoint.WebhookSecretEnv, "short")));

        Assert.Contains(MerakiWebhookEndpoint.WebhookSecretEnv, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_server_exposes_only_the_expected_routes() {
        await StartAsync();

        var routes = _app!.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Select(e => "/" + (e.RoutePattern.RawText ?? "").TrimStart('/'))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal);

        Assert.Equal(HttpRoutes, routes);
    }

    [Fact]
    public void Ids_that_could_change_a_uri_or_log_line_are_dropped() {
        var received = MerakiWebhookEvent.Parse("""{"organizationId":"1/2","networkId":"N 1","deviceSerial":12,"alertTypeId":"a\nb"}"""u8.ToArray());

        Assert.Equal(new MerakiWebhookEvent(null, null, null, null, null), received);
    }

    private sealed class RecordingNotifier : IMcpResourceNotifier {
        public List<string> Uris { get; } = [];

        public Task NotifyUpdatedAsync(IEnumerable<string> uris, CancellationToken cancellationToken) {
            Uris.AddRange(uris);
            return Task.CompletedTask;
        }
    }
}
