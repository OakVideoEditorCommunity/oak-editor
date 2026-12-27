using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using Oak.Application;
using Quercus;

internal sealed partial class Workspace
{
    /// <summary>Exercise placement and trimming of still images.</summary>
    internal async Task VerifyStillTimeline()
    {
        Console.WriteLine($"UI_LANG={System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName}");
        Begin(EditorSession.Create());
        width.Text = "64";
        height.Text = "32";
        Create();
        FileAction(Operation.Import, Environment.GetEnvironmentVariable("OAK_STILL_FIXTURE")!);
        left.Select(1);
        UpdateLayout();
        var sources = binSources.ToArray();
        var prior = ActiveSequence;
        CloseSequence();
        UpdateLayout();
        if (!timeline.EmptyDrop.IsEffectivelyVisible || timeline.MatchSource.IsChecked != true)
            throw new Exception("Empty timeline is not ready for a matching drop");
        var dragData = new DataTransfer();
        dragData.Add(DataTransferItem.Create(MediaFormat, new MediaDrag(this, document, sources)));
        foreach (var routed in new[] { DragDrop.DragOverEvent, DragDrop.DropEvent })
        {
            var drag = new DragEventArgs(routed, dragData, timeline.EmptyDrop, default, KeyModifiers.None)
                { DragEffects = DragDropEffects.Copy };
            timeline.EmptyDrop.RaiseEvent(drag);
            if (!drag.Handled || drag.DragEffects != DragDropEffects.Copy) throw new Exception("Rejected drop");
        }
        if (selected is not { } drop || drop.Id == prior.Id || drop.Width != sources[0].Width ||
            !drop.FrameRate.Equals(sources[0].Rate) || document.Length(drop.Id).Numerator == 0)
            throw new Exception("Missing matched sequence: " + status.Text);

        using var mouse = new Pointer(73, PointerType.Mouse, true);
        var lanes = timeline.DropSurface;
        // Simulate changing the still duration.
        void Trim(bool head, double pixels)
        {
            UpdateLayout();
            var button = lanes.Children.OfType<Button>().Single(timeline.IsClipButton);
            var start = button.TranslatePoint(new Point(head ? 2 : button.Width - 2, 15), this)!.Value;
            var end = start + new Vector(pixels, 0);
            button.RaiseEvent(new PointerPressedEventArgs(button, mouse, this, start, 0,
                new(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None, 1));
            lanes.RaiseEvent(new PointerEventArgs(PointerMovedEvent, lanes, mouse, this, end, 1,
                new(RawInputModifiers.LeftMouseButton, PointerUpdateKind.Other), KeyModifiers.None));
            lanes.RaiseEvent(new PointerReleasedEventArgs(lanes, mouse, this, end, 2,
                new(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), KeyModifiers.None, MouseButton.Left));
        }
        // Locate a trim edge on the clip control.
        long Edge(bool head)
        {
            var clip = document.Tracks(drop.Id).SelectMany(t => t.Blocks).Single(b => b.IsClip);
            return FrameTime.Count(head ? clip.Start : clip.End, drop.FrameRate);
        }
        if (Edge(false) != 125) throw new Exception("Unexpected still duration");
        Trim(false, 96);
        if (Edge(false) <= 125) throw new Exception("Cannot extend still: " + status.Text);
        Trim(true, 96);
        if (Edge(true) <= 0) throw new Exception("Cannot trim still head");
        Trim(true, -96);
        if (Edge(true) != 0) throw new Exception("Cannot restore still head");
        foreach (int frame in new[] { 126, 1 })
        {
            sequenceViewer.Seek(frame);
            await sequenceViewer.Pending;
            for (int i = 0; i < 100 && !sequenceViewer.Presented; i++)
            {
                await Task.Delay(40);
                sequenceViewer.RequestFeedback();
            }
            if (!sequenceViewer.Presented) throw new Exception("No still preview");
        }
        Console.WriteLine("STILL_TIMELINE_OK");
    }
}
