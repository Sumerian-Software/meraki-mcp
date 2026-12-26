using System.Globalization;

namespace MerakiMcp.Modules.Meraki.Caching;

internal enum MerakiCacheMode {
    Off,
    Memory,
    Redis
}

internal enum MerakiCacheTier {
    Reference,
    Entity,
    List
}

internal sealed class MerakiCacheOptions {
    internal const string ModeEnv = "MERAKI_CACHE";
    internal const string TiersEnv = "MERAKI_CACHE_TIERS";
    internal const string MaxEntryBytesEnv = "MERAKI_CACHE_MAX_ENTRY_BYTES";
    internal const string MemoryLimitMbEnv = "MERAKI_CACHE_MEMORY_LIMIT_MB";

    private static readonly Dictionary<MerakiCacheTier, int> DefaultTtlSeconds = new() {
        [MerakiCacheTier.Reference] = 900,
        [MerakiCacheTier.Entity] = 60,
        [MerakiCacheTier.List] = 30
    };

    public MerakiCacheMode Mode { get; init; } = MerakiCacheMode.Memory;
    public IReadOnlySet<MerakiCacheTier> Tiers { get; init; } = new HashSet<MerakiCacheTier> { MerakiCacheTier.Reference, MerakiCacheTier.List };
    public IReadOnlyDictionary<MerakiCacheTier, TimeSpan> Ttls { get; init; } =
        DefaultTtlSeconds.ToDictionary(kv => kv.Key, kv => TimeSpan.FromSeconds(kv.Value));
    public long MaxEntryBytes { get; init; } = 4L * 1024 * 1024;
    public long MemoryLimitBytes { get; init; } = 256L * 1024 * 1024;
    public bool IsEnabled => Mode != MerakiCacheMode.Off && Tiers.Count > 0;

    /// <summary>How long a read is cached, or null when it isn't.</summary>
    internal TimeSpan? EntryTtl(MerakiCacheTier tier) =>
        Mode != MerakiCacheMode.Off && Tiers.Contains(tier) ? Ttls[tier] : null;

    public static MerakiCacheOptions Off { get; } = new() { Mode = MerakiCacheMode.Off };

    internal static string TtlEnv(MerakiCacheTier tier) =>
        $"MERAKI_CACHE_{tier.ToString().ToUpperInvariant()}_TTL_SECONDS";

    public static MerakiCacheOptions FromConfiguration(IConfiguration configuration) {
        ArgumentNullException.ThrowIfNull(configuration);

        var mode = (configuration[ModeEnv] ?? "memory").Trim().ToLowerInvariant() switch {
            "off" => MerakiCacheMode.Off,
            "memory" or "" => MerakiCacheMode.Memory,
            "redis" => MerakiCacheMode.Redis,
            var other => throw new InvalidOperationException(
                $"Unknown {ModeEnv} '{other}'. Supported values: off, memory, redis.")
        };

        var ttls = new Dictionary<MerakiCacheTier, TimeSpan>();
        foreach (var (tier, fallback) in DefaultTtlSeconds) {
            ttls[tier] = TimeSpan.FromSeconds(ReadInt(configuration, TtlEnv(tier), fallback, min: 0));
        }

        var tiers = new HashSet<MerakiCacheTier>();
        foreach (var name in (configuration[TiersEnv] ?? "reference,list")
                     .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) {
            if (string.Equals(name, "none", StringComparison.OrdinalIgnoreCase)) {
                continue;
            }
            if (!Enum.TryParse<MerakiCacheTier>(name, ignoreCase: true, out var tier) || int.TryParse(name, out _)) {
                throw new InvalidOperationException(
                    $"Unknown tier '{name}' in {TiersEnv}. Supported values: reference, entity, list, none.");
            }
            if (ttls[tier] > TimeSpan.Zero) {
                tiers.Add(tier);
            }
        }

        return new MerakiCacheOptions {
            Mode = mode,
            Tiers = tiers,
            Ttls = ttls,
            MaxEntryBytes = ReadInt(configuration, MaxEntryBytesEnv, 4 * 1024 * 1024, min: 1),
            MemoryLimitBytes = ReadInt(configuration, MemoryLimitMbEnv, 256, min: 1) * 1024L * 1024L
        };
    }

    private static int ReadInt(IConfiguration configuration, string name, int fallback, int min) {
        var raw = configuration[name];
        if (string.IsNullOrWhiteSpace(raw)) {
            return fallback;
        }
        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) || value < min) {
            throw new InvalidOperationException($"{name} must be an integer >= {min}.");
        }
        return value;
    }
}
