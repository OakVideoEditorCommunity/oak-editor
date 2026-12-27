namespace Oak.Application;

public readonly record struct SequenceCacheKey(ulong Sequence, long Revision, int Width, int Height);

public sealed class SequenceCachePolicy
{
    public const int DefaultCapacity = 8;

    private sealed class Entry(SequenceCacheKey key, long first, long end, long lastUsed)
    {
        internal SequenceCacheKey Key { get; } = key;
        internal long First { get; } = first;
        internal long End { get; } = end;
        internal long LastUsed { get; set; } = lastUsed;
    }

    private readonly object sync = new();
    private readonly Dictionary<long, Entry> entries = [];
    private readonly int capacity;
    private long nextToken, clock;

    /// <summary>Limit resident frame ranges independently of the number of pending render
    /// requests.</summary>
    public SequenceCachePolicy(int capacity = DefaultCapacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        this.capacity = capacity;
    }

    public int Capacity => capacity;
    public int Count { get { lock (sync) return entries.Count; } }

    /// <summary>Reserve a monotonically increasing token before asynchronous rendering starts.</summary>
    public long Begin()
    {
        lock (sync) return checked(++nextToken);
    }

    /// <summary>Publish a half-open frame range and return the least recently used tokens whose buffers the
    /// caller can release.</summary>
    public IReadOnlyList<long> Publish(SequenceCacheKey key, long first, long end, long token)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(first);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(end, first);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(token);
        lock (sync)
        {
            if (entries.ContainsKey(token)) throw new ArgumentException("Cache token is already published", nameof(token));
            entries.Add(token, new Entry(key, first, end, NextClock()));
            List<long> evicted = [];
            while (entries.Count > capacity)
            {
                Entry? oldest = null;
                long oldestToken = 0;
                foreach (var (candidateToken, candidate) in entries)
                {
                    if (candidateToken == token) continue;
                    if (oldest == null || candidate.LastUsed < oldest.LastUsed ||
                        candidate.LastUsed == oldest.LastUsed && candidateToken < oldestToken)
                    {
                        oldest = candidate;
                        oldestToken = candidateToken;
                    }
                }
                if (oldest == null) break;
                entries.Remove(oldestToken);
                evicted.Add(oldestToken);
            }
            return evicted;
        }
    }

    /// <summary>Prefer the greatest request token covering the frame, even if renders completed out of
    /// order.</summary>
    public bool TryFind(SequenceCacheKey key, long frame, out long token)
    {
        lock (sync)
        {
            Entry? selected = null;
            long selectedToken = 0;
            foreach (var (candidateToken, candidate) in entries)
            {
                if (candidate.Key != key || frame < candidate.First || frame >= candidate.End) continue;
                // Tokens order requests. LastUsed tracks eviction priority and must never
                // let a recent cache hit displace a newer render of the same frame here.
                if (selected == null || candidateToken > selectedToken)
                {
                    selected = candidate;
                    selectedToken = candidateToken;
                }
            }
            if (selected == null)
            {
                token = 0;
                return false;
            }
            selected.LastUsed = NextClock();
            token = selectedToken;
            return true;
        }
    }

    /// <summary>Return discarded tokens so the owner can retire buffers for other revisions, sequences or
    /// sizes.</summary>
    public IReadOnlyList<long> RemoveStale(SequenceCacheKey key)
    {
        lock (sync)
        {
            List<long> stale = [];
            foreach (var (token, entry) in entries)
                if (entry.Key != key) stale.Add(token);
            foreach (long token in stale) entries.Remove(token);
            return stale;
        }
    }

    /// <summary>Forget all ranges without recycling tokens still held by in-flight work.</summary>
    public void Clear()
    {
        lock (sync) entries.Clear();
    }

    /// <summary>Advance the recency clock under the cache lock, independent of wall time.</summary>
    private long NextClock() => checked(++clock);
}
