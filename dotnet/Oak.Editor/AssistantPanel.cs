using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Oak.Application;
using Quercus;

internal sealed partial class Workspace
{
    private static readonly List<(SolidColorBrush Brush, Color Dark, Color Light)> assistantBrushes = [];
    private static readonly SolidColorBrush assistantPanelBrush = AssistantBrush("#FF15181D", "#FFECECEC");
    private static readonly SolidColorBrush assistantBubbleBrush = AssistantBrush("#FF1D2128", "#FFFFFFFF");
    private static readonly SolidColorBrush userBubbleBrush = AssistantBrush("#FF23303C", "#FFDCEAF7");
    private static readonly SolidColorBrush assistantBorderBrush = AssistantBrush("#FF303641", "#FFC4CBD4");
    private static readonly SolidColorBrush userBorderBrush = AssistantBrush("#FF34485A", "#FF8FAEC7");
    private static readonly SolidColorBrush assistantTextBrush = AssistantBrush("#FFE8EBF0", "#FF1D232B");
    private static readonly SolidColorBrush assistantMutedBrush = AssistantBrush("#FF96A0AE", "#FF4F5B67");
    private static readonly SolidColorBrush assistantAccentBrush = AssistantBrush("#FF94DBBB", "#FF185A42");
    private static readonly SolidColorBrush assistantErrorBrush = AssistantBrush("#FFE57373", "#FFB42318");
    private static readonly SolidColorBrush suggestionBrush = AssistantBrush("#FF282720", "#FFFFF4D6");
    private static readonly SolidColorBrush suggestionBorderBrush = AssistantBrush("#FF514C39", "#FFB89A4A");
    private static readonly SolidColorBrush assistantSendBrush = AssistantBrush("#FF286553", "#FF73C6A3");
    private static readonly SolidColorBrush assistantComposerBrush = AssistantBrush("#FF111419", "#FFFFFFFF");

    /// <summary>Choose a theme-aware brush for assistant content.</summary>
    private static SolidColorBrush AssistantBrush(string dark, string light)
    {
        var brush = new SolidColorBrush(Color.Parse(dark));
        assistantBrushes.Add((brush, Color.Parse(dark), Color.Parse(light)));
        return brush;
    }

    /// <summary>Refresh the assistant palette when the editor theme changes.</summary>
    private static void ApplyAssistantTheme(bool light)
    {
        foreach (var entry in assistantBrushes) entry.Brush.Color = light ? entry.Light : entry.Dark;
    }

    private readonly Oak.Views.AssistantView assistantView = new()
    {
        DataContext = new Oak.Views.AssistantModel(Labels.Translate("ui.AssistantPanel.model", "Model"), Labels.AiPrompt, assistantTextBrush,
            assistantMutedBrush, assistantComposerBrush, assistantBorderBrush, Labels.Translate("avalonia.AiNodes",
                Local("允许发送内置节点和 OpenFX 插件清单", "Share built-in node and OpenFX plugin lists")))
    };
    private TextBox question => assistantView.PromptBox;
    private SelectableTextBlock answer = new() { TextWrapping = TextWrapping.Wrap };
    private CheckBox shareProject => assistantView.ShareProject;
    private CheckBox shareMedia => assistantView.ShareMedia;
    private CheckBox shareNodes => assistantView.ShareNodes;
    private CheckBox shareAnyFrame => assistantView.ShareAnyFrame;
    // These preferences belong to the configured endpoint.
    private CheckBox shareSpeech => assistantView.ShareSpeech;
    private CheckBox autoEdit => assistantView.AutoEdit;
    private void UpdateEditGrant() =>
        allowEdit.IsEnabled = assistantCancel == null && shareProject.IsChecked == true && autoEdit.IsChecked != true;

