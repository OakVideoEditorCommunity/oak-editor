using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Oak.Application;
using Quercus;

internal sealed partial class Workspace
{
    // Only the password-free address may be written to preferences.
    /// <summary>Offer manual PostgreSQL and managed service connections.</summary>
    private void ConnectRemoteLibrary()
    {
        if (picking || document != null) return;
        var dialog = new Oak.Views.PostgresLibraryView { DataContext = new Oak.Views.RemoteLibraryModel() };
        var password = dialog.Password;
        var address = dialog.Address;
        address.Text = preferences.PostgresBookmark;
        var remember = dialog.Remember;
        bool saved = false;
        Task loading = Task.CompletedTask;
        int revision = 0;
        var destination = dialog.Destination;
        // Reflect the effective destination in the dialog.
        void UpdateDestination()
        {
            try { destination.Text = PostgresLibrary.Parse(address.Text ?? "").Destination; }
            catch (ArgumentException) { destination.Text = Labels.Translate("ui.PostgresLibraryMenu.enter_a_valid_library_address", "Enter a valid library address"); }
        }
        UpdateDestination();
        var connect = dialog.Connect;
        var cancel = dialog.Dismiss;
        string hint = Labels.Translate("ui.PostgresLibraryMenu.connection_hint", "TLS is preferred. Add ?sslmode=verify-full to verify the server. The library must already be initialized by the web management service; Oak never creates or migrates tables.");
        string serviceHint = Labels.Translate("ui.PostgresLibraryMenu.service_hint", "Sign in with the account of the web management service. Oak then connects directly to its project library.");
        var message = dialog.Message;
        message.Text = serviceHint;
        var service = dialog.Service;
        service.Text = preferences.LibraryService;
        var user = dialog.User;
        user.Text = preferences.LibraryUser;
        var servicePassword = dialog.ServicePassword;
        var serviceRemember = dialog.RememberService;
        var serviceDatabases = dialog.Databases;
        var serviceDatabaseField = dialog.DatabaseField;
        IReadOnlyList<RemoteLibrary> remoteLibraries = [];
        bool serviceSaved = false;
        int serviceRevision = 0;
        // Invalidate service-specific state after editing the address.
        void ServiceEdited()
        {
            // Service logins are bound to the service address and username.
            serviceRevision++;
            serviceSaved = false;
            serviceRemember.IsChecked = false;
            servicePassword.Text = "";
            remoteLibraries = [];
            serviceDatabases.IsVisible = false;
            serviceDatabaseField.IsVisible = false;
            serviceDatabases.ItemsSource = null;
            ResetWarning();
        }
        var servicePanel = dialog.ServicePanel;
        var manualPanel = dialog.ManualPanel;
        servicePanel.IsVisible = preferences.LibraryUseService;
        manualPanel.IsVisible = !preferences.LibraryUseService;
        var switchMode = dialog.SwitchMode;
        switchMode.Content = Labels.Translate(preferences.LibraryUseService ? "ui.PostgresLibraryMenu.use_connection_string" : "ui.PostgresLibraryMenu.use_service",
            preferences.LibraryUseService ? "Use a PostgreSQL connection string instead" : "Use a management service address instead");
        // Each unverified external destination needs its own explicit warning.
        // A warning only ever confirms the exact address it was shown for.
        bool warnedInsecure = false;
        string? warnedInsecureAt = null;
        bool warnedLibrary = false;
        string? warnedLibraryAt = null;
        // Require a fresh decision if the connection destination changes.
        void ResetWarning()
        {
            warnedInsecure = warnedLibrary = false;
            warnedInsecureAt = warnedLibraryAt = null;
            message.Text = manualPanel.IsVisible ? hint : serviceHint;
            connect.Content = Labels.Translate("ui.PostgresLibraryMenu.connect", "Connect");
        }
        address.PropertyChanged += (_, change) =>
        {
            if (change.Property != TextBox.TextProperty) return;
            // A password entered for one server must not follow an edit
            // to the destination, even before a queued TextChanged event.
            revision++;
            saved = false;
            remember.IsChecked = false;
            password.Text = "";
            var split = PostgresLibrary.SplitPassword(address.Text ?? "");
            if (split.Password != null)
            {
                address.Text = split.Address;
                password.Text = split.Password;
                return;
            }
            UpdateDestination();
            ResetWarning();
        };
        service.PropertyChanged += (_, change) => { if (change.Property == TextBox.TextProperty) ServiceEdited(); };
        user.PropertyChanged += (_, change) => { if (change.Property == TextBox.TextProperty) ServiceEdited(); };
        switchMode.Click += (_, _) =>
        {
            servicePanel.IsVisible = !servicePanel.IsVisible;
            manualPanel.IsVisible = !manualPanel.IsVisible;
            switchMode.Content = Labels.Translate(manualPanel.IsVisible
                    ? "ui.PostgresLibraryMenu.use_service" : "ui.PostgresLibraryMenu.use_connection_string",
                manualPanel.IsVisible
                    ? "Use a management service address instead"
                    : "Use a PostgreSQL connection string instead");
            ResetWarning();
            var focus = manualPanel.IsVisible ? address : service;
            if (string.IsNullOrEmpty(focus.Text)) focus.Focus(); else (manualPanel.IsVisible ? password : user).Focus();
        };
        // Restore credentials for the matching database identity.
        async Task RestorePassword()
        {
            if (App.Smoke || saved || !string.IsNullOrEmpty(password.Text) || string.IsNullOrEmpty(address.Text)) return;
            int current = ++revision;
            try
            {
                string? secret = await PostgresPasswords.Read(address.Text);
                if (current != revision || !dialog.IsVisible || string.IsNullOrEmpty(secret) || !string.IsNullOrEmpty(password.Text)) return;
                password.Text = secret;
                saved = true;
                remember.IsChecked = true;
            }
            catch (ArgumentException) { } // Incomplete address or missing username.
            catch (Exception) { } // A locked or missing keyring must not prevent manual entry.
        }
        // Restore credentials scoped to the management service.
        async Task RestoreServicePassword()
        {
            if (App.Smoke || serviceSaved || !string.IsNullOrEmpty(servicePassword.Text) ||
                string.IsNullOrEmpty(service.Text) || string.IsNullOrEmpty(user.Text)) return;
            int current = ++serviceRevision;
            try
            {
                string? secret = await PostgresPasswords.ReadService(service.Text, user.Text);
                if (current != serviceRevision || !dialog.IsVisible || string.IsNullOrEmpty(secret) ||
                    !string.IsNullOrEmpty(servicePassword.Text)) return;
                servicePassword.Text = secret;
                serviceSaved = true;
                serviceRemember.IsChecked = true;
            }
            catch (ArgumentException) { } // Incomplete address or missing username.
            catch (Exception) { } // A locked or missing keyring must not prevent manual entry.
        }
        address.LostFocus += (_, _) => loading = RestorePassword();
        service.LostFocus += (_, _) => loading = RestoreServicePassword();
        user.LostFocus += (_, _) => loading = RestoreServicePassword();
        cancel.Click += (_, _) => dialog.Close();
        var lookup = new CancellationTokenSource();
        dialog.Closed += (_, _) => { lookup.Cancel(); lookup.Dispose(); };
        // Disable synchronously so a second click cannot interleave with an
        // attempt already in flight; every path below re-enables the button.
        connect.Click += (_, _) =>
        {
            if (!connect.IsEnabled) return;
            connect.IsEnabled = false;
            opening = manualPanel.IsVisible ? TryConnectManual() : TryConnectService();
        };
        // Validate a manually entered database target.
        async Task TryConnectManual()
        {
            await loading;
            if (!dialog.IsVisible) return;
            PostgresLibrary connection;
            try
            {
                connection = string.IsNullOrEmpty(password.Text)
                    ? PostgresLibrary.Parse(address.Text ?? "")
                    : PostgresLibrary.WithPassword(address.Text ?? "", password.Text);
                connect.IsEnabled = address.IsEnabled = password.IsEnabled = false;
                if ((!warnedLibrary || warnedLibraryAt != address.Text) &&
                    await connection.NeedsWarningAsync(lookup.Token))
                {
                    if (!dialog.IsVisible) return;
                    warnedLibrary = true;
                    warnedLibraryAt = address.Text;
                    message.Text = Labels.Translate("ui.PostgresLibraryMenu.public_warning", "This server is outside the local network. Its TLS certificate will not be verified. Your password and project data may be exposed.");
                    connect.Content = Labels.Translate("ui.PostgresLibraryMenu.continue", "Connect anyway");
                    return;
                }
            }
            catch (OperationCanceledException) when (!dialog.IsVisible) { return; }
            catch (Exception error) when (error is ArgumentException or System.Net.Sockets.SocketException)
            {
                message.Text = Labels.Translate("ui.PostgresLibraryMenu.check_the_postgresql_address_and_options", "Check the PostgreSQL address and options.");
                return;
            }
            finally { connect.IsEnabled = address.IsEnabled = password.IsEnabled = true; }
            // Clearing the fields re-triggers the edit handlers, which reset
            // the remembered state; capture it first.
            bool store = remember.IsChecked == true;
            bool restored = saved;
            var bookmark = address.Text ?? "";
            var secret = password.Text ?? "";
            password.Text = "";
            address.Text = "";
            await ConnectAndRemember(bookmark, secret, store, restored, connection, serviceMode: false);
        }
        // Resolve service credentials into a library connection.
        async Task TryConnectService()
        {
            await loading;
            if (!dialog.IsVisible) return;
            string serviceAddress, username, secret;
            try
            {
                serviceAddress = RemoteLibraryService.NormalizeAddress(service.Text ?? "");
                username = (user.Text ?? "").Trim();
                secret = servicePassword.Text ?? "";
                if (username.Length == 0) throw new ArgumentException("Username required");
                if (remoteLibraries.Count == 0 && (!warnedInsecure || warnedInsecureAt != serviceAddress) &&
                    await RemoteLibraryService.NeedsInsecureWarningAsync(serviceAddress, lookup.Token))
                {
                    if (!dialog.IsVisible) return;
                    warnedInsecure = true;
                    warnedInsecureAt = serviceAddress;
                    message.Text = Labels.Translate("ui.PostgresLibraryMenu.http_public_warning", "This service is outside the local network and the connection does not use TLS. Your password and project data may be exposed.");
                    connect.Content = Labels.Translate("ui.PostgresLibraryMenu.continue", "Connect anyway");
                    return;
                }
            }
            catch (OperationCanceledException) when (!dialog.IsVisible) { return; }
            catch (Exception error) when (error is ArgumentException or System.Net.Sockets.SocketException)
            {
                message.Text = (user.Text ?? "").Trim().Length == 0
                    ? Labels.Translate("ui.PostgresLibraryMenu.enter_a_username", "Enter the username.")
                    : Labels.Translate("ui.PostgresLibraryMenu.enter_a_valid_service_address", "Enter a valid service address (http or https).");
                return;
            }
            finally { connect.IsEnabled = service.IsEnabled = user.IsEnabled = servicePassword.IsEnabled = serviceDatabases.IsEnabled = true; }
            string location;
            RemoteLibrary selected;
            try
            {
                connect.IsEnabled = service.IsEnabled = user.IsEnabled = servicePassword.IsEnabled = serviceDatabases.IsEnabled = false;
                if (remoteLibraries.Count == 0)
                {
                    using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
                        { Timeout = TimeSpan.FromSeconds(20) };
                    remoteLibraries = await RemoteLibraryService.FetchLibrariesAsync(http, serviceAddress, username, secret, lookup.Token);
                    if (remoteLibraries.Count == 0)
                    {
                        message.Text = ServiceMessage(RemoteLibraryFailure.InvalidResponse);
                        return;
                    }
                    if (remoteLibraries.Count > 1)
                    {
                        serviceDatabases.ItemsSource = remoteLibraries.Select(library => library.Database).ToArray();
                        int remembered = remoteLibraries.Select(library => library.Database).ToList()
                            .FindIndex(name => name == preferences.LibraryDatabase);
                        if (remembered >= 0)
                        {
                            serviceDatabases.SelectedIndex = remembered;
                        }
                        else
                        {
                            serviceDatabases.SelectedIndex = 0;
                            serviceDatabases.IsVisible = true;
                            serviceDatabaseField.IsVisible = true;
                            message.Text = Labels.Translate("ui.PostgresLibraryMenu.choose_database", "Choose a project database, then connect. Oak will use the separate database password issued by the service.");
                            return;
                        }
                    }
                }
                selected = remoteLibraries[remoteLibraries.Count == 1 ? 0 : serviceDatabases.SelectedIndex];
                location = selected.ConnectionString;
            }
            catch (OperationCanceledException) when (!dialog.IsVisible) { return; }
            catch (RemoteLibraryException error)
            {
                message.Text = ServiceMessage(error.Kind);
                return;
            }
            catch (Exception)
            {
                message.Text = Labels.Translate("ui.PostgresLibraryMenu.service_failed", "Could not reach the service. Check the address and network.");
                return;
            }
            finally { connect.IsEnabled = service.IsEnabled = user.IsEnabled = servicePassword.IsEnabled = serviceDatabases.IsEnabled = true; }
            if (!dialog.IsVisible) return;
            // The service issues an independent database password. The
            // management password is never reused for the direct connection.
            PostgresLibrary connection;
            try
            {
                connection = PostgresLibrary.WithPassword(location, selected.Password);
                if ((!warnedLibrary || warnedLibraryAt != location) && await connection.NeedsWarningAsync(lookup.Token))
                {
                    if (!dialog.IsVisible) return;
                    warnedLibrary = true;
                    warnedLibraryAt = location;
                    message.Text = Labels.Translate("ui.PostgresLibraryMenu.public_warning", "This server is outside the local network. Its TLS certificate will not be verified. Your password and project data may be exposed.");
                    connect.Content = Labels.Translate("ui.PostgresLibraryMenu.continue", "Connect anyway");
                    return;
                }
            }
            catch (OperationCanceledException) when (!dialog.IsVisible) { return; }
            catch (Exception error) when (error is ArgumentException or System.Net.Sockets.SocketException)
            {
                message.Text = Labels.Translate("ui.PostgresLibraryMenu.unexpected_response", "The service returned an unexpected response.");
                return;
            }
            finally { connect.IsEnabled = service.IsEnabled = user.IsEnabled = servicePassword.IsEnabled = serviceDatabases.IsEnabled = true; }
            if (!dialog.IsVisible) return;
            // Capture the remembered state before clearing the fields; the
            // edits re-trigger ServiceEdited, which would reset it first.
            bool store = serviceRemember.IsChecked == true;
            bool restored = serviceSaved;
            var name = username;
            servicePassword.Text = "";
            user.Text = "";
            service.Text = "";
            remoteLibraries = [];
            serviceDatabases.ItemsSource = null;
            serviceDatabases.IsVisible = serviceDatabaseField.IsVisible = false;
            await ConnectAndRemember(serviceAddress, secret, store, restored, connection,
                serviceMode: true, name, selected.Database);
        }
        // Translate a management service failure for the dialog.
        string ServiceMessage(RemoteLibraryFailure kind) => kind switch
        {
            RemoteLibraryFailure.Unauthorized => Labels.Translate("ui.PostgresLibraryMenu.invalid_credentials", "The username or password was rejected. Check the account and try again."),
            RemoteLibraryFailure.Unavailable => Labels.Translate("ui.PostgresLibraryMenu.service_unavailable", "The service is temporarily unavailable. Try again later."),
            RemoteLibraryFailure.Redirected => Labels.Translate("ui.PostgresLibraryMenu.redirect_refused", "The service tried to redirect to another address. The connection was refused."),
            RemoteLibraryFailure.InvalidResponse => Labels.Translate("ui.PostgresLibraryMenu.unexpected_response", "The service returned an unexpected response."),
            RemoteLibraryFailure.Rejected => Labels.Translate("ui.PostgresLibraryMenu.service_rejected", "The service refused the request."),
            _ => Labels.Translate("ui.PostgresLibraryMenu.service_failed", "Could not reach the service. Check the address and network."),
        };
        // Remember connection details after connecting.
        async Task ConnectAndRemember(string bookmark, string secret, bool store, bool restored,
            PostgresLibrary connection, bool serviceMode, string name = "", string database = "")
        {
            var target = new LibraryTarget(connection);
            dialog.Close();
            await ConnectRemote(target);
            if (targetLibrary != target || App.Smoke) return;
            try
            {
                var next = serviceMode
                    ? preferences with { StartWithPostgres = true, LibraryUseService = true,
                        LibraryService = bookmark, LibraryUser = name, LibraryDatabase = database }
                    : preferences with { StartWithPostgres = true, LibraryUseService = false, PostgresBookmark = bookmark };
                next.Save(SettingsFile);
                preferences = App.Defaults = next;
                if (!store && !restored) return;
                if (!store || secret.Length != 0 || restored)
                    await (serviceMode
                        ? PostgresPasswords.SaveService(bookmark, name, store ? secret : "")
                        : PostgresPasswords.Save(bookmark, store ? secret : ""));
            }
            catch (Exception)
            {
                status.Text = Labels.Translate("ui.PostgresLibraryMenu.store_failed", "Connected, but the saved login could not be updated. Check the system keyring.");
            }
        }
        // Reconnect using the restored library settings.
        async Task AutoConnectRestored()
        {
            await loading;
            if (!dialog.IsVisible || (manualPanel.IsVisible ? !saved : !serviceSaved)) return;
            if (manualPanel.IsVisible ? string.IsNullOrEmpty(password.Text) : string.IsNullOrEmpty(servicePassword.Text)) return;
            opening = manualPanel.IsVisible ? TryConnectManual() : TryConnectService();
            await opening;
        }
        _ = dialog.ShowDialog(this);
        loading = manualPanel.IsVisible ? RestorePassword() : RestoreServicePassword();
        _ = AutoConnectRestored();
        if (manualPanel.IsVisible)
        {
            if (string.IsNullOrEmpty(address.Text)) address.Focus(); else password.Focus();
        }
        else if (string.IsNullOrEmpty(service.Text)) service.Focus(); else user.Focus();
    }

