using System.Text;
using Avalonia.Controls;
using Avalonia.Media;
using Oak.Application;
using Quercus;

internal sealed partial class Workspace
{
    private readonly CheckBox shareFrame = new()
    {
        Content = new TextBlock { Text = Labels.Translate("ui.AssistantVision.send_the_sequence_frame_at_the", "Send the sequence frame at the playhead"), TextWrapping = TextWrapping.Wrap }
    };
    private readonly CheckBox shareShots = new()
    {
        Content = new TextBlock { Text = Labels.Translate("ui.AssistantVision.send_sequence_shot_samples_up_to", "Send sequence shot samples (up to 8 frames)"), TextWrapping = TextWrapping.Wrap }
    };
    private bool loadingGrants;
    private string? loadedGrantsEndpoint;
    private static string GrantDirectory => Path.Combine(OakPaths.Current.Config, "assistant-context");
    private AssistantGrants Grants =>
        (shareProject.IsChecked == true ? AssistantGrants.Project : 0) |
        (shareMedia.IsChecked == true ? AssistantGrants.Media : 0) |
        (shareNodes.IsChecked == true ? AssistantGrants.Nodes : 0) |
        (allowEdit.IsChecked == true ? AssistantGrants.Suggest : 0) |
        (shareFrame.IsChecked == true ? AssistantGrants.Frame : 0) |
        (shareAnyFrame.IsChecked == true ? AssistantGrants.AnyFrame : 0) |
        (shareShots.IsChecked == true ? AssistantGrants.Shots : 0) |
        (autoEdit.IsChecked == true ? AssistantGrants.Autonomous : 0) |
        (shareSpeech.IsChecked == true ? AssistantGrants.Speech : 0);