    private CheckBox allowEdit => assistantView.AllowEdit;
    private readonly StackPanel suggestion = new() { Spacing = 6 };
    private readonly StackPanel conversation = new() { Spacing = 10, Margin = new Thickness(2, 4, 8, 4) };
    private readonly ScrollViewer conversationScroll = new()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto
    };
    // Sticky bottom: follows streamed growth only while the user has not scrolled away.
    private bool assistantFollow = true;
    private bool assistantScrollPending;
    private Button stopRun = null!;
    private Button sendQuestion = null!;
    private Button clearChat = null!;
    private Button retryAssistant = null!;
    private ToggleButton contextToggle = null!;
    private StackPanel contextOptions = null!;
    private Control assistantEmpty = null!;
    private ScrollViewer assistantEmptyScroll = null!;
    private TextBlock assistantStrip = null!;
    private Control? assistantPanel;
    private TextBlock assistantTarget = null!;
    private ComboBox assistantModelChoices = null!;
    private readonly List<string> assistantScannedModels = [];
    private string? assistantDisplayedEndpoint;
    private Oak.Views.AssistantModel assistantState => (Oak.Views.AssistantModel)assistantView.DataContext!;
    private AiSettings? assistantSessionSettings;
    // Never share historical frames between chats.
    private Assistant.Continuation? assistantContinuation;
    private CancellationTokenSource? assistantCancel;
    private Func<string, string?> assistantSetting = Environment.GetEnvironmentVariable;
    private Func<HttpMessageHandler?> assistantTransport = () => null;
    private AssistantFailure? assistantFailure;
    private string? assistantLastPrompt;
    private readonly List<QueuedPrompt> assistantQueuedPrompts = [];
    private string? assistantQueuedPrompt => assistantQueuedPrompts.Count == 0
        ? null : string.Join("\n\n", assistantQueuedPrompts.Select(item => item.Text));
    private readonly record struct QueuedPrompt(string Text, AssistantGrants Grants, string? Endpoint, long Position, long Selection, StackPanel? Slot = null);
    private readonly record struct QueuedBatch(AssistantGrants Grants, string? Endpoint, long Position, long Selection,
        bool SameEndpoint, bool SameSelection, string[]? Parts);
    private long assistantRunGeneration;
    private static string AiSettingsFile => AiSettingsStore.DefaultFile;

    /// <summary>Resolve saved service preferences for the active panel.</summary>
    private AiSettings ReadAssistantSettings()
    {
        if (assistantSessionSettings != null) return assistantSessionSettings;
        return App.Smoke ? AiSettings.FromEnvironment(assistantSetting) :
            AiSettingsStore.Resolve(AiSettingsFile, assistantSetting);
    }

    /// <summary>Assemble the chat history, context controls and composer in separate layout
    /// regions.</summary>
    private Control BuildAssistant()
    {
        if (assistantPanel != null) return assistantPanel;

        assistantTarget = new TextBlock
        {
            FontSize = 11, Foreground = assistantMutedBrush, TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0)
        };
        var target = assistantTarget;

        chatHistory = ActionButton(Labels.Translate("ui.AssistantPanel.history", "History"), ShowChatHistory);
        chatHistory.FontSize = 11;
        chatHistory.Padding = new Thickness(9, 4);
        ToolTip.SetTip(chatHistory, Labels.Translate("ui.AssistantPanel.chat_history_saved_locally", "Chat history (saved locally)"));
        clearChat = ActionButton(Labels.Translate("ui.AssistantPanel.new_chat", "New chat"), () =>
        {
            ClearAssistantChat();
            newChatScope = ChatScope();
        });
        clearChat.FontSize = 11;
        clearChat.Padding = new Thickness(9, 4);
        clearChat.MinHeight = 28;
        clearChat.Foreground = assistantMutedBrush;
        clearChat.Background = Brushes.Transparent;
        clearChat.BorderBrush = assistantBorderBrush;
        clearChat.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetName(clearChat, Labels.Translate("ui.AssistantPanel.start_a_new_chat", "Start a new chat"));
        ToolTip.SetTip(clearChat, Labels.Translate("ui.AssistantPanel.start_a_new_chat", "Start a new chat"));

        retryAssistant = ActionButton(Labels.AiRetry, RetryAssistantLast);
        retryAssistant.FontSize = 11;
        retryAssistant.Padding = new Thickness(9, 4);
        retryAssistant.MinHeight = 28;
        retryAssistant.Foreground = assistantTextBrush;
        retryAssistant.Background = Brushes.Transparent;
        retryAssistant.BorderBrush = assistantBorderBrush;
        retryAssistant.VerticalAlignment = VerticalAlignment.Center;
        retryAssistant.IsVisible = false;
        AutomationProperties.SetName(retryAssistant, Labels.AiRetry);
        ToolTip.SetTip(retryAssistant, Labels.Translate("ui.AssistantPanel.re_send_the_last_message", "Re-send the last message"));

        var layout = assistantView;
        layout.Background = assistantPanelBrush;
        layout.Actions.Children.AddRange([retryAssistant,chatHistory,clearChat]);
        Grid.SetColumn(target,1);
        layout.HeaderRow.Children.Insert(1,target);

        assistantStrip = layout.StatusLine;
        AutomationProperties.SetName(assistantStrip, Labels.Translate("ui.AssistantPanel.assistant_status", "Assistant status"));

        assistantModelChoices = layout.ModelChoices;
        string modelLabel = Labels.Translate("ui.AssistantPanel.model", "Model");
        AutomationProperties.SetName(assistantModelChoices, modelLabel);
        ToolTip.SetTip(assistantModelChoices, Labels.Translate("ui.AssistantPanel.choose_a_model_for_this_session", "Choose a model for this session. Manual entry and scanning are available in Preferences."));
        var configureAi = ActionButton(Labels.Translate("ui.AssistantPanel.ai_settings", "AI settings"), ShowAssistantSetup);
        configureAi.FontSize = 11;
        configureAi.Padding = new Thickness(9, 4);
        var modelBar = layout.Models;
        Grid.SetColumn(configureAi, 2);
        modelBar.Children.Add(configureAi);

        var chooseGenerationDestination = ActionButton(Labels.Translate("ai.generation.destination.choose",
            Local("选择生成素材目录", "Choose generated media folder")), () => _ = ChooseGenerationDestination());
        chooseGenerationDestination.FontSize = 11;
        chooseGenerationDestination.Padding = new Thickness(9, 4);
        chooseGenerationDestination.HorizontalAlignment = HorizontalAlignment.Left;
        chooseGenerationDestination.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetName(chooseGenerationDestination, chooseGenerationDestination.Content as string ?? "");
        ToolTip.SetTip(chooseGenerationDestination, Labels.Translate("ai.generation.destination.tooltip",
            Local("图片和视频共用此目录，并按项目保存。", "Images and videos share this folder, saved separately for each project.")));
        generationDestinationPath = layout.DestinationPath;
        var generationDestination = layout.Destination;
        generationDestination.Children.Insert(0, chooseGenerationDestination);

        conversationScroll.Content = conversation;
        conversationScroll.ScrollChanged += OnConversationScrollChanged;
        conversationScroll.PropertyChanged += OnConversationScrollPropertyChanged;
        AutomationProperties.SetName(conversationScroll, Labels.Translate("ui.AssistantPanel.conversation_history", "Conversation history"));
        assistantEmpty = layout.EmptyPanel;
        layout.EmptyPanel.Children.AddRange([AssistantSetupPrompt(), AssistantExampleButton(Labels.AiExample1),
            AssistantExampleButton(Labels.AiExample2), AssistantExampleButton(Labels.AiExample3)]);
        assistantEmptyScroll = layout.EmptyScroll;
        assistantEmptyScroll.SizeChanged += (_, _) => layout.EmptyViewport.MinHeight = assistantEmptyScroll.Bounds.Height;
        layout.History.Children.Insert(0, conversationScroll);

        var suggestionCard = layout.SuggestionCard;
        suggestionCard.Child = suggestion;
        suggestionCard.Background = suggestionBrush;
        suggestionCard.BorderBrush = suggestionBorderBrush;
        suggestionCard.IsVisible = suggestion.Children.Count != 0;
        suggestion.Children.CollectionChanged += (_, _) => suggestionCard.IsVisible = suggestion.Children.Count != 0;

        contextOptions = layout.Options;
        UpdateEditGrant();
        var contextOptionsScroll = layout.OptionsScroll;
        contextToggle = layout.ContextToggle;
        assistantState.GrantsChanged += () =>
        {
            UpdateEditGrant();
            SaveGrants();
        };
        ToolTip.SetTip(autoEdit, Labels.Translate("ui.AssistantPanel.access_this_project_media_frames_and", "Access this project, media, frames and effects. Edits are undoable."));
        UpdateAssistantContextSummary();
        ConfigureAssistantYolo();
        RefreshGenerationDestination();
        assistantYolo.Margin = new Thickness(14, 0, 0, 0);
        assistantYolo.VerticalAlignment = VerticalAlignment.Center;
        // Keep compact controls fixed above the scrollable options list so expanding
        // context options never clips or scrolls the mode toggles out of view.
        var modeToggles = layout.Modes;
        modeToggles.Children.Add(assistantYolo);
        var context = layout.ContextPanel;

        question.AddHandler(InputElement.KeyDownEvent, OnAssistantQuestionKeyDown, RoutingStrategies.Tunnel);
        AutomationProperties.SetName(question, Labels.AiPrompt);
        sendQuestion = ActionButton(Labels.Ask, () => _ = AskAssistant());
        AutomationProperties.SetName(sendQuestion, Labels.Ask);
        sendQuestion.MinWidth = 68;
        sendQuestion.MinHeight = 36;
        sendQuestion.Margin = new Thickness(8, 0, 0, 0);
        sendQuestion.Padding = new Thickness(12, 6);
        sendQuestion.VerticalAlignment = VerticalAlignment.Bottom;
        sendQuestion.Background = assistantSendBrush;
        sendQuestion.BorderBrush = userBorderBrush;
        sendQuestion.Foreground = assistantTextBrush;
        question.TextChanging += (_, _) => UpdateAssistantSendButton(assistantCancel != null);

        Grid.SetColumn(sendQuestion, 1);
        var header = layout.HeaderRow;
        var composer = layout.Composer;
        composer.Children.Add(sendQuestion);
        stopRun = ActionButton(Labels.AiStop, StopAssistant);
        stopRun.IsVisible = false;
        AutomationProperties.SetName(stopRun, Labels.AiStop);
        ToolTip.SetTip(stopRun, Labels.Translate("ui.AssistantPanel.stop_the_current_run", "Stop the current run"));
        Grid.SetColumn(stopRun, 2);
        composer.Children.Add(stopRun);
        static double RowHeight(Control control) =>
            control.IsVisible ? control.Bounds.Height + control.Margin.Top + control.Margin.Bottom : 0;
        void UpdateContextOptionsMaxHeight()
        {
            double height = layout.Bounds.Height;
            if (height <= 0 || composer.Bounds.Height <= 0) return;
            double fixedHeight = RowHeight(header) + RowHeight(assistantStrip) + RowHeight(modelBar) +
                RowHeight(suggestionCard) + RowHeight(composer) +
                context.Margin.Top + context.Margin.Bottom +
                RowHeight(modeToggles) + RowHeight(generationDestination) + RowHeight(contextToggle) +
                context.Spacing * 3;
            double available = Math.Max(0, height - fixedHeight);
            double maxHeight = available > 0 ? Math.Clamp(available * 0.65, Math.Min(available, 40), 260) : 0;
            if (Math.Abs(contextOptionsScroll.MaxHeight - maxHeight) > 0.5)
                contextOptionsScroll.MaxHeight = maxHeight;
        }
        void ScheduleContextOptionsMaxHeight() =>
            Dispatcher.UIThread.Post(UpdateContextOptionsMaxHeight, DispatcherPriority.Loaded);
        layout.SizeChanged += (_, _) => UpdateContextOptionsMaxHeight();
        header.SizeChanged += (_, _) => UpdateContextOptionsMaxHeight();
        modelBar.SizeChanged += (_, _) => UpdateContextOptionsMaxHeight();
        assistantStrip.SizeChanged += (_, _) => UpdateContextOptionsMaxHeight();
        assistantStrip.PropertyChanged += (_, e) => { if (e.Property == Visual.IsVisibleProperty) ScheduleContextOptionsMaxHeight(); };
        suggestionCard.SizeChanged += (_, _) => UpdateContextOptionsMaxHeight();
        suggestionCard.PropertyChanged += (_, e) => { if (e.Property == Visual.IsVisibleProperty) ScheduleContextOptionsMaxHeight(); };
        modeToggles.SizeChanged += (_, _) => UpdateContextOptionsMaxHeight();
        generationDestination.SizeChanged += (_, _) => UpdateContextOptionsMaxHeight();
        contextToggle.SizeChanged += (_, _) => UpdateContextOptionsMaxHeight();
        composer.SizeChanged += (_, _) => UpdateContextOptionsMaxHeight();
        contextToggle.IsCheckedChanged += (_, _) =>
        {
            bool open = contextToggle.IsChecked == true;
            contextOptions.IsVisible = open;
            contextOptionsScroll.IsVisible = open;
            if (open) UpdateContextOptionsMaxHeight();
            else contextOptionsScroll.Offset = default;
            UpdateAssistantContextSummary();
        };

        assistantPanel = layout;
        // Update controls created while constructing the assistant view.
        void ApplyTheme() => ApplyAssistantTheme(layout.ActualThemeVariant == ThemeVariant.Light);
        layout.ActualThemeVariantChanged += (_, _) => ApplyTheme();
        ApplyTheme();
        RefreshAssistantConfiguration();
        UpdateAssistantEmptyState();
        UpdateAssistantSendButton(false);
        UpdateAssistantStatus();
        UpdateAssistantActions();
        return layout;
    }

    /// <summary>Create a starter prompt that populates the composer.</summary>
    private Button AssistantExampleButton(string text)
    {
        var button = new Button
        {
            Content = new TextBlock
            {
                Text = text, FontSize = 11, Foreground = assistantMutedBrush,
                TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, MaxWidth = 280
            },
            Background = suggestionBrush,
            BorderBrush = suggestionBorderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 5),
            HorizontalAlignment = HorizontalAlignment.Center
        };
        AutomationProperties.SetName(button, text);
        ToolTip.SetTip(button, text);
        button.Click += (_, _) => UseAssistantExample(text);
        return button;
    }

    /// <summary>Reconcile endpoint, model and permissions after preferences change.</summary>
    private void RefreshAssistantConfiguration()
    {
        try
        {
            var settings = ReadAssistantSettings();
            if (assistantDisplayedEndpoint != settings.Endpoint.AbsoluteUri)
            {
                assistantScannedModels.Clear();
                assistantDisplayedEndpoint = settings.Endpoint.AbsoluteUri;
                LoadGrants(assistantDisplayedEndpoint);
            }
            assistantTarget.Text = $"{Labels.Translate("ui.AssistantPanel.service", "Service")} · {AssistantServiceIdentity(settings.Endpoint)}";
            UpdateAssistantModelChoices(settings.EffectiveModel);
            ResumeLastChat();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            assistantDisplayedEndpoint = null;
            LoadGrants(null);
            assistantScannedModels.Clear();
            assistantTarget.Text = Labels.AiConfig;
            UpdateAssistantModelChoices(Assistant.DefaultModel);
        }
        UpdateAssistantActions();
    }

    /// <summary>Rebuild model choices without losing the active model.</summary>
    private void UpdateAssistantModelChoices(string? selected = null)
    {
        if (assistantModelChoices == null) return;
        selected ??= assistantState.SessionModel;
        if (string.IsNullOrWhiteSpace(selected))
        {
            try { selected = ReadAssistantSettings().EffectiveModel; }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { selected = Assistant.DefaultModel; }
        }
        var models = assistantScannedModels.Concat([selected]).Distinct(StringComparer.Ordinal).ToArray();
        assistantModelChoices.ItemsSource = models;
        assistantModelChoices.SelectedItem = selected;
        assistantState.SessionModel = assistantModelChoices.SelectedItem as string ?? selected;
    }

    /// <summary>Identify the service independently of the displayed model.</summary>
    private static string AssistantServiceIdentity(Uri endpoint)
    {
        string host = endpoint.IdnHost.Contains(':') ? $"[{endpoint.IdnHost}]" : endpoint.IdnHost;
        return endpoint.IsDefaultPort ? host : $"{host}:{endpoint.Port}";
    }

    /// <summary>Create selectable, wrapping message text for the conversation.</summary>
    private static SelectableTextBlock AssistantMessageText(string? text = null) => new()
    {
        Text = text, TextWrapping = TextWrapping.Wrap, Foreground = assistantTextBrush,
        FontSize = 12, LineHeight = 19
    };

    /// <summary>Group one speaker’s content into a distinct message surface.</summary>
    private Border AssistantBubble(bool user, Control body)
    {
        var card = new StackPanel
        {
            Spacing = 5,
            Children =
            {
                new TextBlock
                {
                    Text = user ? Labels.Translate("ui.AssistantPanel.you", "You") : "Oak AI", FontSize = 10,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = user ? assistantAccentBrush : assistantMutedBrush
                },
                body
            }
        };
        return new Border
        {
            Child = card, MaxWidth = 680, Padding = new Thickness(10, 8),
            Margin = user ? new Thickness(30, 0, 0, 0) : new Thickness(0, 0, 30, 0),
            Background = user ? userBubbleBrush : assistantBubbleBrush,
            BorderBrush = user ? userBorderBrush : assistantBorderBrush,
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
    }

    /// <summary>Show suggestions only while the conversation has no messages.</summary>
    private void UpdateAssistantEmptyState()
    {
        if (assistantEmpty is null || assistantEmptyScroll is null || clearChat is null || conversationScroll is null) return;
        bool empty = conversation.Children.Count == 0;
        assistantEmpty.IsVisible = empty;
        assistantEmptyScroll.IsVisible = empty;
        conversationScroll.IsVisible = !empty;
        clearChat.IsEnabled = !empty && assistantCancel == null;
    }

    /// <summary>Measure how far the viewport is from the newest message.</summary>
    private double AssistantScrollGap() =>
        Math.Max(0, conversationScroll.Extent.Height - conversationScroll.Viewport.Height - conversationScroll.Offset.Y);

    /// <summary>Distinguish viewport changes from new content when deciding whether to follow
    /// output.</summary>
    private void OnConversationScrollPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        // Offset changes are synchronous and atomic with user gestures, unlike ScrollChanged
        // batching, so a scroll away cancels follow even when extent grows in the same frame.
        // Content growth leaves Offset untouched and therefore keeps follow armed.
        if (!ReferenceEquals(sender, conversationScroll) || e.Property != ScrollViewer.OffsetProperty) return;
        if (e.OldValue is Vector oldOffset && e.NewValue is Vector newOffset && oldOffset.Y == newOffset.Y) return;
        assistantFollow = AssistantScrollGap() <= 1;
    }

    /// <summary>Preserve a reader’s scroll position when they move away from the latest reply.</summary>
    private void OnConversationScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (!ReferenceEquals(sender, conversationScroll) ||
            e.Source is ScrollViewer inner && !ReferenceEquals(inner, conversationScroll)) return;
        if (assistantFollow) ScrollAssistantToEnd();
    }

    /// <summary>Follow the newest message only when automatic scrolling is appropriate.</summary>
    private void ScrollAssistantToEnd()
    {
        if (!assistantFollow || assistantScrollPending) return;
        assistantScrollPending = true;
        Dispatcher.UIThread.Post(() =>
        {
            assistantScrollPending = false;
            if (!windowClosed && assistantFollow && conversation.Children.Count != 0 &&
                AssistantScrollGap() > 0.5) conversationScroll.ScrollToEnd();
        }, DispatcherPriority.Background);
    }

    /// <summary>Summarize the context currently available to the model.</summary>
    private string AssistantContextSummary()
    {
        var selected = new List<string>();
        if (shareFrame.IsChecked == true) selected.Add(Labels.Translate("ui.AssistantPanel.frame", "Frame"));
        if (shareAnyFrame.IsVisible && shareAnyFrame.IsChecked == true) selected.Add(Labels.Translate("ui.AssistantPanel.any_frame", "Any frame"));
        if (shareShots.IsChecked == true) selected.Add(Labels.Translate("ui.AssistantPanel.shots", "Shots"));
        if (shareProject.IsVisible && shareProject.IsChecked == true) selected.Add(Labels.Translate("ui.AssistantPanel.project", "Project"));
        if (shareMedia.IsVisible && shareMedia.IsChecked == true) selected.Add(Labels.Translate("ui.AssistantPanel.media", "Media"));
        if (shareNodes.IsVisible && shareNodes.IsChecked == true) selected.Add(Labels.Translate("ui.AssistantPanel.nodes", "Nodes"));
        if (autoEdit.IsChecked == true) selected.Add(Labels.Translate("ui.AssistantPanel.autonomous_edit", "Autonomous edit"));
        else if (allowEdit.IsChecked == true) selected.Add(Labels.Translate("ui.AssistantPanel.edit_suggestion", "Edit suggestion"));
        if (shareSpeech.IsChecked == true) selected.Add(Labels.Translate("ui.AssistantPanel.speech_and_silence", "Speech and silence"));
        return selected.Count == 0 ? Labels.Translate("ui.AssistantPanel.off", "Off") : string.Join(" · ", selected);
    }

    /// <summary>Refresh the collapsed context header after a permission change.</summary>
    private void UpdateAssistantContextSummary()
    {
        if (contextToggle is null || contextOptions is null) return;
        string label = Labels.Translate("ui.AssistantPanel.context", "Context");
        string summary = AssistantContextSummary();
        contextToggle.Content = new TextBlock { Text = $"{(contextOptions.IsVisible ? "▾" : "▸")} {label} · {summary}",
            TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetName(contextToggle, $"{label}: {summary}");
        ToolTip.SetTip(contextToggle, $"{label} · {summary}");
    }

    /// <summary>Resolve a failure category into localized text.</summary>
    private static string AssistantFailureText(AssistantFailureKind kind) => kind switch
    {
        AssistantFailureKind.Stopped => Labels.AiStopped,
        AssistantFailureKind.Config => Labels.AiConfig,
        AssistantFailureKind.Network => Labels.AiErrorHttp,
        AssistantFailureKind.Api => Labels.AiErrorApi,
        AssistantFailureKind.Timeout => Labels.AiErrorTimeout,
        AssistantFailureKind.BadResponse => Labels.AiErrorBadResponse,
        AssistantFailureKind.TooLarge => Labels.AiErrorTooLarge,
        AssistantFailureKind.ToolLimit => Labels.AiErrorToolLimit,
        _ => Labels.AiErrorUnknown
    };

    /// <summary>Combine the failure description with available diagnostic detail.</summary>
    private static string AssistantFailureMessage(AssistantFailure failure) =>
        failure.Kind == AssistantFailureKind.Generation ? GenerationError(failure.Detail) :
        failure is { Kind: AssistantFailureKind.TooLarge, Detail: "Context too large" }
            ? Labels.Translate("ui.AssistantPanel.request_context_too_large_share_less", "Request context too large. Share less or start a new chat.")
            : AssistantChat.ComposeStatus(AssistantFailureText(failure.Kind), failure.Detail,
                null, false, null, null) ?? AssistantFailureText(failure.Kind);

    /// <summary>Select the status shown above the conversation.</summary>
    private void UpdateAssistantStatus()
    {
        if (assistantStrip is null) return;
        string? errorText = assistantFailure is { } failure ? AssistantFailureMessage(failure) : null;
        string? queuedText = assistantQueuedPrompts.Count != 0 ? Labels.AiQueued : null;
        bool busy = assistantCancel is { IsCancellationRequested: false };
        string? body = AssistantChat.ComposeStatus(errorText, null,
            queuedText, busy, Labels.AiBusy, null);
        assistantStrip.Text = body ?? "";
        assistantStrip.IsVisible = body != null;
        assistantStrip.Foreground = errorText != null ? assistantErrorBrush
            : busy ? assistantTextBrush : assistantMutedBrush;
    }

    /// <summary>Synchronize available actions with the current run and pending confirmations.</summary>
    private void UpdateAssistantActions()
    {
        if (retryAssistant is null || clearChat is null) return;
        retryAssistant.IsVisible = assistantCancel == null && assistantFailure != null && assistantLastPrompt != null;
        chatHistory.IsEnabled = assistantCancel == null && assistantDisplayedEndpoint != null;
        clearChat.IsEnabled = conversation.Children.Count != 0 && assistantCancel == null;
    }

    /// <summary>Offer stop during a reply and submission when another prompt is ready.</summary>
    private void UpdateAssistantSendButton(bool busy)
    {
        if (sendQuestion is null) return;
        busy = busy && assistantCancel is { IsCancellationRequested: false };
        if (stopRun != null) stopRun.IsVisible = busy;
        ToolTip.SetTip(sendQuestion, busy
                ? Labels.Translate("ui.AssistantPanel.send_to_queue_enter", "Send to queue (Enter)")
                : Labels.Translate("ui.AssistantPanel.send_enter", "Send (Enter)"));
        UpdateAssistantStatus();
        UpdateAssistantActions();
    }

    /// <summary>Handle plain Enter separately from multiline input and confirmation actions.</summary>
    private void OnAssistantQuestionKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.ImeProcessed || e.Handled) return;
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        bool noOtherModifiers = (e.KeyModifiers & ~KeyModifiers.Shift) == KeyModifiers.None;
        if (!noOtherModifiers || !AssistantChat.EnterSends(e.Key == Key.Enter ? "enter" : "", shift, false)) return;
        e.Handled = true;
        _ = AskAssistant();
    }

    /// <summary>Reset the visible conversation and its associated run state.</summary>
    private void ClearAssistantChat()
    {
        if (assistantCancel != null) return;
        activeChat = null;
        assistantContinuation = null;
        newChatScope = null;
        conversation.Children.Clear();
        assistantFollow = true;
        suggestion.Children.Clear();
        ClearQueuedMessages();
        assistantLastPrompt = null;
        assistantFailure = null;
        assistantRunGeneration++;
        answer = AssistantMessageText();
        UpdateAssistantEmptyState();
        UpdateAssistantStatus();
        UpdateAssistantActions();
        question.Focus();
    }

    /// <summary>Place a suggested prompt into the editable composer.</summary>
    private void UseAssistantExample(string text)
    {
        question.Text = text;
        question.Focus();
    }

    /// <summary>Cancel the active request without closing the assistant panel.</summary>
    private void StopAssistant()
    {
        if (assistantCancel is not { } stop || stop.IsCancellationRequested) return;
        stop.Cancel();
        // Clear the waiting text at once; the cancelled run still finishes saving in the background.
        if (answer.Text == Labels.AiBusy)
        {
            answer.Text = Labels.AiStopped;
            answer.Foreground = assistantMutedBrush;
        }
        UpdateAssistantSendButton(busy: true);
    }

    /// <summary>Resubmit the last prompt through the normal conversation path.</summary>
    private void RetryAssistantLast()
    {
        if (assistantLastPrompt is string prompt) StartAssistantLine(prompt, false);
    }

    // External resets (project switch, history replay, window shutdown) must not
    // wake up a queued line against a document that is being replaced.
    /// <summary>Invalidate callbacks from a conversation being replaced.</summary>
    private void CancelAssistantForReset()
    {
        ClearQueuedMessages();
        assistantCancel?.Cancel();
    }

    /// <summary>Present a proposed edit for inspection before applying it.</summary>
    private void ShowSuggestion(EditProposal plan, long revision, long selectionAtSend) =>
        ShowSuggestion([plan], revision, selectionAtSend);

    /// <summary>Bind the suggestion to its originating sequence and selection.</summary>
    private void ShowSuggestion(IReadOnlyList<EditProposal> plans, long revision, long selectionAtSend)
    {
        if (plans.Count == 0) return;
        var sequence = plans[0].Sequence;
        // Check that the selection still matches the proposal’s target.
        bool Current() => selectionAtSend == selectionRevision && selected?.Id == sequence.Id && document.Revision == revision;
        if (!Current()) { ReportActivity(Labels.AiStale, Notice.Warning); return; }
        if (YoloEnabled)
        {
            Change(() => document.ApplyProposals(plans, revision));
            return;
        }
        // Summarize the proposed track and editing action.
        static string Describe(EditProposal plan)
        {
            string track = (plan.Media == TrackMedia.Video ? "V" : "A") + (plan.Index + 1);
            string action = plan.Clip == null ? Labels.AiAppend : $"#{plan.Clip} · {Labels.AiCut} {plan.Frame}";
            if (plan.MarkerName is string name)
            {
                track = Labels.Translate("ui.AssistantPanel.add_marker_at_frame", "Add marker at frame") + $" {plan.Frame}";
                action = name;
            }
            return $"{plan.Sequence.Name} · {track} · {action}";
        }
        var summary = new TextBlock
        {
            Text = $"{Labels.AiPending}\n{string.Join("\n", plans.Select(Describe))}",
            TextWrapping = TextWrapping.Wrap, Foreground = assistantTextBrush
        };
        suggestion.Children.Add(plans.Count == 1 ? summary : new ScrollViewer { Content = summary, MaxHeight = 160 });
        var apply = ActionButton(Labels.AiApply, () =>
        {
            suggestion.Children.Clear();
            try
            {
                if (!Current()) { ReportActivity(Labels.AiStale, Notice.Warning); return; }
                Change(() => document.ApplyProposals(plans, revision));
            }
            finally { ResumeAssistantQueue(); }
        });
        apply.HorizontalAlignment = HorizontalAlignment.Left;
        suggestion.Children.Add(apply);
        var reject = ActionButton(Labels.AiReject, () =>
        {
            suggestion.Children.Clear();
            ResumeAssistantQueue();
        });
        reject.HorizontalAlignment = HorizontalAlignment.Left;
        suggestion.Children.Add(reject);
    }

    /// <summary>Submit the trimmed draft through the shared chat entry point.</summary>
    private Task AskAssistant()
    {
        StartAssistantLine(question.Text?.Trim() ?? string.Empty, false);
        return Task.CompletedTask;
    }

    /// <summary>Queue follow-up text during an active run or start a new turn when idle.</summary>
    private void StartAssistantLine(string text, bool alreadyShown)
    {
        if (assistantCancel != null || suggestion.Children.Count != 0)
        {
            if (string.IsNullOrEmpty(text)) return;
            // Busy ⇒ queue: every line keeps its own bubble and joins the next
            // batch in send order; the flush reuses the bubbles already shown.
            StackPanel? slot = null;
            if (!alreadyShown)
            {
                slot = new StackPanel();
                conversation.Children.Add(AssistantBubble(true, slot));
                question.Text = string.Empty;
                UpdateAssistantEmptyState();
                ScrollAssistantToEnd();
            }
            // A later toggle can revoke a queued grant, never add one.
            assistantQueuedPrompts.Add(new(text, Grants, assistantDisplayedEndpoint, sequenceViewer.Position, selectionRevision, slot));
            RefreshQueuedMessages();
            UpdateAssistantStatus();
            UpdateAssistantActions();
            return;
        }
        if (string.IsNullOrWhiteSpace(text)) { question.Focus(); return; }
        _ = RunAssistantQueueAsync(text, null, alreadyShown);
    }

    private void ClearQueuedMessages()
    {
        foreach (var item in assistantQueuedPrompts)
            if (item.Slot is { } slot)
            {
                slot.Children.Clear();
                slot.Children.Add(AssistantMessageText(item.Text));
            }
        assistantQueuedPrompts.Clear();
    }

    private bool editingQueue;

    private void EditQueuedMessage(QueuedPrompt item)
    {
        if (editingQueue || !assistantQueuedPrompts.Contains(item)) return;
        editingQueue = true;
        void Resume()
        {
            editingQueue = false;
            ResumeAssistantQueue();
        }
        try
        {
            AskValue(Labels.AiQueued, item.Text, value =>
            {
                int i = assistantQueuedPrompts.IndexOf(item);
                if (i < 0) return;
                assistantQueuedPrompts[i] = item with { Text = value, Grants = item.Grants & Grants };
                RefreshQueuedMessages();
            }, Resume);
        }
        catch { Resume(); throw; }
    }

    private void RefreshQueuedMessages()
    {
        foreach (var item in assistantQueuedPrompts)
        {
            if (item.Slot is not { } slot) continue;
            void Move(int delta)
            {
                int i = assistantQueuedPrompts.IndexOf(item), j = i + delta;
                if (i < 0 || j < 0 || j >= assistantQueuedPrompts.Count ||
                    assistantQueuedPrompts[j].Slot is not { } other) return;
                assistantQueuedPrompts[i] = assistantQueuedPrompts[j] with { Slot = slot };
                assistantQueuedPrompts[j] = item with { Slot = other };
                RefreshQueuedMessages();
            }
            slot.Children.Clear();
            slot.Children.Add(AssistantMessageText(item.Text));
            slot.Children.Add(new WrapPanel { Children =
            {
                ActionButton("↑", () => Move(-1)), ActionButton("↓", () => Move(1)),
                ActionButton(Local("编辑","Edit"), () => EditQueuedMessage(item)),
                ActionButton(Local("取消排队","Remove from queue"), () =>
                {
                    if (!assistantQueuedPrompts.Remove(item)) return;
                    slot.Children.Clear();
                    slot.Children.Add(AssistantMessageText(Local("已取消","Cancelled")));
                    UpdateAssistantStatus();
                    UpdateAssistantActions();
                })
            } });
        }
    }

    /// <summary>Resume pending input once the previous operation yields the composer.</summary>
    private void ResumeAssistantQueue()
    {
        if (windowClosed || editingQueue || assistantCancel != null || suggestion.Children.Count != 0 ||
            assistantQueuedPrompts.Count == 0) return;
        // Snapshot the queue: lines arriving while this batch runs wait for the next one.
        var batch = assistantQueuedPrompts.ToArray();
        ClearQueuedMessages();
        var grants = batch[0].Grants;
        bool sameEndpoint = true, sameSelection = true;
        foreach (var item in batch.Skip(1))
        {
            grants &= item.Grants;
            sameEndpoint &= item.Endpoint == batch[0].Endpoint;
            sameSelection &= item.Selection == batch[0].Selection;
        }
        var prompt = string.Join("\n\n", batch.Select(item => item.Text));
        var queued = new QueuedBatch(grants, batch[0].Endpoint, batch[0].Position, batch[0].Selection,
            sameEndpoint, sameSelection, batch.Length > 1 ? batch.Select(item => item.Text).ToArray() : null);
        UpdateAssistantStatus();
        UpdateAssistantActions();
        _ = RunAssistantQueueAsync(prompt, queued, true);
    }

    /// <summary>Drain queued user fragments together at the next turn boundary.</summary>
    private async Task RunAssistantQueueAsync(string prompt, QueuedBatch? queued, bool alreadyShown)
    {
        if (windowClosed) return;
        var scope = ChatScope();
        long generation = assistantRunGeneration;
        await restoringChat;
        if (windowClosed || scope != ChatScope() || assistantCancel != null ||
            generation != assistantRunGeneration && activeChat == null) return;
        await RunAssistantOnceAsync(prompt, queued, alreadyShown);
        ResumeAssistantQueue();
    }

    /// <summary>Translate an edit operation for the assistant’s visible activity log.</summary>
    private static string EditLabel(string name) => name switch
    {
        "track_add" => Labels.Translate("ui.AssistantPanel.add_track", "Add track"),
        "track_set" => Labels.Translate("ui.AssistantPanel.set_mute", "Set mute"),
        "title_add" => Labels.Translate("ui.AssistantPanel.insert_title", "Insert title"),
        "marker_add" => Labels.Translate("ui.AssistantPanel.add_marker", "Add marker"),
        "bin_list" => Labels.Project,
        "bin_create_folder" => Labels.Translate("ui.MediaBrowser.new_folder", "New folder"),
        "bin_copy" => Labels.Translate("menu.edit.copy", "Copy"),
        "bin_move" => Labels.Translate("ui.ProjectBin.move_to_folder", "Move to folder"),
        "bin_remove_preview" => Labels.Translate("ui.ProjectBin.selected_items", "Selected items:"),
        "bin_remove" => Labels.Translate("ui.MediaBrowser.remove_from_project", "Remove from project"),
        "clip_place" or "clip_place_linked" => Labels.Translate("ui.AssistantPanel.place_media", "Place media"),
        "clip_move" => Labels.Translate("ui.AssistantPanel.move_clip", "Move clip"),
        "clip_trim" => Labels.Translate("ui.AssistantPanel.trim_clip", "Trim clip"),
        "clip_split" => Labels.Translate("ui.AssistantPanel.split_clip", "Split clip"),
        "clip_delete" => Labels.Translate("ui.AssistantPanel.remove_clip", "Remove clip"),
        "clip_slide" => Labels.Translate("ui.AssistantPanel.slide", "Slide"),
        "clip_slip" => Labels.Translate("ui.AssistantPanel.slip", "Slip"),
        "clip_speed" => Labels.Translate("ui.AssistantPanel.change_speed", "Change speed"),
        "clip_set" => Labels.Translate("ui.AssistantPanel.set_clip_state", "Set clip state"),
        "transition_remove" => Labels.Translate("ui.AssistantPanel.remove_transition", "Remove transition"),
        "adjustment_add" => Labels.Translate("ui.AssistantPanel.add_adjustment_layer", "Add adjustment layer"),
        "transition_add" => Labels.Translate("ui.AssistantPanel.add_transition", "Add transition"),
        "caption_track_add" => Labels.Translate("ui.AssistantPanel.add_caption_track", "Add caption track"),
        "caption_add" => Labels.Translate("ui.AssistantPanel.insert_caption", "Insert caption"),
        "caption_update" => Labels.Translate("ui.AssistantPanel.update_caption", "Update caption"),
        "caption_delete" => Labels.Translate("ui.AssistantPanel.remove_caption", "Remove caption"),
        "audio_gain" => Labels.Translate("ui.AssistantPanel.adjust_gain", "Adjust gain"),
        "audio_pan" => Labels.Translate("ui.AssistantPanel.adjust_pan", "Adjust pan"),
        "audio_fades" => Labels.Translate("ui.AssistantPanel.adjust_fades", "Adjust fades"),
        "effect_add" => Labels.Translate("ui.AssistantPanel.add_effect", "Add effect"),
        "effect_remove" => Labels.Translate("ui.AssistantPanel.remove_effect", "Remove effect"),
        "effect_enable" => Labels.Translate("ui.AssistantPanel.set_effect_state", "Set effect state"),
        "effect_set_param" => Labels.Translate("ui.AssistantPanel.set_parameter", "Set parameter"),
        "effect_keyframe" => Labels.Translate("ui.AssistantPanel.set_keyframe", "Set keyframe"),
        "undo" => Labels.Translate("ui.AssistantPanel.undo_last_edit", "Undo last edit"),
        _ => name
    };

    /// <summary>Coordinate context collection, tool execution, streamed updates and history for a single
    /// turn.</summary>
    private async Task RunAssistantOnceAsync(string prompt, QueuedBatch? queued, bool alreadyShown)
    {
        var scope = ChatScope();
        if (activeChat != null && chatScope != scope)
        {
            status.Text = Labels.Translate("ui.AssistantPanel.project_or_service_changed_select_a", "Project or service changed. Select a conversation or start a new one.");
            return;
        }
        var grants = Grants;
        long position = sequenceViewer.Position;
        if (queued is { } batch)
        {
            if (!batch.SameEndpoint || batch.Endpoint != assistantDisplayedEndpoint) { status.Text = Labels.AiConfig; return; }
            grants &= batch.Grants;
            if (!batch.SameSelection || batch.Selection != selectionRevision)
                grants &= ~(AssistantGrants.Frame | AssistantGrants.Shots | AssistantGrants.Autonomous | AssistantGrants.Speech | AssistantGrants.Suggest);
            position = batch.Position;
        }
        if (grants.HasFlag(AssistantGrants.Autonomous))
            grants |= AssistantGrants.Project | AssistantGrants.Media | AssistantGrants.Nodes | AssistantGrants.AnyFrame;
        autoEdit.IsEnabled = false;
        using var stop = new CancellationTokenSource();
        long generation = ++assistantRunGeneration;
        // Ignore callbacks after this run has been superseded.
        bool Current() => !windowClosed && assistantRunGeneration == generation;
        assistantCancel = stop;
        assistantFailure = null;
        assistantLastPrompt = grants.HasFlag(AssistantGrants.Autonomous) ? null : prompt;
        if (!alreadyShown)
        {
            conversation.Children.Add(AssistantBubble(true, AssistantMessageText(prompt)));
            question.Text = string.Empty;
        }
        var answerBlock = AssistantMessageText(Labels.AiBusy);
        answer = answerBlock;
        var calls = new List<string>();
        var log = ToolLog(calls);
        var reasoning = new ReasoningView();
        var reasoningTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(125) };
        int access = (int)grants;
        var prior = activeChat?.Turns ?? [];
        var continuation = activeChat == null ? new Assistant.Continuation() : assistantContinuation;
        string pending = Guid.NewGuid().ToString("N");
        string? id = activeChat?.Id;
        bool completed = false;
        Task<AssistantThread>? saving = null;
        long nextSave = Environment.TickCount64 + 1500;
        // Persist the visible state without waiting for the model to finish.
        void Checkpoint()
        {
            if (saving is not { IsCompletedSuccessfully: true } || Environment.TickCount64 < nextSave) return;
            nextSave = Environment.TickCount64 + 1500;
            string savedId = saving.Result.Id;
            var update = new AssistantTurn(prompt, answerBlock.Text == Labels.AiBusy ? "" : answerBlock.Text ?? "",
                calls.ToArray(), access, pending, reasoning.Snapshot(), queued?.Parts);
            saving = Task.Run(() => ChatStore(scope).Checkpoint(savedId, pending, update, continuation));
        }
        // Include the in-progress reply in the saved conversation.
        string WithPartial(string notice) => answerBlock.Text is { Length: > 0 } partial &&
            partial != Labels.AiBusy && partial != Labels.AiStopped
            ? partial + "\n\n" + notice : notice;
        // Update the tool activity display as individual calls finish.
        void ReportTool(string name, bool? ok)
        {
            if (!Current()) return;
            if (ok == null) calls.Add("?" + name);
            else if (calls.Count > 0) calls[^1] = (ok.Value ? "" : "!") + name;
            log.IsVisible = true;
            log.Header = Labels.Format("ui.AssistantPanel.tools_0", "Tools · {0}  ", calls.Count) + CallLine(calls[^1]);
            ((TextBlock)log.Content!).Text = string.Join("\n", calls.Select(CallLine));
            Checkpoint();
            ScrollAssistantToEnd();
        }
        conversation.Children.Add(AssistantBubble(false, new StackPanel
            { Spacing = 5, Children = { reasoning.Panel, log, answerBlock } }));
        UpdateAssistantEmptyState();
        UpdateAssistantSendButton(true);
        UpdateAssistantStatus();
        UpdateAssistantActions();
        ScrollAssistantToEnd();
        question.Focus();
        shareSpeech.IsEnabled = shareFrame.IsEnabled = shareAnyFrame.IsEnabled = shareShots.IsEnabled = allowEdit.IsEnabled =
            shareProject.IsEnabled = shareMedia.IsEnabled = shareNodes.IsEnabled = false;
        try
        {
            var settings = ReadAssistantSettings();
            // A config change outside Oak must not redirect a prompt already composed.
            if (settings.Endpoint.AbsoluteUri != assistantDisplayedEndpoint)
            {
                RefreshAssistantConfiguration();
                answerBlock.Text = Labels.AiConfig;
                return;
            }
            if (!string.IsNullOrWhiteSpace(assistantState.SessionModel)) settings = settings with { Model = assistantState.SessionModel };
            // Load media off the UI thread only on the first send after reopening a chat.
            if (continuation == null && id != null)
            {
                continuation = await Task.Run(() => ChatStore(scope).LoadContinuation(id, settings));
                if (!Current() || ChatScope() != scope) return;
                stop.Token.ThrowIfCancellationRequested();
            }
            assistantContinuation = continuation;
            using var service = new Assistant(settings, assistantTransport());
            service.ReasoningReceived += reasoning.Append;
            reasoningTimer.Tick += (_, _) =>
            {
                if (Current() && reasoning.Refresh()) Checkpoint();
            };
            reasoningTimer.Start();
            saving = Task.Run(() => ChatStore(scope).Append(id, new AssistantTurn(prompt, "", [], access, pending, PromptParts: queued?.Parts)));
            long revision = document.Revision, selectionAtSend = selectionRevision;
            var project = document;
            var active = selected;
            var generationProfiles = App.Smoke ? new GenerationSettings(null, null) : GenerationStore.Load(OakPaths.Current);
            bool canGenerate = generationProfiles.Image != null || generationProfiles.Video != null;
            AutonomousTools? host = null;
            bool auditing = false;
            var plans = new List<EditProposal>();
            var steps = new List<string>();
            bool renewed = false;
            while (true)
            {
                bool direct = grants.HasFlag(AssistantGrants.Autonomous);
                if (direct) grants |= AssistantGrants.Project | AssistantGrants.Media | AssistantGrants.Nodes | AssistantGrants.AnyFrame;
                bool overview = grants.HasFlag(AssistantGrants.Project);
                bool media = grants.HasFlag(AssistantGrants.Media);
                bool nodes = grants.HasFlag(AssistantGrants.Nodes);
                bool speech = grants.HasFlag(AssistantGrants.Speech);
                bool propose = !direct && overview && grants.HasFlag(AssistantGrants.Suggest);
                assistantLastPrompt = direct ? null : prompt;
                access = (int)grants;
                if (direct || propose) EnsureApplied();
                if (direct && active == null) { answerBlock.Text = Labels.Select; return; }
                if (host == null && active is Sequence sequence &&
                    (direct || canGenerate || grants.HasFlag(AssistantGrants.AnyFrame) || speech))
                {
                    host = new AutonomousTools(project, sequence, true, true,
                        () => Current() && !stop.IsCancellationRequested && document == project &&
                            selectionRevision == selectionAtSend && selected?.Id == sequence.Id &&
                            assistantDisplayedEndpoint == settings.Endpoint.AbsoluteUri,
                        edit => Change(edit)) { SpeechEnabled = speech };
                    var generationDestination = CurrentGenerationDestination();
                    host.EnableGeneration(generationProfiles,
                        Path.Combine(OakPaths.Current.Data, "generated"), async (profile, request, token) =>
                        {
                            byte[]? result = await ConfirmGeneration(profile, request, token);
                            if (result == null) stop.Cancel();
                            return result;
                        }, (target, token) => CaptureAssistantFrame(target, token, 1536), destination: async token =>
                        {
                            string? selected = await generationDestination.ResolveAsync(
                                !YoloEnabled, PickGenerationDestination, token);
                            if (selected == null) stop.Cancel();
                            if (Current()) RefreshGenerationDestination();
                            return selected;
                        }, saved: path =>
                        {
                            if (Current()) ShowGeneratedDestination(path);
                        });
                    host.ShowGenerated = async (target, token) =>
                    {
                        var frame = await CaptureAssistantFrame(target, token, 512);
                        if (!Current() || token.IsCancellationRequested) return;
                        var thumbnail = new Avalonia.Media.Imaging.Bitmap(new MemoryStream(frame.Png));
                        var picture = new Image { Source = thumbnail, MaxHeight = 220, Stretch = Stretch.Uniform };
                        picture.DetachedFromVisualTree += (_, _) => { picture.Source = null; thumbnail.Dispose(); };
                        conversation.Children.Insert(conversation.Children.Count - 1, AssistantBubble(false, picture));
                        ScrollAssistantToEnd();
                    };
                }
                if (host != null) host.SpeechEnabled = speech;
                if (direct && host != null && !auditing)
                {
                    auditing = true;
                    var audit = AssistantMessageText(Labels.Translate("ui.AssistantPanel.autonomous_edit_no_changes_yet", "Autonomous edit · no changes yet"));
                    conversation.Children.Insert(conversation.Children.Count - 1, AssistantBubble(false, audit));
                    host.Edited += name =>
                    {
                        steps.Add(CallLabel(name));
                        audit.Text = Labels.Format("ui.AssistantPanel.0_edits_undo_one_step_at", "{0} edits · undo one step at a time", steps.Count) +
                            "\n" + string.Join(" → ", steps);
                        ScrollAssistantToEnd();
                    };
                }
                Action<string, System.Text.Json.Nodes.JsonObject>? resolve = null;
                if (propose)
                {
                    if (active == null) { answerBlock.Text = Labels.Select; return; }
                    var tracks = project.Tracks(active.Value.Id);
                    resolve = (name, args) => plans.Add(EditProposal.Resolve(active.Value, tracks, name, args, plans));
                }
                bool accessGranted = false;
                // Ask for missing context access and return the user’s decision to the tool loop.
                async Task<bool> RequestAccess(AssistantGrants requested, CancellationToken token)
                {
                    requested = AssistantAccessScope(requested);
                    if (requested == AssistantGrants.None || !Current() || token.IsCancellationRequested) return false;
                    var choice = await ConfirmAssistantAccess(requested, token);
                    if (choice == AssistantAccessChoice.Denied || !Current() || token.IsCancellationRequested) return false;
                    if (choice == AssistantAccessChoice.Always) RememberAssistantAccess(requested);
                    grants |= requested;
                    access = (int)grants;
                    accessGranted = true;
                    Checkpoint();
                    return true;
                }
                var (frames, frameNotices) = await AssistantFrames(grants, position, stop.Token, direct, settings);
                if (!Current()) return;
                if (frameNotices.Count != 0)
                {
                    var notice = AssistantMessageText(string.Join("\n", frameNotices));
                    notice.Foreground = assistantMutedBrush;
                    conversation.Children.Insert(conversation.Children.Count - 1, AssistantBubble(false, notice));
                    ScrollAssistantToEnd();
                }
                if (assistantDisplayedEndpoint != settings.Endpoint.AbsoluteUri) { answerBlock.Text = Labels.AiConfig; return; }
                // Fetch requested preview data under the current run’s access settings.
                Task<AssistantFrame> Inspect(AssistantPreview target, CancellationToken token) => CaptureAssistantFrame(target, token);
                var permissions = new AssistantPermissions(grants, RequestAccess, direct ? null : host, YoloEnabled);
                var environment = AssistantEnvironment.Describe(project, active, position, grants);
                string requestPrompt = renewed ? AssistantAccessPrompt(prompt, grants, steps) : prompt;
                var text = await TypeAnswer(delta => service.AskAsync(requestPrompt, overview, media, project.AssistantRead,
                    stop.Token, resolve, nodes, extended: true, delta: delta, frames: frames,
                    autonomous: direct ? host : null, preview: active != null ? Inspect : null,
                    history: prior, toolStatus: ReportTool, permissions: permissions, environment: environment,
                    continuation: continuation), answerBlock, Current, stop.Token, Checkpoint);
                if (!Current()) return;
                if (accessGranted && !stop.IsCancellationRequested)
                {
                    if (text.Length != 0) answerBlock.Text = text;
                    renewed = true;
                    continue;
                }
                if (!stop.IsCancellationRequested)
                {
                    if (plans.Count != 0) ShowSuggestion(plans, revision, selectionAtSend);
                    answerBlock.Text = text;
                    completed = true;
                }
                else
                {
                    answerBlock.Text = WithPartial(Labels.AiStopped);
                    answerBlock.Foreground = assistantMutedBrush;
                }
                break;
            }
        }
        catch (Exception ex)
        {
            if (!Current()) return;
            var failure = AssistantChat.Classify(ex, stop.IsCancellationRequested);
            if (failure.Kind == AssistantFailureKind.Stopped)
            {
                answerBlock.Text = WithPartial(Labels.AiStopped);
                answerBlock.Foreground = assistantMutedBrush;
            }
            else
            {
                assistantFailure = failure;
                answerBlock.Text = WithPartial(AssistantFailureMessage(failure));
                if ((grants & (AssistantGrants.Frame | AssistantGrants.AnyFrame | AssistantGrants.Shots)) != 0 &&
                    failure.Kind == AssistantFailureKind.Api)
                    answerBlock.Text += Labels.Translate("ui.AssistantPanel.check_whether_the_model_accepts_images", " Check whether the model accepts images.");
                answerBlock.Foreground = assistantErrorBrush;
            }
        }
        finally
        {
            reasoningTimer.Stop();
            if (Current()) reasoning.Finish();
            if (assistantRunGeneration == generation)
            {
                if (calls.LastOrDefault() is { } last && last.StartsWith('?')) ReportTool(last[1..], false);
                if (saving != null)
                {
                    try
                    {
                        var draft = await saving;
                        var turn = new AssistantTurn(prompt, answerBlock.Text ?? "", calls.ToArray(), access,
                            completed ? null : pending, reasoning.Snapshot(), queued?.Parts);
                        var saved = await Task.Run(() => ChatStore(scope).Checkpoint(draft.Id, pending, turn, continuation));
                        if (Current() && ChatScope() == scope)
                        {
                            activeChat = saved;
                            chatScope = scope;
                        }
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or
                        InvalidDataException or KeyNotFoundException or System.Text.Json.JsonException)
                    {
                        ReportActivity(Labels.Translate("ui.AssistantPanel.chat_could_not_be_saved", "Chat could not be saved."), Notice.Error);
                    }
                }
                assistantCancel = null;
                if (!windowClosed)
                {
                    autoEdit.IsEnabled = true;
                    UpdateEditGrant();
                    shareSpeech.IsEnabled = shareFrame.IsEnabled = shareAnyFrame.IsEnabled = shareShots.IsEnabled = shareProject.IsEnabled = shareMedia.IsEnabled = shareNodes.IsEnabled = question.IsEnabled = true;
                    UpdateAssistantEmptyState();
                    UpdateAssistantSendButton(false);
                    UpdateAssistantStatus();
                    UpdateAssistantActions();
                    UpdateAssistantContextSummary();
                    ScrollAssistantToEnd();
                }
            }
        }
    }
}
