using System.Runtime.InteropServices;
namespace Quercus;

public sealed unsafe partial class EditorSession
{
    [LibraryImport("quercus_engine", EntryPoint = "quercus_project_edit_composition")]
    private static partial byte EditComposition(ProjectHandle project, byte* data, nuint length);
    public string EffectsSnapshot()
    {
        CheckAccess();
        int Get(byte* buffer, nuint length)
        {
            fixed (byte* key = "oakeffects_v1"u8)
                return Native.project_setting(project, key, (nuint)"oakeffects_v1"u8.Length, buffer, length);
        }
        lock (renderLock) return Get(null, 0) <= 0 ? "" : GraphText(Get);
    }
    public void SetEffectsSnapshot(string encoded)
    {
        CheckAccess();
        var bytes = Utf8.GetBytes(encoded + "\0");
        lock (renderLock)
        fixed (byte* data = bytes)
            if (EditComposition(project, data, (nuint)(bytes.Length - 1)) == 0)
                throw new InvalidOperationException("Composition change rejected");
    }
    public Task QueueComposition(string path, Func<Action> freeze, Task start, CancellationToken cancel)
    {
        CheckAccess();
        return exports.Enqueue(Path.GetFullPath(path), freeze, start, cancel);
    }
}
