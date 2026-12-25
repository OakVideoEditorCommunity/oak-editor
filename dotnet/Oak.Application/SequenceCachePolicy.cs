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

    public SequenceCachePolicy(int capacity = DefaultCapacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        this.capacity = capacity;
    }

    public int Capacity => capacity;
    public int Count { get { lock (sync) return entries.Count; } }

    public long Begin()
    {
        lock (sync) return checked(++nextToken);
    }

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

    public bool TryFind(SequenceCacheKey key, long frame, out long token)
    {
        lock (sync)
        {
            Entry? selected = null;
            long selectedToken = 0;
            foreach (var (candidateToken, candidate) in entries)
            {
                if (candidate.Key != key || frame < candidate.First || frame >= candidate.End) continue;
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

    public void Clear()
    {
        lock (sync) entries.Clear();
    }

    private long NextClock() => checked(++clock);
}
