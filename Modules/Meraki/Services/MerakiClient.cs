using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using MerakiMcp.Modules.Authentication.Services;
using MerakiMcp.Modules.Common;
using MerakiMcp.Modules.Common.Models;
using MerakiMcp.Modules.Common.Security;
using MerakiMcp.Modules.Mcp;
using MerakiMcp.Modules.Meraki.Caching;
using MerakiMcp.Modules.Meraki.SignIn;

namespace MerakiMcp.Modules.Meraki.Services;

/// <summary>One page of a list, and the cursor parameters that fetch the next one (null on the last page).</summary>
internal sealed record MerakiPage(JsonElement Data, IReadOnlyDictionary<string, string>? Next);

/// <summary>Rows gathered over several pages; <see cref="More"/> when Meraki had further pages.</summary>
internal sealed record MerakiRows(List<JsonElement> Rows, bool More);

/// <summary>Meraki Dashboard API client acting as one session's signed-in user.</summary>
internal sealed class MerakiClient {
    internal static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(McpToolLimits.MerakiRequestTimeoutSeconds);
    internal static readonly TimeSpan MaxRetryAfter = TimeSpan.FromSeconds(30);
    internal const int MaxRateLimitRetries = 3;
    private const int MaxRedirects = 3;
    private const int MaxPages = 20;
    private const int MaxParallelLookups = 8;
    private static readonly string[] CursorNames = ["startingAfter", "endingBefore", "perPage"];

    private readonly MerakiSettings _settings;
    private readonly HttpClient _httpClient;
    private readonly ITokenStore _tokenStore;
    private readonly string _sessionId;
    private readonly OpenOrganizations _organizations;
    private readonly ILogger<MerakiClient>? _logger;
    private readonly MerakiReadCache? _readCache;
    private readonly TimeProvider _time;

    internal MerakiClient(
        MerakiSettings settings,
        HttpClient httpClient,
        ITokenStore tokenStore,
        string sessionId,
        OpenOrganizations organizations,
        ILogger<MerakiClient>? logger = null,
        MerakiReadCache? readCache = null,
        TimeProvider? time = null) {
        _settings = settings;
        _httpClient = httpClient;
        _tokenStore = tokenStore;
        _sessionId = sessionId;
        _organizations = organizations;
        _logger = logger;
        _readCache = readCache;
        _time = time ?? TimeProvider.System;
    }

    private string CacheTenant => MerakiReadCache.TenantKey(_settings);

    internal string SessionId => _sessionId;

    internal async Task<JsonElement> GetCachedAsync(
        MerakiCacheTier tier, string endpoint, MerakiQuery? query, IReadOnlyCollection<string> tags, CancellationToken cancellationToken) =>
        (await GetPageCachedAsync(tier, endpoint, query, tags, cancellationToken).ConfigureAwait(false)).Data;

    internal Task<MerakiPage> GetPageCachedAsync(
        MerakiCacheTier tier, string endpoint, MerakiQuery? query, IReadOnlyCollection<string> tags, CancellationToken cancellationToken) =>
        _readCache is null
            ? GetPageAsync(endpoint, query, cancellationToken)
            : _readCache.GetOrFetchAsync(CacheTenant, _sessionId, tier, "GET " + endpoint, query?.Canonical() ?? "", tags,
                ct => GetPageAsync(endpoint, query, ct), cancellationToken);

    /// <summary>Follows a list's pages until it has <paramref name="limit"/> rows or runs out.</summary>
    internal async Task<MerakiRows> GetRowsAsync(
        MerakiCacheTier tier, string endpoint, MerakiQuery? query, IReadOnlyCollection<string> tags, int limit, int maxPerPage,
        CancellationToken cancellationToken, Func<JsonElement, bool>? where = null) {
        var next = (query?.Copy() ?? []).Add("perPage", where is null ? Math.Clamp(limit, 10, maxPerPage) : maxPerPage);
        var rows = new List<JsonElement>();
        for (var fetched = 1; ; fetched++) {
            var page = await GetPageCachedAsync(tier, endpoint, next, tags, cancellationToken).ConfigureAwait(false);
            rows.AddRange(MerakiMcpTools.Rows(page.Data).Where(r => where is null || where(r)));
            if (rows.Count > limit) {
                return new MerakiRows(rows[..limit], More: true);
            }
            if (page.Next is null || rows.Count == limit || fetched == MaxPages) {
                return new MerakiRows(rows, More: page.Next is not null);
            }
            next = next.Copy();
            foreach (var (name, value) in page.Next) {
                next.Add(name, value);
            }
        }
    }

