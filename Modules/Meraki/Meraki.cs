using MerakiMcp.Modules.Authentication.Services;
using MerakiMcp.Modules.Common.Models;
using MerakiMcp.Modules.Meraki.Caching;
using MerakiMcp.Modules.Meraki.Catalog;
using MerakiMcp.Modules.Meraki.RawApi;
using MerakiMcp.Modules.Meraki.Services;
using MerakiMcp.Modules.Meraki.SignIn;

namespace MerakiMcp.Modules.Meraki;

/// <summary>
/// Meraki module registration — sign-in, API client, read cache and API catalog.
/// </summary>
internal sealed class MerakiModuleRegistrar : IModuleRegistrar {
    public int Priority => 3;

    public void Register(IServiceCollection services, IConfiguration configuration) {
        services.AddSingleton(sp => sp.GetRequiredService<AppConfig>().Meraki);

        services.AddHttpClient(MerakiClientFactory.HttpClientName, c => {
            c.Timeout = Timeout.InfiniteTimeSpan;
            c.MaxResponseContentBufferSize = 32 * 1024 * 1024;
        }).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false });
        services.AddHttpClient(MerakiLogin.HttpClientName, c => c.Timeout = MerakiLogin.RequestTimeout)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
            .RemoveAllLoggers();
        services.AddSingleton<MerakiLogin>();
        services.AddSingleton<MerakiOrganizations>();

        var cacheOptions = MerakiCacheOptions.FromConfiguration(configuration);
        services.AddSingleton(cacheOptions);
        services.AddSingleton(sp => new MerakiReadCache(
            cacheOptions,
            sp.GetRequiredService<ILoggerFactory>(),
            cacheOptions.IsEnabled && cacheOptions.Mode == MerakiCacheMode.Redis
                ? sp.GetRequiredService<StackExchange.Redis.IConnectionMultiplexer>()
                : null,
            sp.GetRequiredService<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>(),
            sp.GetService<TimeProvider>()));
        services.AddScoped(sp => new MerakiClientFactory(
            sp.GetRequiredService<MerakiSettings>(),
            sp.GetRequiredService<ITokenStore>(),
            sp.GetRequiredService<IHttpClientFactory>(),
            sp.GetRequiredService<ILoggerFactory>(),
            sp.GetRequiredService<MerakiOrganizations>(),
            sp.GetRequiredService<MerakiReadCache>(),
            sp.GetService<TimeProvider>()));
        AddApiCatalog(services);
        AddRawApi(services, configuration);
    }

    private static void AddRawApi(IServiceCollection services, IConfiguration configuration) {
        var policyOptions = ApiPolicyOptions.FromConfiguration(configuration);
        services.AddSingleton(sp => new ApiPolicy(policyOptions, sp.GetRequiredService<ApiCatalogService>()));
        services.AddSingleton<IApiConfirmationReplayStore>(sp =>
            sp.GetService<StackExchange.Redis.IConnectionMultiplexer>() is { } redis
                ? new RedisApiConfirmationReplayStore(redis, sp.GetService<TimeProvider>() ?? TimeProvider.System)
                : new MemoryApiConfirmationReplayStore(sp.GetService<TimeProvider>() ?? TimeProvider.System));
        services.AddSingleton(sp => new ApiConfirmationTokens(
            sp.GetRequiredService<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>(),
            sp.GetRequiredService<IApiConfirmationReplayStore>(),
            sp.GetService<TimeProvider>() ?? TimeProvider.System));
        services.AddSingleton<IApiWriteConfirmer>(sp => new TokenApiWriteConfirmer(sp.GetRequiredService<ApiConfirmationTokens>()));
        services.AddSingleton(sp => new ApiRawAccess(
            sp.GetRequiredService<ApiCatalogService>(),
            sp.GetRequiredService<ApiCatalogOverlay>(),
            sp.GetRequiredService<ApiPolicy>(),
            sp.GetRequiredService<IApiWriteConfirmer>(),
            sp.GetRequiredService<ILogger<ApiRawAccess>>()));
    }

    private static void AddApiCatalog(IServiceCollection services) {
        services.AddSingleton(_ => ApiCatalogOptions.FromEnvironment());
        services.AddSingleton(_ => ApiCatalogOverlay.LoadEmbedded());
        services.AddSingleton<ApiCatalogService>();
        services.AddSingleton(sp => new ApiCatalogLoader(
            sp.GetRequiredService<ApiCatalogService>(),
            sp.GetRequiredService<ApiCatalogOverlay>(),
            sp.GetRequiredService<AppConfig>().Meraki.Url,
            sp.GetRequiredService<ApiCatalogOptions>(),
            sp.GetRequiredService<ILogger<ApiCatalogLoader>>(),
            sp.GetService<TimeProvider>()));
        services.AddHostedService(sp => new ApiCatalogHostedService(
            sp.GetRequiredService<ApiCatalogLoader>(),
            sp.GetRequiredService<ApiCatalogService>(),
            sp.GetRequiredService<ApiCatalogOptions>()));
    }
}
