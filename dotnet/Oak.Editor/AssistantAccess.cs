using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Oak.Application;

internal sealed partial class Workspace
{
    private enum AssistantAccessChoice { Denied, Once, Always }

    /// <summary>Identify the service whose access choices are currently displayed.</summary>
    private static AssistantGrants AssistantAccessScope(AssistantGrants requested)
    {
        if (requested.HasFlag(AssistantGrants.Suggest)) requested |= AssistantGrants.Project;
        if (requested.HasFlag(AssistantGrants.Autonomous))
            requested |= AssistantGrants.Project | AssistantGrants.Media | AssistantGrants.Nodes | AssistantGrants.AnyFrame;
        return requested;
    }

    /// <summary>Resolve the short label for one context permission.</summary>
    private static string AssistantAccessLabel(AssistantGrants grant) => grant switch
    {
        AssistantGrants.Project => Labels.Translate("ui.AssistantAccess.read_project_tracks_clips_and_markers", "Read project, tracks, clips and markers"),
        AssistantGrants.Media => Labels.Translate("ui.AssistantAccess.read_the_media_list_and_full", "Read the media list and full paths"),
        AssistantGrants.Nodes => Labels.Translate("ui.AssistantAccess.read_built_in_node_and_openfx", "Read built-in node and OpenFX plugin lists"),
        AssistantGrants.Suggest => Labels.Translate("ui.AssistantAccess.create_edit_proposals_that_require_your", "Create edit proposals that require your confirmation"),
        AssistantGrants.Frame => Labels.Translate("ui.AssistantAccess.read_the_current_frame_at_the", "Read the current frame at the playhead"),
        AssistantGrants.AnyFrame => Labels.Translate("ui.AssistantAccess.read_any_media_or_sequence_frame", "Read any media or sequence frame"),
        AssistantGrants.Shots => Labels.Translate("ui.AssistantAccess.read_sequence_shot_samples", "Read sequence shot samples"),
        AssistantGrants.Autonomous => Labels.Translate("ui.AssistantAccess.edit_the_current_sequence_autonomously_undoable", "Edit the current sequence autonomously (undoable)"),
        AssistantGrants.Speech => Labels.Translate("ui.AssistantAccess.search_transcripts_and_silence_across_media", "Search transcripts and silence across media and sequences"),
        _ => grant.ToString()
    };

    /// <summary>Describe the resource being requested in the approval prompt.</summary>
    private static string AssistantAccessPromptName(AssistantGrants grant) => grant switch
    {
        AssistantGrants.Project => "project",
        AssistantGrants.Media => "media",
        AssistantGrants.Nodes => "nodes",
        AssistantGrants.Suggest => "edit suggestions",
        AssistantGrants.Frame => "current frame",
        AssistantGrants.AnyFrame => "arbitrary frames",
        AssistantGrants.Shots => "shot samples",
        AssistantGrants.Autonomous => "autonomous editing",
        AssistantGrants.Speech => "speech and silence",
        _ => grant.ToString()
    };

    /// <summary>Expand requested access into the individual choices presented to the user.</summary>
    private static AssistantGrants[] AssistantAccessFlags(AssistantGrants grants) =>
        new[] { AssistantGrants.Project, AssistantGrants.Media, AssistantGrants.Nodes, AssistantGrants.Suggest,
            AssistantGrants.Frame, AssistantGrants.AnyFrame, AssistantGrants.Shots,
            AssistantGrants.Autonomous, AssistantGrants.Speech }
        .Where(grant => grants.HasFlag(grant)).ToArray();

    /// <summary>Persist the approved access against the selected service.</summary>
    private void RememberAssistantAccess(AssistantGrants requested)
    {
        // A cancelled run must not persist grants, especially after an endpoint change.
        if (assistantCancel is { IsCancellationRequested: true }) return;
        requested = AssistantAccessScope(requested);
        bool wasLoading = loadingGrants;
        loadingGrants = true;
        try
        {
            if (requested.HasFlag(AssistantGrants.Autonomous)) autoEdit.IsChecked = true;
            else
            {
                if (requested.HasFlag(AssistantGrants.Project)) shareProject.IsChecked = true;
                if (requested.HasFlag(AssistantGrants.Media)) shareMedia.IsChecked = true;
                if (requested.HasFlag(AssistantGrants.Nodes)) shareNodes.IsChecked = true;
                if (requested.HasFlag(AssistantGrants.Frame)) shareFrame.IsChecked = true;
                if (requested.HasFlag(AssistantGrants.AnyFrame)) shareAnyFrame.IsChecked = true;
                if (requested.HasFlag(AssistantGrants.Shots)) shareShots.IsChecked = true;
            }
            if (requested.HasFlag(AssistantGrants.Suggest))
            {
                shareProject.IsChecked = true;
                allowEdit.IsChecked = true;
            }
            if (requested.HasFlag(AssistantGrants.Speech)) shareSpeech.IsChecked = true;
        }
        finally { loadingGrants = wasLoading; }
        SaveGrants();
    }