    /// <summary>Load remote entries with local path mappings in effect.</summary>
    private async Task ConnectRemote(LibraryTarget target)
    {
        ApplyPathMappings();
        picking = true;
        menu.IsEnabled = shellBody.IsEnabled = false;
        try { await RefreshRemote(target); }
        catch (Exception error) { status.Text = error.Message; }
        finally
        {
            if (targetLibrary != target) target.Dispose();
            picking = false;
            menu.IsEnabled = shellBody.IsEnabled = true;
        }
    }

    // A private response file avoids Base64 expansion of large projects.
    // Only the worker talks to the server. Its process deadline applies to
    // stalled DNS, connection establishment and reads as well as writes.
    /// <summary>Decode a remote worker reply using the operation-specific reader.</summary>
    private async Task<T> RemoteRead<T>(LibraryTarget target, string action, string uuid, Func<BinaryReader, T> read, CancellationToken cancel = default)
    {
        var dir = Directory.CreateTempSubdirectory("oak-pg-");
        try
        {
            string response = Path.Combine(dir.FullName, "result");
            await ApplyRow(target, action, uuid, null, response, null, cancelRead: cancel);
            return await Task.Run(() =>
            {
                using var reader = new BinaryReader(File.OpenRead(response));
                return read(reader);
            });
        }
        finally { dir.Delete(true); }
    }

