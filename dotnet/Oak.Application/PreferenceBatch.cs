namespace Oak.Application;

/// <summary>Stage validated preference files beside their targets. Keep the original files
/// until every rename and the final activation have succeeded.</summary>
public static class PreferenceBatch
{
    public static void Publish(string config, Action<string> prepare, Action activate)
    {
        Directory.CreateDirectory(config);
        string stage = Path.Combine(config, ".apply-" + Guid.NewGuid().ToString("N"));
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(stage);
        else Directory.CreateDirectory(stage, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var changed = new Stack<(string Target, string? Backup)>();
        bool retain = false;
        try
        {
            prepare(stage);
            foreach (var file in Directory.GetFiles(stage).Order(StringComparer.Ordinal))
            {
                string target = Path.Combine(config, Path.GetFileName(file));
                if (new FileInfo(target).LinkTarget != null) throw new IOException(target);
                string? backup = null;
                if (File.Exists(target))
                {
                    backup = Path.Combine(stage, Guid.NewGuid().ToString("N"));
                    File.Replace(file,target,backup);
                }
                else File.Move(file,target);
                changed.Push((target,backup));
            }
            activate();
        }
        catch (Exception error)
        {
            var failures = new List<Exception> { error };
            while (changed.TryPop(out var entry))
            {
                try
                {
                    if (entry.Backup != null) File.Move(entry.Backup,entry.Target,true);
                    else File.Delete(entry.Target);
                }
                catch (Exception ex) { failures.Add(ex); }
            }
            if (failures.Count == 1) throw;
            retain = true;
            throw new AggregateException("Check preference backups in " + stage, failures);
        }
        finally
        {
            if (!retain)
            {
                try { Directory.Delete(stage,true); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Console.Error.WriteLine(e.Message); }
            }
        }
    }
}
