using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Oak.Application;

internal sealed partial class Workspace
{
    /// <summary>Translate a provider failure into actionable generation feedback.</summary>
    private static string GenerationError(string code) => code switch
    {
        "import" => Labels.Translate("ui.AssistantGeneration.media_returned_but_import_did_not", "Media returned but import did not finish. Check the project and disk space before paying for another request."),
        "timeout" => Labels.Translate("ui.AssistantGeneration.generation_timed_out_check_the_provider", "Generation timed out. Check the provider before retrying."),
        "network" => Labels.Translate("ui.AssistantGeneration.cannot_reach_the_generation_service_check", "Cannot reach the generation service. Check network and endpoint."),
        "response" => Labels.Translate("ui.AssistantGeneration.cannot_read_generated_media_check_the", "Cannot read generated media. Check the API protocol and format."),
        "parameters" => Labels.Translate("ui.AssistantGeneration.check_the_generation_model_reference_frame", "Check the generation model, reference frame and dimensions."),
        "HTTP 401" or "HTTP 403" => code + Labels.Translate("ui.AssistantGeneration.check_generation_api_key_region_and", " · Check generation API key, region and model access."),
        "HTTP 429" => Labels.Translate("ui.AssistantGeneration.http_429_generation_rate_limited_check", "HTTP 429 · Generation rate limited. Check quota."),
        "HTTP 400" or "HTTP 422" => code + Labels.Translate("ui.AssistantGeneration.check_generation_model_size_and_reference", " · Check generation model, size and reference image."),
        "HTTP 404" => Labels.Translate("ui.AssistantGeneration.http_404_check_generation_endpoint_and", "HTTP 404 · Check generation endpoint and model name."),
        _ => Labels.Translate("ui.AssistantGeneration.generation_failed_check_the_provider_s", "Generation failed. Check the provider’s job history.") +
            (code.StartsWith("HTTP ", StringComparison.Ordinal) ? " " + code : "")
    };

    /// <summary>Show the proposed generation and import before incurring a service charge.</summary>
    private async Task<byte[]?> ConfirmGeneration(GenerationProfile profile, GenerationRequest request,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var adjusted = GenerationClient.OutputSize(profile, request);
        if (!await ApproveGeneration(profile, request, adjusted, token)) return null;
        token.ThrowIfCancellationRequested();
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
            { Timeout = TimeSpan.FromMinutes(10) };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(30));
        return await new GenerationClient(http).GenerateAsync(profile, adjusted, timeout.Token);
    }

    /// <summary>Resolve automatic confirmation or ask for an explicit decision.</summary>
    private async Task<bool> ApproveGeneration(GenerationProfile profile, GenerationRequest request,
        GenerationRequest adjusted, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (YoloEnabled) return true;
        var submit = new Button { Content = Labels.Translate("ui.AssistantGeneration.generate_and_import", "Generate and import"), Tag = "generate-confirm" };
        var decline = new Button { Content = Labels.Discard, IsCancel = true };
        var body = new StackPanel { Margin = new Thickness(16), Spacing = 10 };
        // Add a labelled request detail to the approval view.
        void Line(string value) => body.Children.Add(new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap });
        Line(new Uri(profile.BaseUrl).Authority + " · " + profile.Model);
        if (adjusted != request)
            Line(Labels.Format("ui.AssistantGeneration.requested_0_1_exceeds_model_limits", "Requested {0} × {1} exceeds model limits. Output size follows.", request.Width, request.Height));
        request = adjusted;
        Line($"{request.Width} × {request.Height}" + (request.Video ? $" · {request.Seconds} s" : ""));
        Line(request.Prompt);
        using var preview = request.Reference == null ? null : new Bitmap(new MemoryStream(request.Reference));
        if (preview != null)
        {
            Line(Labels.Translate("ui.AssistantGeneration.also_send_this_reference_frame", "Also send this reference frame"));
            body.Children.Add(new Image { Source = preview, Height = 165, Stretch = Stretch.Uniform });
        }
        Line(Labels.Translate("ui.AssistantGeneration.charges_may_apply_stopping_locally_may", "Charges may apply. Stopping locally may not cancel provider billing."));
        body.Children.Add(Row(submit, decline));
        var dialog = new Oak.Views.AssistantGenerationView { DataContext = new Oak.Views.DialogHeading(request.Video ? Labels.Translate("ui.AssistantGeneration.generate_video", "Generate video") : Labels.Translate("ui.AssistantGeneration.generate_image", "Generate image")), MaxHeight = Math.Max(360, Bounds.Height - 40), Background = Panels.Surface };
        dialog.Scroller.Content = body;
        submit.Click += (_, _) => dialog.Close(true);
        decline.Click += (_, _) => dialog.Close(false);
        using var registration = token.Register(() => Dispatcher.UIThread.Post(() =>
        {
            if (dialog.IsVisible) dialog.Close(false);
        }));
        return await dialog.ShowDialog<bool>(this);
    }
}
