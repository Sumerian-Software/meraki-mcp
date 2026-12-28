using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;
using MerakiMcp.Modules.Authentication.Services;
using MerakiMcp.Modules.Common.Models;
using MerakiMcp.Modules.Meraki;
using Xunit;

namespace MerakiMcp.Tests;

public class RedisConnectionRegistrationTests {
    private static IConfiguration Config(string? backend) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(backend is null
                ? []
                : new Dictionary<string, string?> { ["MERAKI_TOKEN_STORE_BACKEND"] = backend })
            .Build();

    [Theory]
    [InlineData(null)]
    [InlineData("file")]
    public void Non_redis_backend_does_not_register_multiplexer(string? backend) {
        var services = new ServiceCollection();
        services.AddRedisConnectionIfNeeded(Config(backend));

        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IConnectionMultiplexer));
        Assert.Null(services.BuildServiceProvider().GetService<IConnectionMultiplexer>());
    }

    [Theory]
    [InlineData("redis")]
    [InlineData("Redis")]
    public void Redis_backend_registers_multiplexer(string backend) {
        var services = new ServiceCollection();
        services.AddRedisConnectionIfNeeded(Config(backend));

        Assert.Contains(services, d => d.ServiceType == typeof(IConnectionMultiplexer));
    }

    [Fact]
    public void File_backend_resolves_the_sign_in_without_redis() {
        var configuration = Config("file");
        var services = new ServiceCollection();
        services.AddSingleton(new AppConfig {
            AuthBaseUrl = "http://localhost:3000",
            PublicBaseUrl = "http://localhost:3000",
            HttpPort = 3000,
            Meraki = new MerakiSettings {
                Url = "https://dashboard.example.com",
                TokenStoreBackend = "file",
                TokenStorePath = Path.Combine(Path.GetTempPath(), "meraki-redis-reg-test-" + Guid.NewGuid().ToString("N"), "tokens.json")
            }
        });
        services.AddDataProtection().SetApplicationName("MerakiMcp.Tests");
        services.AddLogging();
        services.AddRedisConnectionIfNeeded(configuration);
        services.AddTokenStore();
        new MerakiModuleRegistrar().Register(services, configuration);

        using var sp = services.BuildServiceProvider();
        Assert.NotNull(sp.GetRequiredService<MerakiMcp.Modules.Meraki.SignIn.MerakiLogin>());
    }
}
