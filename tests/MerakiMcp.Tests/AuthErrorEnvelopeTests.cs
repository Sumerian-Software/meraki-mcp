using System.Text.Json;
using MerakiMcp.Modules.Authentication.Endpoints;
using MerakiMcp.Modules.Common.Models;
using MerakiMcp.Modules.Mcp;
using Xunit;

namespace MerakiMcp.Tests;

public class AuthErrorEnvelopeTests {
    private static AppConfig MakeConfig() => new() {
        AuthBaseUrl = "https://mcp.example.com",
        PublicBaseUrl = "https://mcp.example.com",
        HttpPort = 3000,
        Meraki = new MerakiSettings {
            Url = "https://dashboard.example.com",
            TokenStorePath = "./data/tokens.json"
        }
    };

    [Fact]
    public void AuthErrorMessage_returns_json_with_login_url_for_localhost() {
        var config = new AppConfig {
            AuthBaseUrl = "http://localhost:3000",
            PublicBaseUrl = "http://localhost:3000",
            HttpPort = 3000,
            Meraki = MakeConfig().Meraki
        };
        var doc = JsonDocument.Parse(MerakiMcpConstants.AuthErrorMessage(config));
        Assert.False(doc.RootElement.GetProperty("authenticated").GetBoolean());
        Assert.Equal("http://localhost:3000/login", doc.RootElement.GetProperty("login_url").GetString());
    }

    [Fact]
    public void AuthErrorMessage_uses_effective_public_base_url_when_port_fallback_active() {
        AppConfigRuntime.EffectivePublicBaseUrl = "http://localhost:45678";
        try {
            var config = MakeConfig();
            var doc = JsonDocument.Parse(MerakiMcpConstants.AuthErrorMessage(config));
            Assert.Equal("http://localhost:45678/login", doc.RootElement.GetProperty("login_url").GetString());
        } finally {
            AppConfigRuntime.EffectivePublicBaseUrl = null;
            AppConfigRuntime.PortFallbackActive = false;
        }
    }

    [Fact]
    public void AuthErrorMessage_contains_no_imperative_phrasing() {
        var message = MerakiMcpConstants.AuthErrorMessage(MakeConfig());
        Assert.DoesNotContain("MUST", message, StringComparison.Ordinal);
        Assert.DoesNotContain("verbatim", message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("EXACTLY", message, StringComparison.Ordinal);
    }

    [Fact]
    public void Sign_in_page_matches_login_base_when_port_fallback_active() {
        AppConfigRuntime.EffectivePublicBaseUrl = "http://localhost:61596";
        AppConfigRuntime.PortFallbackActive = true;
        try {
            var config = MakeConfig();
            Assert.Equal("http://localhost:61596/login", MerakiMcpConstants.GetLoginUrl(config));
            Assert.Equal("http://localhost:61596/signin/password", SignInEndpoints.PasswordUrl(config));
        } finally {
            AppConfigRuntime.EffectivePublicBaseUrl = null;
            AppConfigRuntime.PortFallbackActive = false;
        }
    }
}
