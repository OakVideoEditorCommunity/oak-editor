using Oak.Application;
using Quercus;

internal sealed partial class Workspace
{
    private static string LastLibrary => Path.Combine(WorkspaceState, "last-library");

    /// <summary>Remember the library for the next launch.</summary>
    private static void RememberLibrary(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(LastLibrary)!);
        string temporary = LastLibrary + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temporary, Path.GetFullPath(path));
            File.Move(temporary, LastLibrary, true);
        }
        finally { File.Delete(temporary); }
    }

    /// <summary>Start the requested project workflow.</summary>
    internal async Task StartProject(string[]? args)
    {
        if (args is ["--open-ove", var path])
        {
            await (opening = OpenLocalProject(path));
            return;
        }
        if (args is ["--library-stdin", "--new-project"])
        {
            opening = NewProjectFromHandoff();
            await opening;
            return;
        }
        if (args is ["--new-project" or "--open-project" or "--open-library"])
        {
            Try(() => ProjectCommand(args[0]));
            if (args[0] == "--new-project" && opening != null) await opening;
            return;
        }
        await RestoreLibrary();
    }

    private Action<System.Diagnostics.ProcessStartInfo, LibraryTarget?> launchProject = (start, target) =>
    {
        using var process = System.Diagnostics.Process.Start(start) ?? throw new IOException(Labels.NoData);
        if (target == null) return;
        using var output = new BinaryWriter(process.StandardInput.BaseStream);
        target.Verify();
        target.WriteLocation(output);
        output.Write(target.Identity.Volume);
        output.Write(target.Identity.File);
        output.Flush();
    };

    /// <summary>Handle project commands according to whether an editor is open.</summary>
    private void ProjectCommand(string command)
    {
        if (document == null)
        {
            if (command == "--new-project") opening = NewProject();
            else Pick(command == "--open-project" ? Operation.Open : Operation.Library);
            return;
        }
        // Undo and GPU lifetime are process-wide. Keep each project isolated.
        var start = ProjectEditorProcess();
        if (command == "--new-project" && targetLibrary != null)
        {
            start.RedirectStandardInput = true;
            start.ArgumentList.Add("--library-stdin");
        }
        start.ArgumentList.Add(command);
        launchProject(start, command == "--new-project" ? targetLibrary : null);
    }

    /// <summary>Continue project creation handed off by another instance.</summary>
    private async Task NewProjectFromHandoff()
    {
        try
        {
            string path;
            (ulong Volume, ulong File) expected;
            using (var input = new BinaryReader(Console.OpenStandardInput()))
            {
                path = input.ReadString();
                expected = (input.ReadUInt64(), input.ReadUInt64());
            }
            if (path.StartsWith("quercusdb+pg://", StringComparison.Ordinal))
            {
                var target = new LibraryTarget(PostgresLibrary.Parse(path));
                await ConnectRemote(target);
            }
            else
            {
                if (!Path.IsPathFullyQualified(path)) throw new IOException(Labels.LocalOnly);
                LibraryTarget.VerifyExpected(path, expected);
                await LoadLibrary(path, remember: false);
                if (targetLibrary?.Identity != expected) throw new IOException(Labels.LocalOnly);
            }
            if (targetLibrary != null) await NewProject();
        }
        catch (Exception error) { status.Text = error.Message; }
    }

    /// <summary>Restore the creation target before presenting the form.</summary>
    private async Task RestoreNewProjectLibrary()
    {
        if (picking || document != null || targetLibrary != null) return;
        if (preferences.StartWithPostgres)
        {
            ConnectRemoteLibrary();
            return;
        }
        picking = true;
        menu.IsEnabled = shellBody.IsEnabled = false;
        try
        {
            if (File.Exists(LastLibrary))
            {
                string path = Oak.Application.OakPaths.Current.ResolveRemembered(File.ReadAllText(LastLibrary));
                if (!Path.IsPathFullyQualified(path)) throw new IOException(Labels.LocalOnly);
                if (File.Exists(path))
                {
                    await LoadLibrary(Path.GetFullPath(path), remember: false);
                    return;
                }
            }
            string fileName = Environment.GetEnvironmentVariable("QUERCUS_CONFIG_DIR") is { Length: > 0 } root
                ? Path.Combine(root, "library.db") : Oak.Application.OakPaths.Current.Library;
            if (!Path.IsPathFullyQualified(fileName)) throw new IOException(Labels.LocalOnly);
            if (!File.Exists(fileName)) await Task.Run(() => EditorSession.CreateEmptyLibrary(fileName));
            await LoadLibrary(fileName);
        }
        catch (Exception error) { status.Text = error.Message; }
        finally { picking = false; menu.IsEnabled = shellBody.IsEnabled = true; }
    }

    /// <summary>Prepare a separate editor process.</summary>
    internal static System.Diagnostics.ProcessStartInfo EditorProcess()
    {
        var start = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!)
            { UseShellExecute = false, CreateNoWindow = true };
        if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(Environment.GetCommandLineArgs()[0]);
        return start;
    }

    /// <summary>Launch the editor with project-specific arguments.</summary>
    private static System.Diagnostics.ProcessStartInfo ProjectEditorProcess()
    {
        var start = EditorProcess();
        if (App.SdrPreview) start.ArgumentList.Add("--sdr-preview");
        if (App.NoOpenFx) start.ArgumentList.Add("--no-ofx");
        else if (App.UseOpenFxWorker) start.ArgumentList.Add("--ofx-worker");
        return start;
    }

    /// <summary>Reopen a previous library when available.</summary>
    internal async Task RestoreLibrary(bool useDefault = false, string? explicitPath = null)
    {
        if (picking || document != null) return;
        // The explicit default command must always reach the local SQLite
        // database, even when a remote server is unavailable.
        if (explicitPath == null && !useDefault && preferences.StartWithPostgres)
        {
            ConnectRemoteLibrary();
            return;
        }
        picking = true;
        menu.IsEnabled = shellBody.IsEnabled = false;
        try
        {
            if (explicitPath != null)
            {
                await LoadLibrary(explicitPath);
                return;
            }
            if (useDefault)
            {
                // An explicit reset ignores both the last picker choice and
                // Rust's SqlitePath override. Leave engine preferences intact.
                string fileName = Environment.GetEnvironmentVariable("QUERCUS_CONFIG_DIR") is { Length: > 0 } root
                    ? Path.Combine(root, "library.db") : Oak.Application.OakPaths.Current.Library;
                if (!Path.IsPathFullyQualified(fileName)) throw new IOException(Labels.LocalOnly);
                if (!File.Exists(fileName)) await Task.Run(() => EditorSession.CreateEmptyLibrary(fileName));
                await LoadLibrary(fileName);
                return;
            }
            try
            {
                if (File.Exists(LastLibrary) && await TryLoad(Oak.Application.OakPaths.Current.ResolveRemembered(File.ReadAllText(LastLibrary)))) return;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { status.Text = error.Message; }
            var start = EditorProcess();
            start.RedirectStandardOutput = true;
            start.ArgumentList.Add("--sqlite-location");
            using var process = System.Diagnostics.Process.Start(start) ?? throw new IOException(Labels.NoData);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            string encoded;
            try
            {
                encoded = await process.StandardOutput.ReadToEndAsync(timeout.Token);
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                if (!process.HasExited) process.Kill();
                return;
            }
            if (process.ExitCode != 0 || encoded.Length == 0) return;
            string file = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(encoded[1..]));
            if (encoded[0] == 'D' && Environment.GetEnvironmentVariable("QUERCUS_CONFIG_DIR") == null &&
                await TryLoad(Oak.Application.OakPaths.Current.Library)) return;
            await TryLoad(file);

            // Only attempt restoration for an existing absolute path.
            async Task<bool> TryLoad(string path)
            {
                if (!Path.IsPathFullyQualified(path) || !File.Exists(path)) return false;
                try { await LoadLibrary(Path.GetFullPath(path), remember: false); return true; }
                catch (Exception error) { status.Text = error.Message; return false; }
            }
        }
        catch (Exception error) { status.Text = error.Message; }
        finally { picking = false; menu.IsEnabled = shellBody.IsEnabled = true; }
    }
}