    /// <summary>Build one prompt covering the requested resources.</summary>
    private static string AssistantAccessPrompt(string prompt, AssistantGrants grants, IReadOnlyList<string> steps)
    {
        string granted = string.Join(", ", AssistantAccessFlags(grants).Select(AssistantAccessPromptName));
        string note = "\n\n[Oak UI permission update: The user granted these permissions for this turn: " + granted +
            ". Use the currently available tools and do not request these permissions again.";
        if (steps.Count != 0)
            note += " Already completed edit steps; do not repeat or undo them: " +
                string.Join(" -> ", steps.TakeLast(12)) + ". Read the current timeline before any further edit.";
        note += "]";
        const int limit = 8192;
        if (note.Length >= limit) note = note[..(limit - 1)] + "]";
        return prompt.Length + note.Length <= limit ? prompt + note : prompt[..(limit - note.Length)] + note;
    }

    /// <summary>Return the user’s decision for this request or a remembered grant.</summary>
    private async Task<AssistantAccessChoice> ConfirmAssistantAccess(AssistantGrants requested, CancellationToken token)
    {
        if (windowClosed || token.IsCancellationRequested) return AssistantAccessChoice.Denied;
        if (YoloEnabled) return AssistantAccessChoice.Once;
        var once = new Button
        {
            Content = Labels.Translate("ui.AssistantAccess.allow_once", "Allow once"), Tag = "access-once", IsDefault = true
        };
        var always = new Button
        {
            Content = Labels.Translate("ui.AssistantAccess.always_allow", "Always allow"), Tag = "access-always"
        };
        var deny = new Button
        {
            Content = Labels.Translate("ui.AssistantAccess.deny", "Deny"), Tag = "access-deny", IsCancel = true
        };
        AutomationProperties.SetName(once, once.Content as string ?? "");
        AutomationProperties.SetName(always, always.Content as string ?? "");
        AutomationProperties.SetName(deny, deny.Content as string ?? "");
        var body = new StackPanel { Margin = new Thickness(16), Spacing = 10 };
        body.Children.Add(new TextBlock
        {
            Text = Labels.Translate("ui.AssistantAccess.oak_ai_requests_the_following_access", "Oak AI requests the following access:"),
            TextWrapping = TextWrapping.Wrap
        });
        foreach (var grant in AssistantAccessFlags(requested))
            body.Children.Add(new TextBlock
            {
                Text = "• " + AssistantAccessLabel(grant), TextWrapping = TextWrapping.Wrap
            });
        if (requested.HasFlag(AssistantGrants.Suggest))
            body.Children.Add(new TextBlock
            {
                Text = Labels.Translate("ui.AssistantAccess.edit_suggestions_also_require_project_read", "Edit suggestions also require project read access; proposed changes still require your confirmation."),
                TextWrapping = TextWrapping.Wrap
            });
        body.Children.Add(new TextBlock
        {
            Text = Labels.Translate("ui.AssistantAccess.allow_once_applies_to_this_question", "Allow once applies to this question. Always allow is saved for this endpoint and can be revoked in AI context options."),
            TextWrapping = TextWrapping.Wrap, Foreground = assistantMutedBrush
        });
        body.Children.Add(Row(once, always, deny));
        var dialog = new Oak.Views.AssistantAccessView { DataContext = new Oak.Views.DialogHeading(Labels.Translate("ui.AssistantAccess.ai_access_request", "AI access request")), Tag = "assistant-access", MaxHeight = Math.Max(360, Bounds.Height - 40), Background = Panels.Surface };
        dialog.Scroller.Content = body;
        once.Click += (_, _) => dialog.Close(AssistantAccessChoice.Once);
        always.Click += (_, _) => dialog.Close(AssistantAccessChoice.Always);
        deny.Click += (_, _) => dialog.Close(AssistantAccessChoice.Denied);
        using var registration = token.Register(() => Dispatcher.UIThread.Post(() =>
        {
            if (dialog.IsVisible) dialog.Close(AssistantAccessChoice.Denied);
        }));
        return await dialog.ShowDialog<AssistantAccessChoice>(this);
    }

    /// <summary>
    /// Cancels active or queued runs, turns off YOLO and closes pending consent
    /// prompts when the AI endpoint changes, so stale work cannot persist grants
    /// for the new service.
    /// </summary>
    private void ResetAssistantEndpointState()
    {
        CancelAssistantForReset();
        yoloEnabled = false;
        SetAssistantYoloChecked(false);
        foreach (var dialog in OwnedWindows
            .Where(window => Equals(window.Tag, "assistant-yolo-warning") || Equals(window.Tag, "assistant-access"))
            .ToArray())
            dialog.Close();
    }
}
