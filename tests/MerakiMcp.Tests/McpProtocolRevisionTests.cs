using System.Net;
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
public sealed class McpProtocolRevisionTests : IAsyncLifetime {
    private const string Modern = "2026-07-28";

    private readonly string _tempDir = Path.Join(Path.GetTempPath(), "meraki-mcp-revisions-" + Guid.NewGuid().ToString("N"));
    private readonly Dictionary<string, string?> _priorEnv = [];
    private readonly bool _priorFallback = TokenStoreRuntime.DisableDefaultFallback;
    private readonly FakeDashboard _meraki = new() {
        Api = r => r.ApiPath == "/organizations/1/assurance/alerts/5" ? FakeDashboard.Json("""{"id":"5","title":"Printer offline"}""") : null
    };
    private WebApplication? _app;
    private HttpClient _client = null!;
    private string _bearer = "";
    private int _nextId;

    private async Task StartAsync(params (string Name, string? Value)[] env) {
        Directory.CreateDirectory(_tempDir);
        SetEnv("MERAKI_API_CATALOG", "off");
        SetEnv("MERAKI_TOKEN_STORE_BACKEND", null);
        SetEnv("MERAKI_DPKEY_DIR", Path.Join(_tempDir, "dp-keys"));
        SetEnv("MCP_HTTP_STATELESS", null);
        SetEnv("MCP_ALLOW_OPEN_DCR", "1");
        SetEnv("MCP_DCR_INITIAL_ACCESS_TOKEN", null);
        SetEnv("MCP_DCR_ALLOWED_REDIRECT_URIS", "https://client.example/callback");
        foreach (var name in new[] { "MCP_TOOLSETS", "MCP_ENABLED_TOOLS", "MERAKI_READ_ONLY", McpToolLimits.CallTimeoutEnv }) {
            SetEnv(name, null);
        }
        foreach (var (name, value) in env) {
            SetEnv(name, value);
        }

        var config = new AppConfig {
            AuthBaseUrl = "http://localhost",
            PublicBaseUrl = "http://localhost",
            HttpPort = 3000,
            Meraki = new MerakiSettings { Url = MerakiTestHelpers.DashboardUrl, TokenStorePath = Path.Join(_tempDir, "tokens.json") }
        };
        _app = HttpHost.Build([], config, DateTime.UtcNow, "text", builder => {
            builder.WebHost.UseTestServer();
            builder.Services.AddSingleton<IHttpClientFactory>(new SingleHttpClientFactory(new HttpClient(_meraki)));
        });
        await _app.StartAsync();
        _client = _app.GetTestClient();
        _bearer = (await _app.Services.GetRequiredService<ITokenStore>().CreateSessionAsync(
            MerakiTestHelpers.Session().Serialize())).AccessToken;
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
        if (Directory.Exists(_tempDir)) {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private static Dictionary<string, object> ModernMeta(string version = Modern) => new() {
        ["io.modelcontextprotocol/protocolVersion"] = version,
        ["io.modelcontextprotocol/clientCapabilities"] = new { },
        ["io.modelcontextprotocol/clientInfo"] = new { name = "test-client", version = "1.0" }
    };

    private async Task<HttpResponseMessage> PostAsync(
        string method, object? parameters, string? protocolVersion, bool auth = true, string? sessionId = null,
        bool notification = false, string? mcpName = null) {
        object message = notification
            ? new { jsonrpc = "2.0", method, @params = parameters ?? new { } }
            : new { jsonrpc = "2.0", id = ++_nextId, method, @params = parameters ?? new { } };
        var request = new HttpRequestMessage(HttpMethod.Post, "/mcp") {
            Content = new StringContent(JsonSerializer.Serialize(message), Encoding.UTF8, "application/json")
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        if (protocolVersion is not null) {
            request.Headers.Add("MCP-Protocol-Version", protocolVersion);
        }
        if (protocolVersion == Modern) {
            request.Headers.Add("Mcp-Method", method);
            if (mcpName is not null) {
                request.Headers.Add("Mcp-Name", mcpName);
            }
        }
        if (sessionId is not null) {
            request.Headers.Add("Mcp-Session-Id", sessionId);
        }
        if (auth) {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _bearer);
        }
        using (request) {
            return await _client.SendAsync(request);
        }
    }

    private static async Task<(string Body, JsonElement Message)> ReadAsync(HttpResponseMessage response) {
        var body = await response.Content.ReadAsStringAsync();
        var data = body.Split('\n').Select(l => l.Trim())
            .LastOrDefault(l => l.StartsWith("data:", StringComparison.Ordinal))?["data:".Length..] ?? body;
        return (body, JsonElement.Parse(data));
    }

    private async Task<JsonElement> ModernAsync(string method, string? tool = null, object? arguments = null) {
        var parameters = new Dictionary<string, object> { ["_meta"] = ModernMeta() };
        if (tool is not null) {
            parameters["name"] = tool;
            parameters["arguments"] = arguments ?? new { };
        }
        using var response = await PostAsync(method, parameters, Modern, mcpName: tool);
        Assert.False(response.Headers.Contains("Mcp-Session-Id"));
        var (body, message) = await ReadAsync(response);
        Assert.DoesNotContain("notifications/message", body, StringComparison.Ordinal);
        Assert.False(message.TryGetProperty("error", out var error), error.ToString());
        return message.GetProperty("result");
    }

    private static void AssertServerInfo(JsonElement serverInfo) {
        Assert.Equal("meraki-mcp", serverInfo.GetProperty("name").GetString());
        var version = serverInfo.GetProperty("version").GetString();
        Assert.Equal(McpRuntime.Version, version);
        Assert.NotEqual("0.0.0.0", version);
        Assert.False(string.IsNullOrWhiteSpace(version));
    }

    private static string Text(JsonElement toolResult) => toolResult.GetProperty("content")[0].GetProperty("text").GetString()!;

    [Fact]
    public async Task Modern_client_discovers_lists_and_calls_tools_without_a_session() {
        await StartAsync();

        var discover = await ModernAsync("server/discover");
        Assert.Contains(Modern, discover.GetProperty("supportedVersions").EnumerateArray().Select(v => v.GetString()));
        Assert.True(discover.GetProperty("capabilities").TryGetProperty("tools", out _));
        Assert.Contains(MerakiTestHelpers.DashboardUrl, discover.GetProperty("instructions").GetString(), StringComparison.Ordinal);
        AssertServerInfo(discover.GetProperty("_meta").GetProperty("io.modelcontextprotocol/serverInfo"));

        var tools = await ModernAsync("tools/list");
        Assert.Contains(tools.GetProperty("tools").EnumerateArray(), t => t.GetProperty("name").GetString() == "meraki_get_alert");

        var call = await ModernAsync("tools/call", "meraki_get_alert", new { alert_id = "5" });
        Assert.False(call.TryGetProperty("isError", out var isError) && isError.GetBoolean(), Text(call));
        Assert.Contains("Printer", Text(call), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Modern_client_gets_protocol_errors_for_bad_requests() {
        await StartAsync();

        using var unsupported = await PostAsync("tools/list", new Dictionary<string, object> { ["_meta"] = ModernMeta("2099-01-01") }, "2099-01-01");
        Assert.Equal(HttpStatusCode.BadRequest, unsupported.StatusCode);
        var unsupportedError = (await ReadAsync(unsupported)).Message.GetProperty("error");
        Assert.Contains(Modern, unsupportedError.GetProperty("data").GetProperty("supported").EnumerateArray().Select(v => v.GetString()));

        using var mismatch = await PostAsync("tools/call",
            new Dictionary<string, object> { ["_meta"] = ModernMeta(), ["name"] = "meraki_get_alert", ["arguments"] = new { alert_id = "5" } },
            Modern, mcpName: "meraki_list_alerts");
        Assert.Equal(HttpStatusCode.BadRequest, mismatch.StatusCode);

        using var get = new HttpRequestMessage(HttpMethod.Get, "/mcp");
        get.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        get.Headers.Add("MCP-Protocol-Version", Modern);
        get.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _bearer);
        using var getResponse = await _client.SendAsync(get);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, getResponse.StatusCode);
    }

    [Theory]
    [InlineData(Modern, "tools/list")]
    [InlineData(Modern, "server/discover")]
    [InlineData("2025-11-25", "initialize")]
    [InlineData("2025-06-18", "initialize")]
    public async Task Requests_without_a_bearer_get_an_OAuth_challenge(string version, string method) {
        await StartAsync();
        object parameters = method == "initialize"
            ? new { protocolVersion = version, capabilities = new { }, clientInfo = new { name = "t", version = "0" } }
            : new Dictionary<string, object> { ["_meta"] = ModernMeta() };

        using var response = await PostAsync(method, parameters, version == Modern ? version : null, auth: false);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var challenge = string.Join(" ", response.Headers.WwwAuthenticate.Select(h => h.ToString()));
        Assert.StartsWith("Bearer", challenge, StringComparison.Ordinal);
        Assert.Contains("resource_metadata=\"http://localhost/.well-known/oauth-protected-resource", challenge, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("2025-11-25", null)]
    [InlineData("2025-06-18", null)]
    [InlineData("2025-11-25", "1")]
    [InlineData("2025-06-18", "1")]
    public async Task Initialize_clients_still_work(string version, string? stateless) {
        await StartAsync(("MCP_HTTP_STATELESS", stateless));

        using var init = await PostAsync("initialize",
            new { protocolVersion = version, capabilities = new { }, clientInfo = new { name = "legacy", version = "1.0" } }, null);
        var (_, initMessage) = await ReadAsync(init);
        Assert.Equal(version, initMessage.GetProperty("result").GetProperty("protocolVersion").GetString());
        AssertServerInfo(initMessage.GetProperty("result").GetProperty("serverInfo"));
        var sessionId = init.Headers.TryGetValues("Mcp-Session-Id", out var ids) ? ids.Single() : null;
        Assert.Equal(stateless is null, sessionId is not null);

        using var initialized = await PostAsync("notifications/initialized", null, version, sessionId: sessionId, notification: true);
        Assert.Equal(HttpStatusCode.Accepted, initialized.StatusCode);

        using var list = await PostAsync("tools/list", null, version, sessionId: sessionId);
        var (_, listMessage) = await ReadAsync(list);
        Assert.Contains(listMessage.GetProperty("result").GetProperty("tools").EnumerateArray(),
            t => t.GetProperty("name").GetString() == "meraki_get_alert");

        using var call = await PostAsync("tools/call", new { name = "meraki_get_alert", arguments = new { alert_id = "5" } }, version, sessionId: sessionId);
        var (callBody, callMessage) = await ReadAsync(call);
        Assert.Contains("Printer", Text(callMessage.GetProperty("result")), StringComparison.Ordinal);
        Assert.DoesNotContain("notifications/message", callBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Oversized_tool_output_is_trimmed_with_a_note() {
        var rows = string.Join(",", Enumerable.Range(1, 1_000).Select(i => $$"""{"serial":"Q2XX-{{i}}","name":"h{{i}}","address":"{{new string('x', 200)}}"}"""));
        _meraki.Api = _ => FakeDashboard.Json("[" + rows + "]");
        await StartAsync();

        var text = Text(await ModernAsync("tools/call", "meraki_list_devices", new { limit = 1000 }));

        Assert.True(text.Length <= McpToolLimits.MaxResultChars, text.Length.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Contains("truncated", text, StringComparison.Ordinal);
        Assert.Contains("\"name\":\"h1\"", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_call_that_outlives_the_ceiling_is_stopped_with_a_clear_error() {
        _meraki.Delay = Timeout.InfiniteTimeSpan;
        await StartAsync((McpToolLimits.CallTimeoutEnv, "1"));

        var result = await ModernAsync("tools/call", "meraki_get_alert", new { alert_id = "5" });

        Assert.True(result.GetProperty("isError").GetBoolean());
        Assert.Equal("Meraki didn't answer within 1 s, so the call was stopped. Try a narrower request or a smaller page.", Text(result));
    }

    [Fact]
    public async Task An_HttpClient_timeout_is_reported_as_Meraki_not_answering() {
        _meraki.Unreachable = new TaskCanceledException("timed out", new TimeoutException());
        await StartAsync();

        var result = await ModernAsync("tools/call", "meraki_get_alert", new { alert_id = "5" });

        Assert.True(result.GetProperty("isError").GetBoolean());
        Assert.StartsWith($"Meraki didn't answer within {McpToolLimits.MerakiRequestTimeoutSeconds} s.", Text(result), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_out_of_range_call_timeout_stops_startup() {
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => StartAsync((McpToolLimits.CallTimeoutEnv, "600")));

        Assert.Contains(McpToolLimits.CallTimeoutEnv, ex.Message, StringComparison.Ordinal);
    }
}
