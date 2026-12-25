using Quercus;

namespace Oak.Application;

public sealed partial class ProjectDocument
{
    public ProjectSettings Settings => session.ReadSettings();
    private ProjectSettings? approvedSettings;

    public void ApplySettings(ProjectSettings settings)
    {
        settings.Validate();
        if (workers.Any(t => !t.IsCompleted))
            throw new InvalidOperationException("Wait for active renders and exports before changing color settings");
        Change(() => session.ApplySettings(settings));
        approvedSettings = settings;
    }

    public string CacheDirectory(string fallback) => CacheDirectory(() => fallback);

    public string CacheDirectory(Func<string> fallback)
    {
        string? root = approvedSettings switch
        {
            { CacheMode: 1 } when SavedPath is { } path => Path.GetDirectoryName(path)!,
            { CacheMode: 2 } custom => custom.CachePath,
            _ => null
        };
        return root == null ? fallback() : Path.Combine(root, "oak");
    }
}
