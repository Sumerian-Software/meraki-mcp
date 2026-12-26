namespace MerakiMcp.Modules.Meraki.Caching;

internal enum MerakiEvictionScope {
    Resource,
    Global,
    Session
}

internal sealed class MerakiCacheMetrics {
    private readonly long[] _hits = new long[Enum.GetValues<MerakiCacheTier>().Length];
    private readonly long[] _misses = new long[Enum.GetValues<MerakiCacheTier>().Length];
    private readonly long[] _invalidations = new long[Enum.GetValues<MerakiEvictionScope>().Length];
    private long _evictions;
    private long _oversize;
    private long _bypassed;

    public long Hits(MerakiCacheTier tier) => Interlocked.Read(ref _hits[(int)tier]);
    public long Misses(MerakiCacheTier tier) => Interlocked.Read(ref _misses[(int)tier]);
    public long Evictions => Interlocked.Read(ref _evictions);
    public long Invalidations(MerakiEvictionScope scope) => Interlocked.Read(ref _invalidations[(int)scope]);
    public long Oversize => Interlocked.Read(ref _oversize);
    public long Bypassed => Interlocked.Read(ref _bypassed);

    internal void Hit(MerakiCacheTier tier) => Interlocked.Increment(ref _hits[(int)tier]);
    internal void Miss(MerakiCacheTier tier) => Interlocked.Increment(ref _misses[(int)tier]);
    internal void Evicted(int tags, MerakiEvictionScope scope) {
        Interlocked.Add(ref _evictions, tags);
        Interlocked.Increment(ref _invalidations[(int)scope]);
    }
    internal void TooLarge() => Interlocked.Increment(ref _oversize);
    internal void Bypass() => Interlocked.Increment(ref _bypassed);
}
