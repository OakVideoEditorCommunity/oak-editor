using Quercus;
using Avalonia.VisualTree;
using Avalonia.Input;
using Oak.Application;

internal sealed partial class Viewer
{
    private sealed record EyedropperFrame(Picture Displayed, Picture Cpu);
    private EyedropperFrame? eyedropperPrepared, eyedropperActive;
    private int eyedropperGeneration;
    private Cursor? eyedropperCursor, cursorBeforeEyedropper;

    internal int EyedropperSnapshots { get; private set; }
    internal bool CanPrepareEyedropper => plane.IsEffectivelyVisible && hasVideo && document != null && Id.HasValue;

    /// <summary>Obtain CPU pixels for sampling unless a later request supersedes this one.</summary>
    internal async Task<bool> PrepareEyedropper(CancellationToken cancel)
    {
        EndEyedropper();
        int generation = eyedropperGeneration;
        // A paused frame can still be queued for presentation. Wait for its
        // actual tag before mapping pointer coordinates into the picture.
        await Pending.WaitAsync(cancel);
        for (int i = 0; i < 60 && CanPrepareEyedropper && !Displayed; i++)
        {
            if (generation != eyedropperGeneration) return false;
            RequestFeedback();
            await Task.Delay(16, cancel);
        }
        if (!CanPrepareEyedropper || !Displayed || Volatile.Read(ref shown) is not { } displayed ||
            document is not { } project || Id is not ulong id) return false;
        long frame = position, targetTag = displayed.Tag;
        Rational fps = rate;
        int w = width, h = height;
        var time = new Rational(checked(frame * fps.Denominator), fps.Numerator);
        var cpu = displayed;
        if (displayed.Frame.External != null)
        {
            var preview = await Preview(project, id, time, cancel, null);
            cpu = new Picture(targetTag, PreviewSurface.Exact(preview, w, h));
        }
        cancel.ThrowIfCancellationRequested();
        if (generation != eyedropperGeneration || document != project || Id != id ||
            position != frame || displayed.Tag != tag || !ReferenceEquals(displayed, Volatile.Read(ref shown)) ||
            !Displayed || !plane.IsEffectivelyVisible) return false;
        eyedropperPrepared = new(displayed, cpu);
        EyedropperSnapshots++;
        return true;
    }

    /// <summary>Enter color sampling mode for the displayed frame.</summary>
    internal bool BeginEyedropper()
    {
        var prepared = eyedropperPrepared;
        EndEyedropper();
        if (prepared == null || !plane.IsEffectivelyVisible || !Displayed ||
            !ReferenceEquals(prepared.Displayed, Volatile.Read(ref shown))) return false;
        eyedropperActive = prepared;
        cursorBeforeEyedropper = Cursor;
        eyedropperCursor = new Cursor(StandardCursorType.Cross);
        Cursor = eyedropperCursor;
        return true;
    }

    /// <summary>Map the pointer into the image before reading color.</summary>
    internal bool TryEyedropperColor(PointerEventArgs e, out RgbaColor color)
    {
        color = default;
        if (eyedropperActive is not { } active || !plane.IsEffectivelyVisible ||
            !ReferenceEquals(active.Displayed, Volatile.Read(ref shown)) ||
            e.Source is not Avalonia.Visual origin ||
            (origin != this && !origin.GetVisualAncestors().Contains(this))) return false;
        var point = e.GetPosition(plane);
        var frame = active.Cpu.Frame;
        if (!EyedropperColorMath.TryPixel(point.X, point.Y, plane.Bounds.Width, plane.Bounds.Height,
                frame.Width, frame.Height, out int column, out int row)) return false;
        color = EyedropperColorMath.ColorAt(frame, column, row);
        return true;
    }

    /// <summary>Cancel outstanding preparation and restore normal viewer input.</summary>
    internal void EndEyedropper()
    {
        eyedropperGeneration++;
        eyedropperPrepared = null;
        eyedropperActive = null;
        if (eyedropperCursor == null) return;
        Cursor = cursorBeforeEyedropper;
        cursorBeforeEyedropper = null;
        eyedropperCursor.Dispose();
        eyedropperCursor = null;
    }
}
