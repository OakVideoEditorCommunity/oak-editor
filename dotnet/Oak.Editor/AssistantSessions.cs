using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Oak.Application;

internal sealed partial class Workspace
{
    private AssistantThread? activeChat;
    private (string Project, string Endpoint) chatScope;
    private Button chatHistory = null!;

    private (string Project, string Endpoint) ChatScope() =>
        (HasWriterLease && targetLibrary != null ? $"library:{targetLibrary.Path}\n{liveRevision.Uuid}" :
            (document?.SavedPath ?? openedOve) is string path ? "file:" + Path.GetFullPath(path) : "session:" + document?.Id,
            assistantDisplayedEndpoint ?? "");

    private static AssistantHistory ChatStore((string Project, string Endpoint) scope) =>
        new(Path.Combine(WorkspaceState, "assistant-history"), scope.Project, scope.Endpoint);

    private static string CallLabel(string name) => name switch
    {
        "history" => Labels.Translate("ui.AssistantSessions.project_undo_history", "Project undo history"),
        "generate_image" => Labels.Translate("ui.AssistantGeneration.generate_image", "Generate image"),
        "generate_video" => Labels.Translate("ui.AssistantGeneration.generate_video", "Generate video"),
        "timeline_get" => Labels.Translate("ui.AssistantSessions.read_timeline", "Read timeline"),
        "media_list" => Labels.Translate("ui.AssistantSessions.list_media", "List media"),
        "transcribe_media" => Labels.Translate("ui.AssistantSessions.transcribe_media", "Transcribe media"),
        "transcribe_sequence" => Labels.Translate("ui.AssistantSessions.transcribe_sequence", "Transcribe sequence"),
        "get_transcript" => Labels.Translate("ui.AssistantSessions.read_transcript", "Read transcript"),
        "search_transcripts" => Labels.Translate("ui.AssistantSessions.search_transcripts", "Search transcripts"),
        "detect_silence" => Labels.Translate("ui.AssistantSessions.detect_silence", "Detect silence"),
        "preview_frame" => Labels.Translate("ui.AssistantSessions.preview_frame", "Preview frame"),
        "effect_types" => Labels.Translate("ui.AssistantSessions.list_effects", "List effects"),
        "project_info" => Labels.Translate("ui.AssistantSessions.read_project", "Read project"),
        _ => EditLabel(name)
    };

    private static string CallLine(string entry)
    {
        string name = entry.TrimStart('!', '?');
        string label = CallLabel(name);
        string state = entry.StartsWith('!') ? Labels.Translate("ui.AssistantSessions.incomplete", "Incomplete") :
            entry.StartsWith('?') ? Labels.Translate("ui.AssistantSessions.running", "Running") : "✓";
        return $"{state}  {label}" + (label == name ? "" : $"   {name}");
    }

    private static Expander ToolLog(IReadOnlyList<string> calls) => new()
    {
        Tag = "assistant-tool-log", IsVisible = calls.Count > 0,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        Header = Labels.Format("ui.AssistantSessions.tools_0", "Tools · {0}", calls.Count),
        Content = new TextBlock { Text = string.Join("\n", calls.Select(CallLine)),
            TextWrapping = TextWrapping.Wrap, FontSize = 11, Foreground = assistantMutedBrush }
    };

    private Task restoringChat = Task.CompletedTask;
    private (string Project, string Endpoint)? newChatScope;

    private void ResumeLastChat()
    {
        RefreshGenerationDestination();
        restoringChat = RestoreLatestAsync();
    }

    private async Task RestoreLatestAsync()
    {
        if (assistantPanel == null || assistantDisplayedEndpoint == null || document == null ||
            assistantCancel != null || windowClosed) return;
        try
        {
            var scope = ChatScope();
            if (activeChat != null && chatScope != scope) ClearAssistantChat();
            if (activeChat != null || conversation.Children.Count != 0 || newChatScope == scope) return;
            long generation = assistantRunGeneration;
            var latest = await Task.Run(() => ChatStore(scope).List().FirstOrDefault());
            if (latest != null && !windowClosed && assistantRunGeneration == generation &&
                assistantCancel == null && scope == ChatScope() && conversation.Children.Count == 0)
                RestoreChat(latest);
        }
        catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        { }
    }

