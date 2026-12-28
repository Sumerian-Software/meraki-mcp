using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using MerakiMcp.Modules.Authentication.Services;
using MerakiMcp.Modules.Common.Models;
using MerakiMcp.Modules.Hosting;
using MerakiMcp.Modules.Mcp;
using MerakiMcp.Tests.TestDoubles;
using Xunit;

namespace MerakiMcp.Tests;

[Collection("ProcessState")]
public sealed class McpToolsetHostTests : IAsyncLifetime {
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "meraki-mcp-toolsets-" + Guid.NewGuid().ToString("N"));
    private readonly Dictionary<string, string?> _priorEnv = [];
    private readonly FakeDashboard _meraki = new();
    private readonly bool _priorFallback = TokenStoreRuntime.DisableDefaultFallback;
    private WebApplication? _app;
    private HttpClient _client = null!;
    private string _bearer = "";

    private async Task StartAsync(params (string Name, string? Value)[] env) {
        Directory.CreateDirectory(_tempDir);
        SetEnv("MERAKI_API_CATALOG", "off");
        SetEnv("MERAKI_TOKEN_STORE_BACKEND", null);
        SetEnv("MERAKI_DPKEY_DIR", Path.Combine(_tempDir, "dp-keys"));
        SetEnv("MCP_HTTP_STATELESS", null);
        SetEnv("MCP_ALLOW_OPEN_DCR", "1");
        SetEnv("MCP_DCR_INITIAL_ACCESS_TOKEN", null);
        SetEnv("MCP_DCR_ALLOWED_REDIRECT_URIS", "https://client.example/callback");
        foreach (var name in new[] { "MCP_TOOLSETS", "MCP_ENABLED_TOOLS", "MERAKI_READ_ONLY" }) {
            SetEnv(name, null);
        }
        foreach (var (name, value) in env) {
            SetEnv(name, value);
        }

        _app = HttpHost.Build([], Config(), DateTime.UtcNow, "text", builder => {
            builder.WebHost.UseTestServer();
            builder.Services.AddSingleton<IHttpClientFactory>(new SingleHttpClientFactory(new HttpClient(_meraki)));
        });
        await _app.StartAsync();
        _client = _app.GetTestClient();
        _bearer = (await _app.Services.GetRequiredService<ITokenStore>().CreateSessionAsync(
            MerakiTestHelpers.Session().Serialize())).AccessToken;
    }

    private AppConfig Config() => new() {
        AuthBaseUrl = "http://localhost",
        PublicBaseUrl = "http://localhost",
        HttpPort = 3000,
        Meraki = new MerakiSettings { Url = MerakiTestHelpers.DashboardUrl, TokenStorePath = Path.Combine(_tempDir, "tokens.json") }
    };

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
        if (Directory.Exists(_tempDir)) {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private async Task<JsonElement> McpAsync(string method, string? tool = null, object? arguments = null) {
        var parameters = new Dictionary<string, object> {
            ["_meta"] = new Dictionary<string, object> {
                ["io.modelcontextprotocol/protocolVersion"] = "2026-07-28",
                ["io.modelcontextprotocol/clientCapabilities"] = new { },
                ["io.modelcontextprotocol/clientInfo"] = new { name = "t", version = "0" }
            }
        };
        if (tool is not null) {
            parameters["name"] = tool;
            parameters["arguments"] = arguments ?? new { };
        }
        using var request = new HttpRequestMessage(HttpMethod.Post, "/mcp") {
            Content = new StringContent(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 1, method, @params = parameters }),
                Encoding.UTF8, "application/json")
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        request.Headers.Add("MCP-Protocol-Version", "2026-07-28");
        request.Headers.Add("Mcp-Method", method);
        if (tool is not null) {
            request.Headers.Add("Mcp-Name", tool);
        }
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _bearer);
        using var response = await _client.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        var data = body.Split('\n').Select(l => l.Trim())
            .LastOrDefault(l => l.StartsWith("data:", StringComparison.Ordinal))?["data:".Length..] ?? body;
        return JsonElement.Parse(data).GetProperty("result");
    }

    private static string Text(JsonElement result) => result.GetProperty("content")[0].GetProperty("text").GetString()!;

    private static bool IsError(JsonElement result) => result.TryGetProperty("isError", out var isError) && isError.GetBoolean();

    private static JsonElement Risk(JsonElement result) => result.GetProperty("_meta").GetProperty("meraki/risk");

    private async Task<Dictionary<string, JsonElement>> ToolsAsync() =>
        (await McpAsync("tools/list")).GetProperty("tools").EnumerateArray().ToDictionary(t => t.GetProperty("name").GetString()!);

    [Fact]
    public async Task Tool_schemas_expose_no_injected_services() {
        await StartAsync(("MCP_TOOLSETS", "all"));

        var tools = await ToolsAsync();

        Assert.Contains("meraki_reboot_device", tools.Keys);
        var leaked = tools
            .SelectMany(t => t.Value.GetProperty("inputSchema").TryGetProperty("properties", out var props)
                ? props.EnumerateObject().Select(p => (Tool: t.Key, Param: p.Name))
                : [])
            .Where(x => x.Param is "clock" or "server" or "progress" or "loggerFactory" or "httpContextAccessor" or "store" or "options"
                    or "policy" or "limits" or "tokens" or "confirmation" or "notifier" or "clientCredentials" or "appConfig" or "config"
                || x.Param.EndsWith("Factory", StringComparison.Ordinal) || x.Param.EndsWith("Store", StringComparison.Ordinal))
            .ToList();
        Assert.Empty(leaked);
    }

    [Fact]
    public async Task Default_toolsets_leave_out_the_action_tools() {
        await StartAsync();

        var tools = await ToolsAsync();

        Assert.Equal(McpToolsets.Tools.Where(t => t.Value.Toolset != McpToolsets.Actions).Select(t => t.Key).Order(StringComparer.Ordinal),
            tools.Keys.Order(StringComparer.Ordinal));
        Assert.All(tools.Values, t => Assert.Contains(
            t.GetProperty("annotations").GetProperty("readOnlyHint").ValueKind, new[] { JsonValueKind.True, JsonValueKind.False }));
        Assert.True(tools["meraki_list_devices"].GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean());
        Assert.False(tools["meraki_api_invoke"].GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean());
    }

    [Fact]
    public async Task Opt_in_toolsets_and_enabled_tools_shape_the_list() {
        await StartAsync(("MCP_TOOLSETS", "core,actions"), ("MCP_ENABLED_TOOLS", "meraki_auth_status,meraki_reboot_device"));

        var tools = await ToolsAsync();

        Assert.Equal(["meraki_auth_status", "meraki_reboot_device"], tools.Keys.Order(StringComparer.Ordinal));
        Assert.True(tools["meraki_reboot_device"].GetProperty("annotations").GetProperty("destructiveHint").GetBoolean());
        var refused = await McpAsync("tools/call", "meraki_list_devices");
        Assert.True(refused.GetProperty("isError").GetBoolean());
        Assert.Contains("not enabled", Text(refused), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Read_only_mode_refuses_typed_writes_without_calling_Meraki_and_still_reads() {
        await StartAsync(("MCP_TOOLSETS", "all"), ("MERAKI_READ_ONLY", "true"));

        var result = await McpAsync("tools/call", "meraki_reboot_device", new { serial = FakeDashboard.Serial, confirm = true });

        Assert.True(result.GetProperty("isError").GetBoolean());
        Assert.Contains("read-only", Text(result), StringComparison.Ordinal);
        Assert.Empty(_meraki.Requests);
        var read = await McpAsync("tools/call", "meraki_get_device", new { serial = FakeDashboard.Serial });
        Assert.False(IsError(read), Text(read));
    }

    [Fact]
    public async Task An_action_over_mcp_returns_a_preview_and_then_runs_with_its_token() {
        await StartAsync(("MCP_TOOLSETS", "all"));

        var preview = await McpAsync("tools/call", "meraki_reboot_device", new { serial = FakeDashboard.Serial });
        Assert.Empty(_meraki.Writes);
        var token = JsonElement.Parse(Text(preview)).GetProperty("confirmation_token").GetString();
        var done = await McpAsync("tools/call", "meraki_reboot_device", new { serial = FakeDashboard.Serial, confirm = true, confirmation_token = token });

        Assert.Contains("\"executed\":true", Text(done), StringComparison.Ordinal);
        Assert.Single(_meraki.Writes);
    }

    [Fact]
    public async Task Tool_results_and_refusals_carry_risk_metadata() {
        await StartAsync(("MCP_TOOLSETS", "all"), ("MERAKI_READ_ONLY", "true"));

        var read = Risk(await McpAsync("tools/call", "meraki_get_device", new { serial = FakeDashboard.Serial }));
        var refused = Risk(await McpAsync("tools/call", "meraki_reboot_device", new { serial = FakeDashboard.Serial }));
        var invalid = Risk(await McpAsync("tools/call", "meraki_get_device"));

        Assert.Equal("read", read.GetProperty("tier").GetString());
        Assert.True(read.GetProperty("read_only").GetBoolean());
        Assert.Equal("side-effect", refused.GetProperty("tier").GetString());
        Assert.Equal("meraki", refused.GetProperty("changes").GetString());
        Assert.False(refused.GetProperty("read_only").GetBoolean());
        Assert.True(refused.GetProperty("destructive").GetBoolean());
        Assert.Equal("read", invalid.GetProperty("tier").GetString());
    }

    [Theory]
    [InlineData("meraki_get_device", "{}", "Invalid request: serial is required.")]
    [InlineData("meraki_list_devices", """{"limit":"many"}""", "Invalid request: limit must be an integer.")]
    [InlineData("meraki_list_alerts", """{"resolved":"yes"}""", "Invalid request: resolved must be a boolean.")]
    [InlineData("meraki_list_alerts", """{"severity":"bad"}""", "Invalid request: severity must be critical, warning, informational")]
    [InlineData("meraki_get_device", """{"serial":"../networks"}""", "Invalid request: serial isn't a valid Meraki id")]
    public async Task Arguments_that_do_not_bind_are_refused_with_the_parameter_name(string tool, string arguments, string message) {
        await StartAsync();

        var result = await McpAsync("tools/call", tool, JsonElement.Parse(arguments));

        Assert.True(result.GetProperty("isError").GetBoolean());
        Assert.Equal(message, Text(result));
        Assert.Empty(_meraki.Requests);
    }

    [Theory]
    [InlineData("true")]
    [InlineData("TRUE")]
    public async Task Numbers_and_booleans_sent_as_strings_bind(string sent) {
        await StartAsync();

        var result = await McpAsync("tools/call", "meraki_list_alerts", new { resolved = sent, limit = "20" });

        Assert.False(IsError(result), Text(result));
        var query = Assert.Single(_meraki.ApiCalls).Url.Query;
        Assert.Contains("resolved=true", query, StringComparison.Ordinal);
        Assert.Contains("perPage=20", query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Read_only_mode_lists_no_typed_writes() {
        await StartAsync(("MCP_TOOLSETS", "all"), ("MERAKI_READ_ONLY", "true"));

        Assert.DoesNotContain((await ToolsAsync()).Keys, McpToolsets.IsWrite);
    }

    [Fact]
    public async Task An_invalid_toolset_stops_startup() {
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => StartAsync(("MCP_TOOLSETS", "core,nope")));

        Assert.Contains("MCP_TOOLSETS", ex.Message, StringComparison.Ordinal);
    }
}
