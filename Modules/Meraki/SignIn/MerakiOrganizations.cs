using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;

namespace MerakiMcp.Modules.Meraki.SignIn;

/// <summary>
/// The organizations each MCP session has open. A dashboard login reaches one organization at a time; opening another
/// one's page gives a second set of cookies that works beside the first. Kept in memory only, and opened again when missing.
/// </summary>
internal sealed class MerakiOrganizations(MerakiLogin login) : IDisposable {
    private static readonly TimeSpan IdleLifetime = TimeSpan.FromHours(1);

    private readonly MemoryCache _sessions = new(new MemoryCacheOptions());
    private readonly Lock _gate = new();

    public void Dispose() => _sessions.Dispose();

    internal OpenOrganizations For(string sessionId) {
        lock (_gate) {
            return _sessions.GetOrCreate(sessionId, entry => {
                entry.SlidingExpiration = IdleLifetime;
                return new OpenOrganizations(login);
            })!;
        }
    }

    /// <summary>Forgets a session's organizations and returns the logins that were open.</summary>
    internal IReadOnlyList<MerakiSession> Close(string sessionId) {
        lock (_gate) {
            var open = _sessions.Get<OpenOrganizations>(sessionId)?.Open ?? [];
            _sessions.Remove(sessionId);
            return open;
        }
    }
}

internal sealed class OpenOrganizations(MerakiLogin login) {
    private readonly ConcurrentDictionary<string, Lazy<Task<MerakiSession>>> _open = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> _owners = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Dashboard address by organization id; null until the list is read.</summary>
    internal IReadOnlyDictionary<string, Uri>? Addresses { get; set; }

    internal IReadOnlyList<MerakiSession> Open =>
        [.. _open.Values.Where(o => o.IsValueCreated && o.Value.IsCompletedSuccessfully).Select(o => o.Value.Result)];

    internal async Task<MerakiSession> OpenAsync(string organization, Uri address, MerakiSession session, CancellationToken cancellationToken) {
        // Callers share one opening, so one caller's cancellation must not end it.
        var opening = _open.GetOrAdd(organization, _ => new(() => login.OpenOrganizationAsync(session, address, CancellationToken.None)));
        try {
            return await opening.Value.WaitAsync(cancellationToken).ConfigureAwait(false);
        } catch when (opening.Value.IsFaulted || opening.Value.IsCanceled) {
            _open.TryRemove(KeyValuePair.Create(organization, opening));
            throw;
        }
    }

    internal void Update(string organization, MerakiSession session) => _open[organization] = new(Task.FromResult(session));

    internal void Forget(string organization) => _open.TryRemove(organization, out _);

    /// <summary>The organization that owns a <c>networks/{id}</c> or <c>devices/{serial}</c>, when known.</summary>
    internal string? Owner(string place) => _owners.GetValueOrDefault(place);

    internal void SetOwner(string place, string organization) => _owners[place] = organization;

    /// <summary>Notes the networks and devices an answer names.</summary>
    internal void Learn(string organization, string endpoint, JsonElement data) {
        var rows = data.ValueKind == JsonValueKind.Object && data.TryGetProperty("items", out var items) ? items : data;
        if (rows.ValueKind != JsonValueKind.Array) {
            return;
        }
        var networks = endpoint.TrimEnd('/').EndsWith("/networks", StringComparison.Ordinal);
        foreach (var row in rows.EnumerateArray().Where(r => r.ValueKind == JsonValueKind.Object)) {
            Note("networks/", row, networks ? "id" : "networkId");
            Note("devices/", row, "serial");
            if (row.TryGetProperty("network", out var network) && network.ValueKind == JsonValueKind.Object) {
                Note("networks/", network, "id");
            }
        }

        void Note(string kind, JsonElement row, string name) {
            if (row.TryGetProperty(name, out var id) && id.ValueKind == JsonValueKind.String && id.GetString() is { Length: > 0 } value) {
                _owners[kind + value] = organization;
            }
        }
    }
}
