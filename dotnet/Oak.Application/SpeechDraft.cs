namespace Oak.Application;

/// <summary>Downloaded files stay cached. Only confirming Preferences switches the active model.</summary>
public sealed class SpeechDraft
{
    private readonly SpeechService service;
    /// <summary>Edit preferences for the default recognition service.</summary>
    public SpeechDraft() : this(SpeechService.Default) { }
    /// <summary>Bind a draft to an isolated recognition service.</summary>
    internal SpeechDraft(SpeechService service) => this.service = service;
    public string? Selected { get; set; }
    /// <summary>Commit a model selection only if it changed.</summary>
    public void Save()
    {
        if (Selected is { } path && path != service.ModelPath)
            service.Configure(path, service.Language);
    }
}
