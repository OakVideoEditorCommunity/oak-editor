namespace Oak.Application;

/// <summary>Run cleanup on the owning thread only. A failed disposal is never retried implicitly.</summary>
public sealed class ClientShutdown
{
    private bool started;
    private bool success;

    public bool Stop(params Action[] steps)
    {
        if (started) return success;
        started = true;
        bool completed = true;
        foreach (var step in steps)
        {
            try { step(); }
            catch (Exception error)
            {
                completed = false;
                Console.Error.WriteLine(error.Message);
            }
        }
        return success = completed;
    }
}
