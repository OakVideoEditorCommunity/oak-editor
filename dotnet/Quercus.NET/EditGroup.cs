namespace Quercus;

public sealed unsafe partial class EditorSession
{
    private bool editGroupOpen;

    public void BeginEditGroup(string label)
    {
        CheckAccess();
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        byte[] bytes = Utf8.GetBytes(label);
        fixed (byte* p = bytes)
            if (Native.undo_group_begin(p, (nuint)bytes.Length) == 0)
                throw new InvalidOperationException("Cannot start an undo group");
        editGroupOpen = true;
    }

    public void FinishEditGroup(bool commit)
    {
        CheckAccess();
        if ((commit ? Native.undo_group_end() : Native.undo_group_abort()) == 0)
            throw new InvalidOperationException("Cannot close undo group");
        editGroupOpen = false;
    }
}
