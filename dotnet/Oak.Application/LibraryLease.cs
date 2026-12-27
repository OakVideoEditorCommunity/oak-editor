namespace Oak.Application;

/// <summary>Coordinate Oak instances on this account. The database also
/// checks the journal revision atomically for writers outside this lock.</summary>
public static class LibraryLease
{
    /// <summary>Keep a lease alive while preparing a large checkout. Drain
    /// any in-flight heartbeat before handing control back to the editor.
    /// A failed heartbeat invalidates the checkout, even if reading succeeded.</summary>
    public static async Task<T> PrepareAsync<T>(Func<Task<T>> prepare, Func<Task> renew, TimeSpan interval)
    {
        using var timer = new PeriodicTimer(interval);
        // Await each lease renewal before accepting another timer tick.
        async Task Pulse()
        {
            while (await timer.WaitForNextTickAsync().ConfigureAwait(false))
                await renew().ConfigureAwait(false);
        }
        var heartbeat = Pulse();
        try { return await prepare().ConfigureAwait(false); }
        finally
        {
            timer.Dispose();
            await heartbeat.ConfigureAwait(false);
        }
    }

    /// <summary>Hold the returned stream for the lifetime of the project lock, keyed by library identity
    /// and project UUID.</summary>
    public static FileStream Acquire(string state, LibraryTarget target, string uuid)
    {
        var id = Guid.Parse(uuid);
        var (volume, file) = target.Identity;
        var directory = Path.Combine(state, "library-locks");
        Directory.CreateDirectory(directory);
        target.Verify();
        // Keep the zero-byte lock file. Unlinking on close could give a
        // second opener a different inode while another process holds it.
        return new FileStream(Path.Combine(directory, $"{volume:x}-{file:x}-{id:N}.lock"),
            FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }
}