    /// <summary>Evicts every cached read of the tenant except reference data, plus everything cached for this session.</summary>
    internal Task InvalidateCacheAfterWriteAsync(CancellationToken cancellationToken) =>
        _readCache?.InvalidateAfterWriteAsync(CacheTenant, _sessionId, cancellationToken) ?? Task.CompletedTask;

    internal Task<bool> ClearSessionCacheAsync(CancellationToken cancellationToken) =>
        _readCache?.ClearSessionAsync(CacheTenant, _sessionId, cancellationToken) ?? Task.FromResult(false);

    internal async Task<JsonElement> GetAsync(string endpoint, MerakiQuery? query = null, CancellationToken cancellationToken = default) =>
        (await GetPageAsync(endpoint, query, cancellationToken).ConfigureAwait(false)).Data;

    internal async Task<MerakiPage> GetPageAsync(string endpoint, MerakiQuery? query, CancellationToken cancellationToken) {
        var (bytes, link, organization) = await SendAsync(HttpMethod.Get, endpoint, query, null, cancellationToken).ConfigureAwait(false);
        var data = Parse(bytes);
        if (organization is not null) {
            _organizations.Learn(organization, endpoint, data);
        }
        return new MerakiPage(data, NextCursor(link));
    }

    /// <summary>Sends a write; an empty answer comes back as JSON null.</summary>
    internal async Task<JsonElement> WriteAsync(
        HttpMethod method, string endpoint, object? body, MerakiQuery? query = null, CancellationToken cancellationToken = default) {
        var (bytes, _, _) = await SendAsync(method, endpoint, query, body, cancellationToken).ConfigureAwait(false);
        return Parse(bytes);
    }

    private async Task<(byte[] Bytes, string? Link, string? Organization)> SendAsync(
        HttpMethod method, string endpoint, MerakiQuery? query, object? body, CancellationToken cancellationToken) {
        var json = body switch {
            null => null,
            JsonElement element => element.GetRawText(),
            _ => JsonSerializer.Serialize(body)
        };
        var requestBytes = json is null ? 0 : Encoding.UTF8.GetByteCount(json);
        var path = LogValue.Path(endpoint);
        if (json is null) {
            _logger?.MerakiRequest(method.Method, path);
        } else {
            _logger?.MerakiRequestWithBody(method.Method, path, requestBytes);
        }

        var operation = $"{method.Method} {path}";
        var login = MerakiSession.Parse((await _tokenStore.GetSessionAsync(_sessionId, cancellationToken).ConfigureAwait(false))?.Credential)
            ?? throw new UnauthorizedAccessException("The MCP session has ended.");
        var organization = await OrganizationForAsync(login, endpoint, operation, cancellationToken).ConfigureAwait(false);
        var session = organization is null ? login : await OpenAsync(login, organization, operation, cancellationToken).ConfigureAwait(false);
        var jar = new MerakiCookieJar(session.Cookies);
        var url = new Uri(BuildUrl(session.Origin, endpoint, query));
        var throttled = 0;
        var reopened = false;
        while (true) {
            var sw = Stopwatch.StartNew();
            var (response, bytes, cookiesChanged) = await ExchangeAsync(method, url, json, jar, cancellationToken).ConfigureAwait(false);
            using var _ = response;
            sw.Stop();

            if (response.StatusCode == HttpStatusCode.Unauthorized || IsLoginRedirect(url, response)) {
                if (organization is not null && !reopened) {
                    reopened = true;
                    _organizations.Forget(organization);
                    session = await OpenAsync(login, organization, operation, cancellationToken).ConfigureAwait(false);
                    jar = new MerakiCookieJar(session.Cookies);
                    url = new Uri(BuildUrl(session.Origin, endpoint, query));
                    continue;
                }
                if (await IsSignedInAsync(login, cancellationToken).ConfigureAwait(false)) {
                    throw new MerakiApiException($"{operation} failed ({(int)response.StatusCode}): Meraki refused this call, but the sign-in is still valid.", response.StatusCode);
                }
                throw await EndAsync().ConfigureAwait(false);
            }
            if (cookiesChanged && response.IsSuccessStatusCode) {
                var updated = session with { Cookies = jar.Lasting };
                if (organization is null) {
                    await _tokenStore.UpdateCredentialAsync(_sessionId, updated.Serialize()).ConfigureAwait(false);
                } else {
                    _organizations.Update(organization, updated);
                }
            }
            if (response.StatusCode == HttpStatusCode.TooManyRequests) {
                var wait = RetryAfter(response);
                if (throttled++ >= MaxRateLimitRetries || wait > MaxRetryAfter) {
                    throw new MerakiApiException(
                        $"{operation} failed (429): the organization is over Meraki's API rate limit. Try again in {Math.Ceiling(wait.TotalSeconds)} s.",
                        response.StatusCode);
                }
                _logger?.MerakiThrottled(operation, (long)wait.TotalMilliseconds, throttled);
                await Task.Delay(wait, _time, cancellationToken).ConfigureAwait(false);
                continue;
            }
            if (!response.IsSuccessStatusCode) {
                MerakiResponseSanitizer.LogFailure(
                    _logger, operation, response.StatusCode, bytes.Length, sw.ElapsedMilliseconds, () => Encoding.UTF8.GetString(bytes));
                if (response.StatusCode == HttpStatusCode.Forbidden && !await IsSignedInAsync(login, cancellationToken).ConfigureAwait(false)) {
                    throw await EndAsync().ConfigureAwait(false);
                }
                throw MerakiResponseSanitizer.ApiException(operation, response.StatusCode, Encoding.UTF8.GetString(bytes));
            }
            _logger?.MerakiResponse(method.Method, path, (int)response.StatusCode, requestBytes, bytes.Length, sw.ElapsedMilliseconds);
            return (bytes, response.Headers.TryGetValues("Link", out var links) ? string.Join(',', links) : null, organization);
        }
    }

