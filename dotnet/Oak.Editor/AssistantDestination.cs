using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Oak.Application;

internal sealed partial class Workspace
{
    private TextBlock generationDestinationPath = null!;
    private bool generationDestinationPicking;

    private GenerationDestination CurrentGenerationDestination() =>
        new(OakPaths.Current, ChatScope().Project, Path.Combine(OakPaths.Current.Data, "generated"));

    private void RefreshGenerationDestination()
    {
        if (generationDestinationPath == null) return;
        string? selected = CurrentGenerationDestination().Get();
        generationDestinationPath.Text = selected ?? Labels.Translate("ai.generation.destination.unset",
            Local("未设置 · 首次生成前选择", "Not set · choose before first generation"));
        ToolTip.SetTip(generationDestinationPath, selected ?? Labels.Translate("ai.generation.destination.default",
            Local("YOLO 未设置目录时使用：", "With YOLO and no selected folder, use: ")) +
            Path.Combine(OakPaths.Current.Data, "generated"));
    }

    private async Task ChooseGenerationDestination()
    {
        try
        {
            var destination = CurrentGenerationDestination();
            if (await PickGenerationDestination(default) is not { } selected || windowClosed) return;
            destination.Set(selected);
            RefreshGenerationDestination();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            status.Text = Labels.Translate("ai.generation.destination.failed",
                Local("无法保存生成素材目录。", "Could not save the generated media folder.")) + " " + error.Message;
        }
    }

    private async Task<string?> PickGenerationDestination(CancellationToken token)
    {
        if (generationDestinationPicking || windowClosed) return null;
        generationDestinationPicking = true;
        try
        {
            token.ThrowIfCancellationRequested();
            string title = Labels.Translate("ai.generation.destination.title",
                Local("选择图片和视频生成素材目录", "Choose a folder for generated images and videos"));
            using var folder = (await StorageProvider.OpenFolderPickerAsync(new()
                { Title = title, AllowMultiple = false })).FirstOrDefault();
            token.ThrowIfCancellationRequested();
            if (folder == null) return null;
            return folder.TryGetLocalPath() ?? throw new IOException(Labels.LocalOnly);
        }
        finally { generationDestinationPicking = false; }
    }

    private void ShowGeneratedDestination(string path)
    {
        if (windowClosed || conversation.Children.Count == 0) return;
        string label = Labels.Translate("ai.generation.destination.saved",
            Local("生成素材已保存到：", "Generated media saved to:"));
        var notice = AssistantMessageText(label + "\n" + path);
        notice.Foreground = assistantMutedBrush;
        conversation.Children.Insert(conversation.Children.Count - 1, AssistantBubble(false, notice));
        ScrollAssistantToEnd();
    }
}
