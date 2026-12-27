using Oak.Application;
using Xunit;

public sealed class LibraryLeaseTests
{
    /// <summary>Stop pending renewals before returning a checkout.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SlowCheckoutDrainsHeartbeatBeforeReturning(bool fail)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var checkout = LibraryLease.PrepareAsync(async () => { await started.Task; return 42; }, async () =>
        {
            started.TrySetResult();
            await finish.Task;
            if (fail) throw new IOException("expired");
        }, TimeSpan.FromMilliseconds(5));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(checkout.IsCompleted);
        finish.SetResult();
        if (fail) await Assert.ThrowsAsync<IOException>(() => checkout);
        else Assert.Equal(42, await checkout);
    }

    /// <summary>Bind ownership to the library and canonical project identity.</summary>
    [Fact]
    public void WriterLeaseFollowsFileAndNormalizedProjectId()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var root = directory.FullName;
            string file = Path.Combine(root, "library.db");
            File.WriteAllText(file, "source");
            using var target = new LibraryTarget(file);
            var uuid = Guid.NewGuid();
            using (var first = LibraryLease.Acquire(root, target, uuid.ToString("B")))
            {
                using var other = LibraryLease.Acquire(root, target, Guid.NewGuid().ToString());
                Assert.Throws<IOException>(() => LibraryLease.Acquire(root, target, uuid.ToString("D")));
            }
            using (LibraryLease.Acquire(root, target, uuid.ToString("N"))) { }
            File.Move(file, file + ".bak");
            File.WriteAllText(file, "replacement");
            Assert.Throws<IOException>(() => LibraryLease.Acquire(root, target, uuid.ToString()));
            Assert.Equal("replacement", File.ReadAllText(file));
        }
        finally { directory.Delete(true); }
    }
}