    private async Task<UnauthorizedAccessException> EndAsync() {
        await _tokenStore.InvalidateSessionAsync(_sessionId).ConfigureAwait(false);
        return new UnauthorizedAccessException("Meraki ended this sign-in.");
    }

    private async Task<MerakiSession> OpenAsync(MerakiSession login, string organization, string operation, CancellationToken cancellationToken) {
        if (_organizations.Addresses?.ContainsKey(organization) != true) {
            _organizations.Addresses = await AddressesAsync(login, cancellationToken).ConfigureAwait(false);
        }
        if (!_organizations.Addresses.TryGetValue(organization, out var address)) {
            throw new MerakiApiException($"{operation} failed (404): this sign-in has no organization {organization}.", HttpStatusCode.NotFound);
        }
        try {
            return await _organizations.OpenAsync(organization, address, login, cancellationToken).ConfigureAwait(false);
        } catch (MerakiSignInException ex) {
            throw await IsSignedInAsync(login, cancellationToken).ConfigureAwait(false)
                ? new MerakiApiException($"{operation} failed: {ex.Message}", HttpStatusCode.Forbidden)
                : await EndAsync().ConfigureAwait(false);
        }
    }

    private async Task<Dictionary<string, Uri>> AddressesAsync(MerakiSession login, CancellationToken cancellationToken) {
        var url = new Uri(BuildUrl(login.Origin, "/organizations", null));
        var (response, bytes, _) = await ExchangeAsync(
            HttpMethod.Get, url, null, new MerakiCookieJar(login.Cookies), cancellationToken).ConfigureAwait(false);
        using var _ = response;
        if (!response.IsSuccessStatusCode) {
            var refused = response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden || IsLoginRedirect(url, response);
            throw refused && !await IsSignedInAsync(login, cancellationToken).ConfigureAwait(false)
                ? await EndAsync().ConfigureAwait(false)
                : MerakiResponseSanitizer.ApiException("GET /organizations", response.StatusCode, Encoding.UTF8.GetString(bytes));
        }
        var addresses = new Dictionary<string, Uri>(StringComparer.Ordinal);
        foreach (var row in MerakiMcpTools.Rows(Parse(bytes))) {
            if (row.TryGetProperty("id", out var id) && id.GetString() is { } key
                && row.TryGetProperty("url", out var link) && Uri.TryCreate(link.GetString(), UriKind.Absolute, out var address)) {
                addresses[key] = address;
            }
        }
        return addresses;
    }

