using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Quercus;

internal sealed partial class Workspace
{
    /// <summary>Verify title motion selection and resulting edits.</summary>
    private void VerifyTitleMotion(ulong sequence, ulong clip)
    {
        long initial = EditHistory.Position;
        var text = document.Title(document.Graph(sequence, clip));
        int tracks = document.ReadCaptions(sequence).Tracks.Count;
        // Locate the motion picker.
        ComboBox Picker(Control owner) => owner.GetVisualDescendants().OfType<ComboBox>()
            .Single(c => Equals(c.Tag, TitleMotionInput));
        // Check the expected title animation.
        void Check(CaptionMotion expected)
        {
            UpdateLayout();
            var view = document.Graph(sequence, clip);
            if (document.Title(view) != text || document.ReadCaptions(sequence).Tracks.Count != tracks ||
                Picker(effectStack).SelectedIndex != (int)expected || Picker(nodeCanvas).SelectedIndex != (int)expected ||
                document.Parameters(view, text!.Value.Node).Single(f => f.Id == TitleMotionInput).Value != ((int)expected).ToString())
                throw new Exception($"Text clip motion {expected}: {status.Text}");
        }
        Check(CaptionMotion.Still);
        if (captionButtons.Any(b => !b.IsEnabled) || !effectStack.GetVisualDescendants().OfType<TextBox>()
            .Any(t => Equals(t.Tag, "caption_duration_in"))) throw new Exception("Missing title animation controls");
        var fade = captionButtons.Single(b => Equals(b.Tag, CaptionMotion.Fade));
        ClickEffectItem(fade);
        UpdateLayout();
        CheckEffectSelected(fade, true);
        Check(CaptionMotion.Still);
        DoubleClickEffectItem(fade);
        UpdateLayout();
        CheckEffectSelected(fade, true);
        Check(CaptionMotion.Fade);
        var drag = new DataTransfer();
        drag.Add(DataTransferItem.Create(EffectFormat, new EffectDrag(this, () => ApplyMotion(CaptionMotion.Slide), true)));
        if (HandleEffect(drag, true, true) || !HandleEffect(drag, false, false) || EditHistory.Position != initial + 1 ||
            !HandleEffect(drag, false, true)) throw new Exception("Title effect drop target");
        Check(CaptionMotion.Slide);
        Picker(nodeCanvas).SelectedIndex = (int)CaptionMotion.Highlight;
        Check(CaptionMotion.Highlight);
        Picker(effectStack).SelectedIndex = (int)CaptionMotion.Reveal;
        Check(CaptionMotion.Reveal);
        if (EditHistory.Position != initial + 4) throw new Exception("Title motion undo granularity");
        foreach (var prior in new[] { CaptionMotion.Highlight, CaptionMotion.Slide, CaptionMotion.Fade, CaptionMotion.Still })
        {
            undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(prior);
        }
        Console.WriteLine("TITLE_MOTION_OK");
    }
}
