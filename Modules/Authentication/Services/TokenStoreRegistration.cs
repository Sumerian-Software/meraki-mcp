using Microsoft.AspNetCore.DataProtection;
using StackExchange.Redis;
using MerakiMcp.Modules.Common.Models;

namespace MerakiMcp.Modules.Authentication.Services;

internal static class TokenStoreRegistration {
    public static IServiceCollection AddTokenStore(this IServiceCollection services) {
        services.AddSingleton<ITokenStore>(CreateStore);
        return services;
    }

    private static ITokenStore CreateStore(IServiceProvider sp) {
        var appConfig = sp.GetRequiredService<AppConfig>();
        var backend = appConfig.Meraki.TokenStoreBackend;

        if (string.Equals(backend, "redis", StringComparison.OrdinalIgnoreCase)) {
            if (string.IsNullOrWhiteSpace(appConfig.Meraki.RedisConnection)) {
                throw new InvalidOperationException(
                    "MERAKI_TOKEN_STORE_BACKEND=redis requires MERAKI_REDIS_CONNECTION.");
            }
            var redis = sp.GetRequiredService<IConnectionMultiplexer>();
            return new RedisTokenStore(
                redis,
                sp.GetRequiredService<IDataProtectionProvider>(),
                sp.GetRequiredService<ILogger<RedisTokenStore>>(),
                sp.GetService<TimeProvider>());
        }

        if (!string.Equals(backend, "file", StringComparison.OrdinalIgnoreCase)) {
            throw new InvalidOperationException(
                $"Unknown MERAKI_TOKEN_STORE_BACKEND '{backend}'. Supported values: file, redis.");
        }

        return new FileTokenStore(
            appConfig,
            sp.GetRequiredService<IDataProtectionProvider>(),
            sp.GetRequiredService<ILogger<FileTokenStore>>(),
            sp.GetService<TimeProvider>());
    }

    /// <summary>
    /// Registers <see cref="IConnectionMultiplexer"/> only for the redis backend.
    /// Optional consumers (e.g. the raw API confirmation store) resolve it with
    /// <c>GetService</c>, so on the file backend it must be absent rather than
    /// registered with a throwing factory — <c>GetService</c> still invokes the factory.
    /// </summary>
    internal static void AddRedisConnectionIfNeeded(this IServiceCollection services, IConfiguration configuration) {
        var backend = configuration["MERAKI_TOKEN_STORE_BACKEND"] ?? "file";
        var tokenStoreUsesRedis = string.Equals(backend, "redis", StringComparison.OrdinalIgnoreCase);
        var cacheUsesRedis = string.Equals(configuration["MERAKI_CACHE"]?.Trim(), "redis", StringComparison.OrdinalIgnoreCase);
        if (!tokenStoreUsesRedis && !cacheUsesRedis) {
            return;
        }

        services.AddSingleton<IConnectionMultiplexer>(sp => {
            var appConfig = sp.GetRequiredService<AppConfig>();
            if (string.IsNullOrWhiteSpace(appConfig.Meraki.RedisConnection)) {
                throw new InvalidOperationException(tokenStoreUsesRedis
                    ? "MERAKI_TOKEN_STORE_BACKEND=redis requires MERAKI_REDIS_CONNECTION."
                    : "MERAKI_CACHE=redis requires MERAKI_REDIS_CONNECTION.");
            }
            return ConnectionMultiplexer.Connect(appConfig.Meraki.RedisConnection);
        });
    }
}
