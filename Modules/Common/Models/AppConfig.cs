using System.Globalization;
using MerakiMcp.Modules.Common.Security;

namespace MerakiMcp.Modules.Common.Models;

/// <summary>
/// Application configuration loaded from environment variables and user secrets
/// </summary>
internal sealed class AppConfig {
    public MerakiSettings Meraki { get; set; } = new();
    public required string AuthBaseUrl { get; init; }
    /// <summary>
    /// Public base URL used for login links and other user-facing URLs.
    /// Defaults to AuthBaseUrl. Set MERAKI_PUBLIC_URL (or PUBLIC_BASE_URL) to
    /// override when the externally reachable URL differs from the OAuth redirect base.
    /// </summary>
    public string PublicBaseUrl { get; init; } = "";
    public int HttpPort { get; init; }

    public static AppConfig LoadFromEnvironment() {
        var config = new ConfigurationBuilder().AddUserSecretsAndEnvironment().Build();
        return LoadFromConfiguration(config);
    }

    public static AppConfig LoadFromConfiguration(IConfiguration config) {
        ArgumentNullException.ThrowIfNull(config);

        var merakiUrl = DashboardUrl(config["MERAKI_URL"]);
        var tokenStoreBackend = config["MERAKI_TOKEN_STORE_BACKEND"] ?? "file";
        var tokenStorePath = config["MERAKI_TOKEN_STORE"] ?? "./data/tokens.json";
        var redisConnection = SecretEnv.Get("MERAKI_REDIS_CONNECTION");
        var authBaseUrl = config["AUTH_BASE_URL"] ?? "";
        var publicBaseUrl = config["MERAKI_PUBLIC_URL"]
            ?? config["PUBLIC_BASE_URL"]
            ?? authBaseUrl;
        var httpPort = int.Parse(config["HTTP_PORT"] ?? "3000", CultureInfo.InvariantCulture);

        if (string.IsNullOrEmpty(authBaseUrl)) {
            authBaseUrl = $"http://localhost:{httpPort}";
        }
        if (string.IsNullOrEmpty(publicBaseUrl)) {
            publicBaseUrl = authBaseUrl;
        }

        return new AppConfig {
            Meraki = new MerakiSettings {
                Url = merakiUrl,
                TokenStoreBackend = tokenStoreBackend,
                TokenStorePath = tokenStorePath,
                RedisConnection = redisConnection
            },
            AuthBaseUrl = authBaseUrl,
            PublicBaseUrl = publicBaseUrl,
            HttpPort = httpPort
        };
    }

    private static string DashboardUrl(string? value) {
        var url = string.IsNullOrWhiteSpace(value) ? MerakiSettings.DefaultUrl : value.Trim();
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == "https" || uri.Scheme == "http")
            && uri.PathAndQuery == "/" && uri.UserInfo.Length == 0
                ? uri.GetLeftPart(UriPartial.Authority)
                : throw new InvalidOperationException(
                    $"MERAKI_URL must be the address of a Meraki dashboard without a path, such as {MerakiSettings.DefaultUrl}");
    }
}