    /// <summary>The organization a call belongs to; null for calls about the user, which any login answers.</summary>
    private async Task<string?> OrganizationForAsync(MerakiSession login, string endpoint, string operation, CancellationToken cancellationToken) {
        var parts = endpoint.Split('?')[0].Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || parts[0] is not ("organizations" or "networks" or "devices")) {
            return null;
        }
        if (parts[0] == "organizations") {
            return parts[1];
        }
        var place = $"{parts[0]}/{parts[1]}";
        return _organizations.Owner(place) ?? await FindOwnerAsync(login, place, operation, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Asks every organization for a network or device nothing has listed yet.</summary>
    private async Task<string> FindOwnerAsync(MerakiSession login, string place, string operation, CancellationToken cancellationToken) {
        _organizations.Addresses ??= await AddressesAsync(login, cancellationToken).ConfigureAwait(false);
        using var found = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        string? owner = null;
        var missed = 0;
        try {
            await Parallel.ForEachAsync(_organizations.Addresses,
                new ParallelOptions { MaxDegreeOfParallelism = MaxParallelLookups, CancellationToken = found.Token }, async (organization, ct) => {
                    try {
                        var session = await _organizations.OpenAsync(organization.Key, organization.Value, login, ct).ConfigureAwait(false);
                        var (response, _, _) = await ExchangeAsync(
                            HttpMethod.Get, new Uri(BuildUrl(session.Origin, "/" + place, null)), null, new MerakiCookieJar(session.Cookies), ct).ConfigureAwait(false);
                        using var _ = response;
                        if (response.IsSuccessStatusCode) {
                            Interlocked.CompareExchange(ref owner, organization.Key, null);
                            await found.CancelAsync().ConfigureAwait(false);
                        } else if (response.StatusCode != HttpStatusCode.NotFound) {
                            Interlocked.Increment(ref missed);
                        }
                    } catch (Exception ex) when (ex is MerakiSignInException or HttpRequestException
                        || (ex is TaskCanceledException && !ct.IsCancellationRequested)) {
                        Interlocked.Increment(ref missed);
                    }
                }).ConfigureAwait(false);
        } catch (OperationCanceledException) when (owner is not null && !cancellationToken.IsCancellationRequested) {
        }
        if (owner is not null) {
            _organizations.SetOwner(place, owner);
            return owner;
        }
        if (missed > 0 && !await IsSignedInAsync(login, cancellationToken).ConfigureAwait(false)) {
            throw await EndAsync().ConfigureAwait(false);
        }
        throw new MerakiApiException(
            $"{operation} failed (404): not found in the {_organizations.Addresses.Count - missed} organizations checked"
            + (missed > 0 ? $"; {missed} more couldn't be checked." : "."), HttpStatusCode.NotFound);
    }

    private async Task<(HttpResponseMessage Response, byte[] Bytes, bool CookiesChanged)> ExchangeAsync(
        HttpMethod method, Uri url, string? json, MerakiCookieJar jar, CancellationToken cancellationToken) {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(RequestTimeout);
        HttpResponseMessage? response = null;
        var changed = false;
        try {
            for (var hops = 0; ; hops++) {
                using var request = NewRequest(method, url, jar);
                if (method != HttpMethod.Get) {
                    request.Headers.TryAddWithoutValidation("X-CSRF-Token", await CsrfTokenAsync(url, jar, deadline.Token).ConfigureAwait(false));
                }
                if (json is not null) {
                    request.Content = new StringContent(json, Encoding.UTF8, "application/json");
                }
                response = await _httpClient.SendAsync(request, deadline.Token).ConfigureAwait(false);
                changed |= jar.Absorb(url, response.Headers);
                if (hops < MaxRedirects && RedirectTarget(method, url, response) is { } target) {
                    response.Dispose();
                    url = target;
                    continue;
                }
                return (response, await response.Content.ReadAsByteArrayAsync(deadline.Token).ConfigureAwait(false), changed);
            }
        } catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested) {
            response?.Dispose();
            throw new TaskCanceledException(ex.Message, new TimeoutException(McpToolLimits.RequestTimeoutMessage()));
        } catch {
            response?.Dispose();
            throw;
        }
    }

    private static HttpRequestMessage NewRequest(HttpMethod method, Uri url, MerakiCookieJar jar) {
        var request = new HttpRequestMessage(method, url);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.TryAddWithoutValidation("User-Agent", MerakiLogin.UserAgent);
        if (jar.HeaderFor(url) is { Length: > 0 } cookies) {
            request.Headers.TryAddWithoutValidation("Cookie", cookies);
        }
        return request;
    }