    // Keep the private OVE even if a concurrent edit invalidates the
    // delete. The database compares the revision under the same row lock.
    /// <summary>Create a local backup of a remote project.</summary>
    private static void BackupRemote(string path, LibraryRevision revision, string backup)
    {
        string uuid = revision.Uuid;
        if (EditorSession.ReadLibraryRevision(path, uuid) != revision) throw new IOException("Project changed");
        using var project = EditorSession.OpenLibraryProject(path, uuid);
        var data = project.CaptureOve();
        var options = new FileStreamOptions { Access = FileAccess.Write, Mode = FileMode.CreateNew };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using (var output = new FileStream(backup, options))
        {
            output.Write(data);
            output.Flush(flushToDisk: true);
        }
    }

    /// <summary>Process the result of a remote library write.</summary>
    private static void WriteRemoteResult(string path, string action, string key, string response)
    {
        if (action == "export")
        {
            EditorSession.ExportLibraryEntry(path, key, response);
            Console.Write("0");
            return;
        }
        using var output = new BinaryWriter(File.Open(response, FileMode.CreateNew, FileAccess.Write, FileShare.None));
        if (action == "details")
        {
            var info = EditorSession.ReadLibraryDetails(path, key);
            output.Write(info.ModifiedSeconds);
            output.Write(info.DurationMilliseconds);
            output.Write(info.Tracks);
            output.Write(info.Clips);
            output.Write(info.Footage);
        }
        else if (action == "list")
        {
            var rows = EditorSession.ListLibraryRows(path);
            output.Write(rows.Count);
            foreach (var (entry, modified) in rows)
            {
                output.Write(entry.Uuid);
                output.Write(entry.Name);
                output.Write(modified ?? -1);
            }
        }
        else
        {
            var revision = EditorSession.ReadLibraryRevision(path, key);
            output.Write(revision.Row);
            output.Write(revision.Sequence);
            if (action == "read")
            {
                using var project = EditorSession.OpenLibraryProject(path, key);
                var data = project.CaptureOve();
                if (revision != EditorSession.ReadLibraryRevision(path, key)) throw new IOException("Project changed");
                output.Write(data);
            }
        }
        Console.Write("0");
    }

