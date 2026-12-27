namespace Oak.Application;

/// <summary>One UI gesture. While a render owns the project, keep only the latest
/// requested value. All entry points and continuations run on the UI thread.</summary>
public sealed class ParameterPreview(Func<Task> pending, Action<string> preview)
{
    private bool waiting, closed;
    private string? latest;

    /// <summary>Replace any unrendered value and start a drain only if none is running.</summary>
    public void Update(string value)
    {
        if (closed) return;
        latest = value;
        if (!waiting) _ = Drain();
    }

    /// <summary>Serialize preview work while allowing a newer input to supersede intermediate
    /// values.</summary>
    private async Task Drain()
    {
        waiting = true;
        try
        {
            while (!closed && latest != null)
            {
                var render = pending();
                if (!render.IsCompleted)
                {
                    // Viewer reports failures. Cancellation or replacement can
                    // install another render before this continuation runs.
                    await render.ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext |
                        ConfigureAwaitOptions.SuppressThrowing);
                    continue;
                }
                var value = latest;
                latest = null;
                preview(value);
            }
        }
        finally { waiting = false; }
    }

    /// <summary>Detach the queued value for synchronous commit, or discard on cancel.</summary>
    public string? Close(bool commit)
    {
        closed = true;
        var value = latest;
        latest = null;
        return commit ? value : null;
    }
}