    /// <summary>Meraki takes changes from a dashboard session only with a token issued for that host.</summary>
    private async Task<string> CsrfTokenAsync(Uri url, MerakiCookieJar jar, CancellationToken cancellationToken) {
        using var request = NewRequest(HttpMethod.Get, new Uri(url, "/csrf/token"), jar);
        using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        var body = Parse(await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false));
        return body.ValueKind == JsonValueKind.Object && body.TryGetProperty("csrf_token", out var token) && token.GetString() is { Length: > 0 } value
            ? value
            : throw new MerakiApiException("Meraki gave no token for changes, so nothing was changed.");
    }

    /// <summary>False only when Meraki says the login is over; a failed check doesn't end the session.</summary>
    private async Task<bool> IsSignedInAsync(MerakiSession session, CancellationToken cancellationToken) {
        try {
            var url = new Uri(BuildUrl(session.Origin, "/administered/identities/me", null));
            var (response, _, _) = await ExchangeAsync(HttpMethod.Get, url, null, new MerakiCookieJar(session.Cookies), cancellationToken).ConfigureAwait(false);
            using var __ = response;
            return response.StatusCode != HttpStatusCode.Unauthorized && !IsLoginRedirect(url, response);
        } catch (Exception ex) when (ex is HttpRequestException || (ex is TaskCanceledException && !cancellationToken.IsCancellationRequested)) {
            return true;
        }
    }

    private static bool IsLoginRedirect(Uri from, HttpResponseMessage response) =>
        (int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } location
        && new Uri(from, location).AbsolutePath.StartsWith("/login", StringComparison.Ordinal);

    /// <summary>
    /// Meraki may send a call to the host that serves the organization. Cookies go only to Meraki's hosts, and a write is
    /// repeated only when the status keeps its method and body.
    /// </summary>
    private Uri? RedirectTarget(HttpMethod method, Uri from, HttpResponseMessage response) {
        var status = (int)response.StatusCode;
        if (response.Headers.Location is not { } location || IsLoginRedirect(from, response)
            || !(status is 307 or 308 || (status is 301 or 302 && method == HttpMethod.Get))) {
            return null;
        }
        var target = new Uri(from, location);
        return _settings.IsMerakiHost(target) ? target : null;
    }

    private TimeSpan RetryAfter(HttpResponseMessage response) {
        var header = response.Headers.RetryAfter;
        var wait = header?.Delta ?? (header?.Date - _time.GetUtcNow()) ?? TimeSpan.FromSeconds(1);
        return wait > TimeSpan.Zero ? wait : TimeSpan.FromSeconds(1);
    }

    /// <summary>The paging parameters of the <c>rel=next</c> URL in an RFC 5988 Link header.</summary>
    internal static Dictionary<string, string>? NextCursor(string? link) {
        foreach (var part in (link ?? "").Split('<', StringSplitOptions.RemoveEmptyEntries)) {
            var end = part.IndexOf('>', StringComparison.Ordinal);
            if (end < 0) {
                continue;
            }
            var attributes = part[(end + 1)..].Replace("\"", "", StringComparison.Ordinal).Replace(" ", "", StringComparison.Ordinal);
            var question = part.IndexOf('?', StringComparison.Ordinal);
            if (!attributes.Split([';', ',']).Contains("rel=next", StringComparer.OrdinalIgnoreCase) || question < 0 || question > end) {
                continue;
            }
            var query = QueryHelpers.ParseQuery(part[(question + 1)..end]);
            var cursor = CursorNames.Where(query.ContainsKey).ToDictionary(n => n, n => query[n].ToString(), StringComparer.Ordinal);
            return cursor.ContainsKey("startingAfter") || cursor.ContainsKey("endingBefore") ? cursor : null;
        }
        return null;
    }

    internal static string BuildUrl(string origin, string endpoint, MerakiQuery? query) {
        var url = origin + MerakiSettings.ApiPath + (endpoint.StartsWith('/') ? endpoint : "/" + endpoint);
        return query is null || query.Count == 0
            ? url
            : url + (url.Contains('?', StringComparison.Ordinal) ? "&" : "?") + query;
    }

    private static JsonElement Parse(byte[] bytes) {
        try {
            return JsonSerializer.Deserialize<JsonElement>(bytes.Length == 0 ? "null"u8 : bytes);
        } catch (JsonException ex) {
            throw new MerakiApiException("Meraki's answer wasn't JSON.", ex);
        }
    }
}
