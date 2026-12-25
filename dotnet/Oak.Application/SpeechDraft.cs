namespace Oak.Application;

/// <summary>Downloaded files stay cached. Only confirming Preferences switches the active model.</summary>
public sealed class SpeechDraft
{
    private readonly SpeechService service;
    public SpeechDraft() : this(SpeechService.Default) { }
    internal SpeechDraft(SpeechService service) => this.service = service;
    public string? Selected { get; set; }
    public void Save()
    {
        if (Selected is { } path && path != service.ModelPath)
            service.Configure(path, service.Language);
    }
}
