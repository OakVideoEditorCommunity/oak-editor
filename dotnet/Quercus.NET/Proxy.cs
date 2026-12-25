using System.Text;

namespace Quercus;

public enum ProxyState { Missing, Generating, Ready, Failed }

public readonly record struct ProxyStatus(ProxyState State, bool Enabled, bool CanGenerate, string Path);

public sealed unsafe partial class EditorSession
{
    // Proxy completion is the only worker that re-enters the session. Serialize it
    // with exclusive audio edits, but never hold the gate while waiting on a task.
    private readonly object sessionGate = new();

    public ProxyStatus Proxy(ulong footage)
    {
        CheckAccess();
        RawProxyStatus status;
        if (Native.editor_proxy_status(session, footage, &status) == 0)
            throw new ArgumentException("Expected footage", nameof(footage));
        string path = "";
        if (status.has_proxy != 0)
        {
            int length = Native.editor_proxy_path(session, footage, null, 0);
            if (length < 0) throw new InvalidDataException("Missing proxy path");
            byte[] bytes = new byte[checked(length + 1)];
            fixed (byte* p = bytes)
                if (Native.editor_proxy_path(session, footage, p, (nuint)bytes.Length) != length)
                    throw new InvalidDataException("Proxy path changed");
            path = Utf8.GetString(bytes, 0, length);
        }
        return new((ProxyState)status.state, status.enabled != 0, status.can_generate != 0, path);
    }

    public void EnableProxy(ulong footage, bool enabled)
    {
        if (Proxy(footage).State != ProxyState.Ready) throw new InvalidOperationException("Proxy not ready");
        RunEdit(EditOperation.SetProxyEnabled, new() { a = footage, enabled = enabled ? (byte)1 : (byte)0 }, "");
    }

    public Task<bool> GenerateProxyAsync(ulong footage, string cache, CancellationToken cancel = default)
    {
        CheckAccess();
        cancel.ThrowIfCancellationRequested();
        var status = Proxy(footage);
        if (!status.CanGenerate || status.State == ProxyState.Ready)
            throw new InvalidOperationException("Cannot start proxy in current state");
        var path = Utf8.GetBytes(Directory.CreateDirectory(Path.Combine(Path.GetFullPath(cache), Guid.NewGuid().ToString("N"))).FullName);
        Span<byte> error = stackalloc byte[1024];
        error.Clear();
        ulong task;
        fixed (byte* p = path, e = error)
            task = Native.editor_proxy_generate(session, footage, p, (nuint)path.Length, e, (nuint)error.Length);
        if (task == 0)
        {
            int n = error.IndexOf((byte)0);
            throw new IOException(Encoding.UTF8.GetString(n < 0 ? error : error[..n]));
        }
        // The worker owns a separate reference. Never pass the cancellation token
        // to Task.Run: even an immediately cancelled job must be joined and released.
        Native.editor_add_ref(session);
        var reference = new SessionHandle(session.DangerousGetHandle());
        return Task.Run(() =>
        {
            try
            {
                using var registration = cancel.Register(() => Native.task_cancel(task));
                bool success = Native.task_wait(task) != 0;
                lock (sessionGate)
                    if (Native.editor_proxy_complete(reference, footage, task, success ? (byte)1 : (byte)0) == 0)
                        throw new InvalidOperationException("Stale proxy task");
                if (!success)
                {
                    cancel.ThrowIfCancellationRequested();
                    Span<byte> message = stackalloc byte[1024];
                    fixed (byte* p = message)
                    {
                        int n = Native.task_error(task, p, (nuint)message.Length);
                        throw new IOException(n <= 0 ? "Transcode failed" :
                            Encoding.UTF8.GetString(message[..Math.Min(n, message.Length - 1)]));
                    }
                }
                return true;
            }
            finally
            {
                Native.task_release(task);
                lock (sessionGate) reference.Dispose();
            }
        });
    }
}
