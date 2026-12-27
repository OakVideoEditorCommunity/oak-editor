using Oak.Application;
using Xunit;

public sealed class SequenceCachePolicyTests
{
    private static readonly SequenceCacheKey Key = new(7, 11, 1920, 1080);

    /// <summary>Keep separate cached spans available together.</summary>
    [Fact]
    public void DisjointIntervalsCoexist()
    {
        var policy = new SequenceCachePolicy();
        long first = policy.Begin();
        long second = policy.Begin();

        policy.Publish(Key, 0, 10, first);
        policy.Publish(Key, 20, 30, second);

        Assert.True(policy.TryFind(Key, 5, out long firstHit));
        Assert.Equal(first, firstHit);
        Assert.True(policy.TryFind(Key, 25, out long secondHit));
        Assert.Equal(second, secondHit);
        Assert.False(policy.TryFind(Key, 15, out _));
        Assert.Equal(2, policy.Count);
    }

    /// <summary>Protect published spans until replacement work finishes.</summary>
    [Fact]
    public void UnpublishedWorkKeepsExistingIntervals()
    {
        var policy = new SequenceCachePolicy();
        long existing = policy.Begin();
        policy.Publish(Key, 10, 20, existing);

        long cancelledOrFailed = policy.Begin();

        Assert.True(policy.TryFind(Key, 15, out long hit));
        Assert.Equal(existing, hit);
        Assert.NotEqual(existing, cancelledOrFailed);
        Assert.Equal(1, policy.Count);
    }

    /// <summary>Resolve overlap by submission order even when completion races.</summary>
    [Fact]
    public void OverlapUsesLatestStartedIntervalRegardlessOfCompletionOrder()
    {
        var policy = new SequenceCachePolicy();
        long older = policy.Begin();
        long newer = policy.Begin();

        policy.Publish(Key, 4, 8, newer);
        policy.Publish(Key, 0, 10, older);

        Assert.True(policy.TryFind(Key, 5, out long overlap));
        Assert.Equal(newer, overlap);
        Assert.True(policy.TryFind(Key, 1, out long oldOnly));
        Assert.Equal(older, oldOnly);
    }

    /// <summary>Discard intervals belonging to another render identity.</summary>
    [Theory]
    [InlineData("sequence")]
    [InlineData("revision")]
    [InlineData("width")]
    [InlineData("height")]
    public void DifferentIdentityNeverMatchesAndIsInvalidated(string difference)
    {
        var policy = new SequenceCachePolicy();
        long stale = policy.Begin();
        policy.Publish(Key, 0, 10, stale);
        var changed = difference switch
        {
            "sequence" => Key with { Sequence = Key.Sequence + 1 },
            "revision" => Key with { Revision = Key.Revision + 1 },
            "width" => Key with { Width = Key.Width / 2 },
            "height" => Key with { Height = Key.Height / 2 },
            _ => throw new ArgumentOutOfRangeException(nameof(difference))
        };

        Assert.False(policy.TryFind(changed, 5, out _));
        Assert.Equal(new[] { stale }, policy.RemoveStale(changed));
        Assert.Equal(0, policy.Count);
        Assert.False(policy.TryFind(Key, 5, out _));
    }

    /// <summary>Retain recently accessed intervals under pressure.</summary>
    [Fact]
    public void CapacityEvictsLeastRecentlyUsedInterval()
    {
        var policy = new SequenceCachePolicy(2);
        long first = policy.Begin();
        long second = policy.Begin();
        long third = policy.Begin();
        policy.Publish(Key, 0, 1, first);
        policy.Publish(Key, 1, 2, second);
        Assert.True(policy.TryFind(Key, 0, out _));

        Assert.Equal(new[] { second }, policy.Publish(Key, 2, 3, third));

        Assert.Equal(2, policy.Count);
        Assert.True(policy.TryFind(Key, 0, out long retained));
        Assert.Equal(first, retained);
        Assert.False(policy.TryFind(Key, 1, out _));
        Assert.True(policy.TryFind(Key, 2, out long added));
        Assert.Equal(third, added);
    }

    /// <summary>Enforce the default interval budget.</summary>
    [Fact]
    public void DefaultCapacityIsFixedAndEnforced()
    {
        var policy = new SequenceCachePolicy();
        for (int i = 0; i < SequenceCachePolicy.DefaultCapacity; i++)
            policy.Publish(Key, i, i + 1, policy.Begin());
        long overflow = policy.Begin();

        var evicted = policy.Publish(Key, 100, 101, overflow);

        Assert.Single(evicted);
        Assert.Equal(SequenceCachePolicy.DefaultCapacity, policy.Count);
        Assert.True(policy.TryFind(Key, 100, out long hit));
        Assert.Equal(overflow, hit);
    }

    /// <summary>Invalidate in-flight tokens across a cache reset.</summary>
    [Fact]
    public void ClearInvalidatesEveryIntervalWithoutReusingTokens()
    {
        var policy = new SequenceCachePolicy();
        long first = policy.Begin();
        policy.Publish(Key, 0, 10, first);

        policy.Clear();
        long next = policy.Begin();

        Assert.Equal(0, policy.Count);
        Assert.False(policy.TryFind(Key, 5, out _));
        Assert.True(next > first);
    }
}