    private void RestoreChat(AssistantThread thread)
    {
        ClearAssistantChat();
        activeChat = thread;
        chatScope = ChatScope();
        foreach (var turn in thread.Turns)
        {
            // Queued lines are stored as one double-newline-joined prompt but
            // keep their separate bubbles when the chat is restored.
            foreach (var line in turn.PromptParts ?? [turn.Prompt])
                conversation.Children.Add(AssistantBubble(true, AssistantMessageText(line)));
            answer = AssistantMessageText(turn.Pending == null ? turn.Answer :
                (turn.Answer + "\n" + Labels.Translate("ui.AssistantSessions.incomplete_turn", "Incomplete turn")).Trim());
            conversation.Children.Add(AssistantBubble(false, new StackPanel
                { Spacing = 5, Children = { new ReasoningView(turn.Reasoning).Panel, ToolLog(turn.Tools), answer } }));
        }
        UpdateAssistantEmptyState();
        UpdateAssistantActions();
        ScrollAssistantToEnd();
    }

    private async void ShowChatHistory()
    {
        if (windowClosed || assistantCancel != null || assistantDisplayedEndpoint == null) return;
        try
        {
            var scope = ChatScope();
            var store = ChatStore(scope);
            var dialog = new Window { Title = Labels.Translate("ui.AssistantSessions.chat_history", "Chat history"), Width = 510, Height = 450,
                WindowStartupLocation = WindowStartupLocation.CenterOwner };
            var list = new StackPanel { Spacing = 8 };
            var note = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12),
                Text = Labels.Translate("ui.AssistantSessions.local_chats_for_this_project_and", "Local chats for this project and service. Open a chat to continue.") };
            DockPanel.SetDock(note, Dock.Top);
            dialog.Content = new DockPanel { Margin = new Thickness(16),
                Children = { note, new ScrollViewer { Content = list } } };
            void Populate()
            {
                list.Children.Clear();
                foreach (var thread in store.List())
                {
                    var open = ActionButton(thread.Title, () =>
                    {
                        dialog.Close();
                        if (scope == ChatScope() && assistantCancel == null) RestoreChat(thread);
                    });
                    open.HorizontalAlignment = HorizontalAlignment.Stretch;
                    open.HorizontalContentAlignment = HorizontalAlignment.Left;
                    open.Content = new StackPanel { Children =
                    {
                        new TextBlock { Text = thread.Title.Replace('\n',' '), MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis },
                        new TextBlock { Text = $"{thread.Updated.LocalDateTime:g}  ·  {thread.Turns.Length} " + Labels.Translate("ui.AssistantSessions.turns", "turns"), FontSize = 11 }
                    } };
                    var rename = ActionButton(Labels.Translate("ui.AssistantSessions.rename", "Rename"), () =>
                    {
                        dialog.Close();
                        AskValue(Labels.Translate("ui.AssistantSessions.chat_title", "Chat title"), thread.Title, title =>
                        {
                            var renamed = store.Rename(thread.Id, title);
                            if (activeChat?.Id == thread.Id) activeChat = renamed;
                        });
                    });
                    DockPanel.SetDock(rename, Dock.Right);
                    bool armed = false;
                    var remove = new Button { Content = Labels.Translate("ui.AssistantSessions.delete", "Delete") };
                    remove.Click += (_, _) =>
                    {
                        if (!armed) { armed = true; remove.Content = Labels.Translate("ui.AssistantSessions.confirm", "Confirm"); return; }
                        try
                        {
                            store.Delete(thread.Id);
                            if (activeChat?.Id == thread.Id) ClearAssistantChat();
                            Populate();
                        }
                        catch (IOException) { note.Text = Labels.Translate("ui.AssistantSessions.delete_failed", "Delete failed"); }
                        catch (UnauthorizedAccessException) { note.Text = Labels.Translate("ui.AssistantSessions.permission_denied", "Permission denied"); }
                    };
                    DockPanel.SetDock(remove, Dock.Right);
                    list.Children.Add(new DockPanel { Children = { remove, rename, open } });
                }
                if (list.Children.Count == 0) list.Children.Add(new TextBlock { Text = Labels.Translate("ui.AssistantSessions.no_saved_chats", "No saved chats") });
            }
            Populate();
            await dialog.ShowDialog(this);
        }
        catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        {
            status.Text = error.Message;
        }
    }
}