    /// <summary>Refresh entries for the connected database.</summary>
    private async Task RefreshRemote(LibraryTarget target)
    {
        status.Text = Labels.Reading;
        var list = await RemoteRead(target, "list", "", r =>
            Enumerable.Range(0, r.ReadInt32()).Select(_ => (new LibraryEntry(r.ReadString(), r.ReadString()), r.ReadInt64())).ToList());
        ReleaseLibrary();
        if (targetLibrary != target) targetLibrary?.Dispose();
        targetLibrary = target;
        BeginProjectHub(LibraryHeader(target.Path), target.Path);
        AddProjectHubAccessory(ActionButton(Labels.Translate("ui.PostgresLibraryMenu.refresh_library", "Refresh library"), () => opening = ConnectRemote(target)));
        foreach (var (entry, modified) in list)
        {
            var button = ActionButton(entry.Name, () => opening = OpenRemote(target, entry, true));
            button.ContextMenu = LibraryMenu(button, target, entry);
            AddProjectHubRow(button, entry, modified);
        }
        CompleteProjectHub();
        status.Text = list.Count == 0 ? Labels.Empty : string.Empty;
    }

    /// <summary>Open the selected remote revision in the editor.</summary>
    private async Task OpenRemote(LibraryTarget target, LibraryEntry entry, bool live, long? row = null)
    {
        if (picking || document != null || target != targetLibrary) return;
        picking = true;
        menu.IsEnabled = shellBody.IsEnabled = false;
        contention.Content = null;
        using var cancel = new CancellationTokenSource();
        copying = cancel;
        status.Text = Labels.Opening;
        Guid session = Guid.NewGuid();
        LibraryRevision head = default;
        bool acquired = false;
        try
        {
            // Pair the selected UUID with returned version counters.
            LibraryRevision Revision(BinaryReader r) => new(entry.Uuid, r.ReadInt64(), r.ReadInt64());
            if (live)
            {
                head = await RemoteRead(target, "head", entry.Uuid, Revision, cancel.Token);
                if (row.HasValue && row != head.Row) throw new IOException(Labels.Translate("ui.PostgresLibraryMenu.project_replaced", "Project replaced"));
                await LeaseRequest(target, head, session, "acquire");
                acquired = true;
            }
            // Fetch project bytes and their corresponding revision.
            async Task<byte[]> Read()
            {
                status.Text = Local("正在下载工程", "Downloading project") + " · " + entry.Name;
                var (version, bytes) = await RemoteRead(target, "read", entry.Uuid, r =>
                    (Revision(r), r.ReadBytes(checked((int)(r.BaseStream.Length - r.BaseStream.Position)))), cancel.Token);
                cancel.Token.ThrowIfCancellationRequested();
                status.Text = $"{Labels.Opening}   {entry.Name}   {bytes.Length / 1048576.0:0.##} MiB";
                if (!live) return bytes;
                if (version != head) throw new IOException(Labels.Translate("ui.PostgresLibraryMenu.project_changed", "Project changed"));
                string folder = Path.Combine(WorkspaceState, "library-backups");
                Directory.CreateDirectory(folder);
                var options = new FileStreamOptions { Access = FileAccess.Write, Mode = FileMode.CreateNew };
                if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                await using (var backup = new FileStream(Path.Combine(folder, Guid.NewGuid().ToString("N") + ".ove"), options))
                    await backup.WriteAsync(bytes);
                return bytes;
            }
            var data = live ? await LibraryLease.PrepareAsync(Read,
                () => LeaseRequest(target, head, session, "renew"), TimeSpan.FromSeconds(20)) : await Read();
            if (live) await LeaseRequest(target, head, session, "renew");
            cancel.Token.ThrowIfCancellationRequested();
            Begin(EditorSession.RestoreOve(data));
            if (!live) return;
            StartWriter(entry, head, session);
            acquired = false;
        }
        catch (Exception) when (cancel.IsCancellationRequested && document == null) { status.Text = Labels.Cancelled; }
        catch (LibraryBusy error)
        {
            status.Text = error.Message;
            contention.Content = WriterChoices(
                () => opening = OpenRemote(target, entry, true, head.Row),
                () => opening = OpenRemote(target, entry, false));
        }
        catch (Exception error) { status.Text = error.Message; }
        finally
        {
            if (acquired) await ReleaseWriter(target, head, session);
            copying = null; picking = false;
            menu.IsEnabled = shellBody.IsEnabled = true;
        }
    }
}
