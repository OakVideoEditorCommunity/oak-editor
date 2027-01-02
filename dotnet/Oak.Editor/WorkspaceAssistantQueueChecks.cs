using Avalonia.Controls;
using Avalonia.Interactivity;

internal sealed partial class Workspace
{
    /// <summary>Check that subsequent input survives an outstanding suggestion.</summary>
    private async Task VerifyPendingSuggestionQueue(ChatFixture fixture)
    {
        int before = fixture.Count;
        fixture.HoldNoTools = true;
        question.Text = "follow-up";
        await AskAssistant();
        if (fixture.Count != before || assistantQueuedPrompt != "follow-up" || suggestion.Children.Count != 3)
            throw new Exception("Queued prompt bypassed edit confirmation");
        question.Text = "remove this";
        await AskAssistant();
        Button QueueButton(int index, int action) =>
            (Button)((WrapPanel)assistantQueuedPrompts[index].Slot!.Children[1]).Children[action];
        QueueButton(1, 0).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (assistantQueuedPrompts[0].Text != "remove this") throw new Exception("Queue reorder failed");
        QueueButton(0, 3).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (assistantQueuedPrompt != "follow-up" || fixture.Count != before) throw new Exception("Queue removal failed");
        // A grant made after queueing belongs to the following manual send.
        shareMedia.IsChecked = true;
        ((Button)suggestion.Children[2]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        for (int i = 0; i < 100 && fixture.Count == before; i++) await Task.Delay(25);
        if (fixture.Count != before + 1 || assistantCancel == null || assistantQueuedPrompt != null ||
            shareMedia.IsChecked != true || suggestion.Children.Count != 0)
            throw new Exception("Queued prompt inherited a later grant or did not resume");
        StopAssistant();
        for (int i = 0; i < 100 && assistantCancel != null; i++) await Task.Delay(25);
        if (assistantCancel != null || answer.Text != Labels.AiStopped)
            throw new Exception("Queued follow-up did not stop");
        shareMedia.IsChecked = false;
        fixture.HoldNoTools = false;
        fixture.Count = before;
    }
}