    private void LoadGrants(string? endpoint)
    {
        loadingGrants = true;
        var value = AssistantGrants.None;
        try
        {
            // A new service must drop YOLO, pending prompts and stale requests
            // before its own grants are loaded.
            if (loadedGrantsEndpoint != endpoint)
            {
                loadedGrantsEndpoint = endpoint;
                ResetAssistantEndpointState();
            }
            if (!App.Smoke && endpoint != null) value = AssistantContext.Read(GrantDirectory, endpoint);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { status.Text = ex.Message; }
        finally
        {
            autoEdit.IsChecked = value.HasFlag(AssistantGrants.Autonomous);
            shareProject.IsChecked = value.HasFlag(AssistantGrants.Project);
            shareMedia.IsChecked = value.HasFlag(AssistantGrants.Media);
            shareNodes.IsChecked = value.HasFlag(AssistantGrants.Nodes);
            allowEdit.IsChecked = value.HasFlag(AssistantGrants.Suggest) && shareProject.IsChecked == true;
            shareFrame.IsChecked = value.HasFlag(AssistantGrants.Frame);
            shareAnyFrame.IsChecked = value.HasFlag(AssistantGrants.AnyFrame);
            shareShots.IsChecked = value.HasFlag(AssistantGrants.Shots);
            shareSpeech.IsChecked = value.HasFlag(AssistantGrants.Speech);
            loadingGrants = false;
            UpdateAssistantContextSummary();
        }
    }

    private void SaveGrants()
    {
        UpdateAssistantContextSummary();
        if (App.Smoke || loadingGrants || assistantDisplayedEndpoint is not { } endpoint) return;
        try { AssistantContext.Write(GrantDirectory, endpoint, Grants); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { status.Text = ex.Message; }
    }

    // Render from the same sequence graph as the viewer, without seeking it,
    // taking a screen capture, or persisting frames to the user's filesystem.
    private async Task<(List<AssistantFrame> Frames, List<string> Notices)> AssistantFrames(
        AssistantGrants grants, long playhead, CancellationToken token, bool autonomous, AiSettings settings)
    {
        var frames = new List<AssistantFrame>();
        var notices = new List<string>();
        if ((grants & (AssistantGrants.Frame | AssistantGrants.Shots)) == 0) return (frames, notices);
        if (selected is not Sequence seq)
        {
            notices.Add(Labels.Translate("ui.AssistantVision.no_sequence_selected_sequence_images_skipped", "No sequence selected; sequence images skipped."));
            return (frames, notices);
        }
        var project = document;
        long revision = project.Revision, selectionStamp = selectionRevision;
        long length = FrameTime.Count(project.Length(seq.Id), seq.FrameRate);
        if (length == 0)
        {
            notices.Add(Labels.Translate("ui.AssistantVision.empty_sequence_sequence_images_skipped", "Empty sequence; sequence images skipped."));
            return (frames, notices);
        }
        var indices = new List<long>();
        if (grants.HasFlag(AssistantGrants.Frame))
        {
            if (playhead >= 0 && playhead < length) indices.Add(playhead);
            else notices.Add(Labels.Translate("ui.AssistantVision.playhead_outside_sequence_current_frame_skipped", "Playhead outside sequence; current frame skipped."));
        }
        if (grants.HasFlag(AssistantGrants.Shots))
        {
            var samples = AssistantContext.Samples(project.Tracks(seq.Id), seq.FrameRate);
            var valid = samples.Where(index => index >= 0 && index < length).ToArray();
            if (samples.Length == 0)
                notices.Add(Labels.Translate("ui.AssistantVision.no_visible_clips_shot_samples_skipped", "No visible clips; shot samples skipped."));
            else if (valid.Length != samples.Length)
                notices.Add(Labels.Translate("ui.AssistantVision.out_of_range_shot_samples_skipped", "Out-of-range shot samples skipped."));
            indices.AddRange(valid);
        }
        var samplesToSend = indices.Distinct().Take(settings.FrameLimit).ToArray();
        foreach (var index in samplesToSend)
        {
            token.ThrowIfCancellationRequested();
            int limit = index == playhead && grants.HasFlag(AssistantGrants.Frame) ? 768 : 448;
            try
            {
                frames.Add(await CaptureAssistantFrame(new AssistantPreview(seq.Id, index, seq.FrameRate, seq.Width, seq.Height)
                    { BatchSize = samplesToSend.Length, RequestBudgetMiB = settings.RequestBudgetMiB }, token, limit));
            }
            catch (InvalidOperationException) when (autonomous && document == project &&
                selectionStamp == selectionRevision && project.Revision != revision)
            {
                // The first model request will include the change notification.
                // Never mix pre-edit samples with the current sequence.
                frames.Clear();
                notices.Add(Labels.Translate("ui.AssistantVision.timeline_updated_outdated_frames_skipped", "Timeline updated. Outdated frames skipped."));
                break;
            }
            if (document != project || project.Revision != revision || selectionStamp != selectionRevision)
                throw new InvalidOperationException(Labels.AiStale);
        }
        return (frames, notices);
    }

    private async Task<AssistantFrame> CaptureAssistantFrame(AssistantPreview target, CancellationToken token, int limit = 768)
    {
        var project = document;
        long revision = project.Revision, selectionStamp = selectionRevision;
        double scale = Math.Min(1, (double)limit / Math.Max(target.Width, target.Height));
        // Reserve enough space for PNG overhead and base64 even on noisy frames.
        if (target.RequestBudgetMiB is int mib)
        {
            // RGBA pixels need four bytes before Base64 expansion. Leave room for PNG metadata.
            double pngBudget = Math.Min(2_000_000, (mib - 0.5) * 1024d * 1024 * 0.75 / target.BatchSize);
            scale = Math.Min(scale, Math.Sqrt(pngBudget * 0.92 / 4 / target.Width / target.Height));
        }
        int Size(int n) => Math.Max(2, (int)Math.Round(n * scale / 2) * 2);
        var time = new Rational(checked(target.Index * target.Rate.Denominator), target.Rate.Numerator);
        var frame = await project.RenderAsync(target.Viewer, time, Size(target.Width), Size(target.Height), token);
        token.ThrowIfCancellationRequested();
        if (document != project || project.Revision != revision || selectionStamp != selectionRevision)
            throw new InvalidOperationException(Labels.AiStale);
        if (frame.IsPq) frame = EditorSession.MapToSdr(frame, new float[frame.Pixels.Length]);
        using var bitmap = ThumbnailLayer.Create(frame);
        using var bytes = new MemoryStream();
        bitmap.Save(bytes, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        return new(Timecode.Format(target.Index, target.Rate), bytes.ToArray());
    }

    // Network reads may complete off the dispatcher. Coalesce into UI ticks
    // and accelerate long bursts without splitting a UTF-16 surrogate pair.
    private async Task<string> TypeAnswer(Func<Action<string>, Task<string>> send,
        SelectableTextBlock block, Func<bool> current, CancellationToken token, Action? checkpoint = null)
    {
        var received = new StringBuilder();
        void Append(string part) { lock (received) received.Append(part); }
        var request = send(Append);
        int shown = 0;
        string? final = null;
        while (true)
        {
            if (request.IsCompleted && final == null)
            {
                try { final = await request; }
                catch
                {
                    // A provider may fail after already streaming useful progress.
                    // Keep even the characters the typewriter has yet to paint.
                    lock (received)
                        if (current() && received.Length != 0) block.Text = received.ToString();
                    throw;
                }
                lock (received) received.Clear().Append(final);
                if (shown >= final.Length) return final;
            }
            if (!current() || token.IsCancellationRequested) return await request;
            string? text = null;
            lock (received)
            {
                if (shown < received.Length)
                {
                    shown += Math.Max(1, (received.Length - shown + 7) / 8);
                    if (shown < received.Length && char.IsHighSurrogate(received[shown - 1])) shown++;
                    text = received.ToString(0, shown);
                }
            }
            if (text != null)
            {
                block.Text = text;
                checkpoint?.Invoke();
                ScrollAssistantToEnd();
            }
            if (final != null && shown == final.Length) return final;
            await Task.Delay(18);
        }
    }
}
