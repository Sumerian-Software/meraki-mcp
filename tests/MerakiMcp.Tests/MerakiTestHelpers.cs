using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MerakiMcp.Modules.Authentication.Services;
using MerakiMcp.Modules.Common.Models;
using MerakiMcp.Modules.Meraki.Caching;
using MerakiMcp.Modules.Meraki.Catalog;
using MerakiMcp.Modules.Meraki.RawApi;
using MerakiMcp.Modules.Meraki.Services;
using MerakiMcp.Modules.Meraki.SignIn;
using MerakiMcp.Tests.TestDoubles;

namespace MerakiMcp.Tests;

internal static class MerakiTestHelpers {
    internal const string DashboardUrl = "https://dashboard.example.com";
    internal const string ShardUrl = "https://n1.example.com";

    internal static MerakiSession Session(string cookie = "one", string origin = ShardUrl) =>
        new(origin, [new MerakiCookie("dash_auth", cookie, new Uri(origin).Host, HostOnly: true, "/")]);

    private static readonly Lazy<ApiCatalogService> LoadedCatalog = new(() => LoadCatalog(new ApiCatalogOptions()));

    internal static ApiCatalogService Catalog => LoadedCatalog.Value;

    internal static ApiCatalogService LoadCatalog(ApiCatalogOptions options) {
        var service = new ApiCatalogService();
        new ApiCatalogLoader(service, ApiCatalogOverlay.LoadEmbedded(), DashboardUrl, options, NullLogger<ApiCatalogLoader>.Instance).Load();
        return service;
    }

    internal static ApiConfirmationTokens ConfirmationTokens(TimeProvider? time = null) =>
        new(DataProtectionProvider.Create("MerakiMcp.Tests"), new MemoryApiConfirmationReplayStore(time ?? TimeProvider.System), time ?? TimeProvider.System);

    internal static ApiRawAccess RawApi(ApiPolicyOptions? options = null) =>
        new(Catalog, ApiCatalogOverlay.LoadEmbedded(), new ApiPolicy(options ?? new ApiPolicyOptions()),
            new TokenApiWriteConfirmer(ConfirmationTokens()), NullLogger<ApiRawAccess>.Instance);

    internal static async Task<(Fixture Fixture, MerakiClient Client)> SignedInAsync(FakeDashboard meraki, MerakiReadCache? readCache = null) {
        var fixture = await Fixture.CreateAsync(meraki, readCache: readCache);
        var client = await fixture.Factory.CreateClientAsync(await fixture.SignInAsync());
        return (fixture, client!);
    }

    internal static AppConfig Config(string tokenPath = "./data/tokens.json") => new() {
        AuthBaseUrl = "http://localhost:3000",
        PublicBaseUrl = "http://localhost:3000",
        HttpPort = 3000,
        Meraki = new MerakiSettings {
            Url = DashboardUrl,
            TokenStorePath = tokenPath
        }
    };

    // HttpContextAccessor is async-local: a context set inside an awaited helper would be gone when it returns.
    private sealed class FixedContextAccessor : IHttpContextAccessor {
        public HttpContext? HttpContext { get; set; }
    }

    internal sealed class Fixture : IAsyncDisposable {
        private readonly string _tempDir;
        private readonly HttpClient _httpClient;
        private readonly ILoggerFactory _loggerFactory;

        public MerakiClientFactory Factory { get; }
        public IHttpContextAccessor ContextAccessor { get; } = new FixedContextAccessor();
        public ITokenStore TokenStore { get; }
        public AppConfig Config { get; }
        public MerakiOrganizations Organizations { get; }

        private Fixture(
            string tempDir, AppConfig config, ITokenStore tokenStorage, HttpClient httpClient,
            ILoggerFactory loggerFactory, MerakiReadCache? readCache, TimeProvider? time) {
            _tempDir = tempDir;
            Config = config;
            TokenStore = tokenStorage;
            _httpClient = httpClient;
            _loggerFactory = loggerFactory;
            Organizations = new MerakiOrganizations(Login);
            Factory = CreateFactory(readCache, time);
        }

        public static async Task<Fixture> CreateAsync(
            HttpMessageHandler handler, ILoggerFactory? loggerFactory = null, MerakiReadCache? readCache = null,
            TimeProvider? time = null) {
            var tempDir = Path.Combine(Path.GetTempPath(), "meraki-mcp-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            var config = MerakiTestHelpers.Config(Path.Combine(tempDir, "tokens.json"));

            var dp = DataProtectionProvider.Create("MerakiMcp.Tests");
            var tokenStorage = new FileTokenStore(config, dp, NullLogger<FileTokenStore>.Instance);

            var httpClient = new HttpClient(handler);
            await Task.CompletedTask;
            return new Fixture(tempDir, config, tokenStorage, httpClient,
                loggerFactory ?? NullLoggerFactory.Instance, readCache, time);
        }

        public MerakiLogin Login => new(Config.Meraki, new SingleHttpClientFactory(_httpClient), NullLogger<MerakiLogin>.Instance);

        public MerakiClientFactory CreateFactory(MerakiReadCache? readCache, TimeProvider? time = null) =>
            new(Config.Meraki, TokenStore, new SingleHttpClientFactory(_httpClient), _loggerFactory, Organizations, readCache, time);

        public async Task<HttpContext> SignInAsync(string cookie = "one", string principal = "tester", string? clientId = null) {
            var issued = await TokenStore.CreateSessionAsync(Session(cookie).Serialize(), principal, desktop: true, clientId: clientId);
            var context = new DefaultHttpContext();
            context.Items[McpAuthenticationService.McpSessionIdContextKey] = issued.SessionId;
            ContextAccessor.HttpContext = context;
            return context;
        }

        public async ValueTask DisposeAsync() {
            TokenStore.Dispose();
            Organizations.Dispose();
            _httpClient.Dispose();
            await Task.Run(() => {
                try {
                    Directory.Delete(_tempDir, recursive: true);
                } catch (IOException) {
                } catch (UnauthorizedAccessException) {
                }
            }).ConfigureAwait(false);
        }
    }
}
