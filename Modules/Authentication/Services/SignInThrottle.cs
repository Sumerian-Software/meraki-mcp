using System.Collections.Concurrent;

namespace MerakiMcp.Modules.Authentication.Services;

/// <summary>
/// Stops guessing one email's password before it reaches Meraki, whose own login throttle
/// counts every sign-in through this server as a single client IP.
/// </summary>
internal sealed class SignInThrottle(TimeProvider clock) {
    internal const int MaxFailures = 5;
    internal static readonly TimeSpan Window = TimeSpan.FromMinutes(15);
    private const int MaxTracked = 10_000;

    private readonly ConcurrentDictionary<string, List<DateTimeOffset>> _attempts = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Counts an attempt before it reaches Meraki, so parallel requests can't all pass the check; false when the
    /// email is locked. Call <see cref="Refund"/> when the attempt didn't test the password.
    /// </summary>
    public bool TryReserve(string email) {
        if (_attempts.Count >= MaxTracked && !_attempts.ContainsKey(email)) {
            EvictOldest();
        }
        var times = _attempts.GetOrAdd(email, _ => []);
        lock (times) {
            Prune(times);
            if (times.Count >= MaxFailures) {
                return false;
            }
            times.Add(clock.GetUtcNow());
            return true;
        }
    }

    public void Refund(string email) {
        if (_attempts.TryGetValue(email, out var times)) {
            lock (times) {
                if (times.Count > 0) {
                    times.RemoveAt(times.Count - 1);
                }
            }
        }
    }

    public void Succeeded(string email) => _attempts.TryRemove(email, out _);

    private void EvictOldest() {
        var oldest = _attempts
            .Select(p => (p.Key, Last: LastAttempt(p.Value)))
            .OrderBy(p => p.Last)
            .Take(MaxTracked / 10)
            .Select(p => p.Key)
            .ToList();
        foreach (var key in oldest) {
            _attempts.TryRemove(key, out _);
        }
    }

    private static DateTimeOffset LastAttempt(List<DateTimeOffset> times) {
        lock (times) {
            return times.Count > 0 ? times[^1] : DateTimeOffset.MinValue;
        }
    }

    private void Prune(List<DateTimeOffset> times) {
        var cutoff = clock.GetUtcNow() - Window;
        times.RemoveAll(t => t < cutoff);
    }
}
