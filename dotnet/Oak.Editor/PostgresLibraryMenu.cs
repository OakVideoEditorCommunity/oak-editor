using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Oak.Application;
using Quercus;

internal sealed partial class Workspace
{
    // Only the password-free address may be written to preferences.
    private void ConnectRemoteLibrary()
    {
        if (picking || document != null) return;
        // Manual mode: a raw PostgreSQL location.
        var password = new TextBox { Tag = "pg-password", PasswordChar = '●' };
        var address = new TextBox { Tag = "pg-address", Text = preferences.PostgresBookmark, PlaceholderText = "postgresql://user@host/database" };
        var remember = new CheckBox { Tag = "pg-remember", Content = Labels.Translate("ui.PostgresLibraryMenu.remember", "Remember address and password") };
        bool saved = false;
        Task loading = Task.CompletedTask;
        int revision = 0;
        var destination = new TextBlock { Tag = "pg-destination", TextWrapping = TextWrapping.Wrap };
        void UpdateDestination()
        {
            try { destination.Text = PostgresLibrary.Parse(address.Text ?? "").Destination; }
            catch (ArgumentException) { destination.Text = Labels.Translate("ui.PostgresLibraryMenu.enter_a_valid_library_address", "Enter a valid library address"); }
        }
        UpdateDestination();
        var connect = new Button { Content = Labels.Translate("ui.PostgresLibraryMenu.connect", "Connect"), IsDefault = true };
        var cancel = new Button { Content = Labels.Translate("ui.CameraWizard.cancel", "Cancel"), IsCancel = true };
        string hint = Labels.Translate("ui.PostgresLibraryMenu.connection_hint", "TLS is preferred. Add ?sslmode=verify-full to verify the server. The library must already be initialized by the web management service; Oak never creates or migrates tables.");
        string serviceHint = Labels.Translate("ui.PostgresLibraryMenu.service_hint", "Sign in with the account of the web management service. Oak then connects directly to its project library.");
        var message = new TextBlock { TextWrapping = TextWrapping.Wrap, Text = serviceHint };
        // Default mode: the web management service hands out the library address.
        var service = new TextBox { Tag = "pg-service", Text = preferences.LibraryService, PlaceholderText = "https://library.example.com" };
        var user = new TextBox { Tag = "pg-user", Text = preferences.LibraryUser };
        var servicePassword = new TextBox { Tag = "pg-service-password", PasswordChar = '●' };
        var serviceRemember = new CheckBox { Tag = "pg-service-remember",
            Content = Labels.Translate("ui.PostgresLibraryMenu.remember_service", "Remember service address and password") };
        var serviceDatabases = new ComboBox { Tag = "pg-service-database", IsVisible = false };
        var serviceDatabaseField = Field(Labels.Translate("ui.PostgresLibraryMenu.database", "Project database"), serviceDatabases);
        serviceDatabaseField.IsVisible = false;
        IReadOnlyList<RemoteLibrary> remoteLibraries = [];
        bool serviceSaved = false;
        int serviceRevision = 0;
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
        var servicePanel = new StackPanel { Spacing = 12, IsVisible = preferences.LibraryUseService, Children = {
            Field(Labels.Translate("ui.PostgresLibraryMenu.service_address", "Service address"), service),
            Field(Labels.Translate("ui.PostgresLibraryMenu.username", "Username"), user),
            Field(Labels.Translate("ui.PostgresLibraryMenu.password", "Password"), servicePassword),
            serviceDatabaseField, serviceRemember } };
        var manualPanel = new StackPanel { Spacing = 12, IsVisible = !preferences.LibraryUseService, Children = {
            Field(Labels.Translate("ui.PostgresLibraryMenu.library_address", "Library address"), address), destination,
            Field(Labels.Translate("ui.PostgresLibraryMenu.password_optional", "Password (optional)"), password), remember } };
        var switchMode = new Button { Tag = "pg-mode",
            Content = Labels.Translate(preferences.LibraryUseService ? "ui.PostgresLibraryMenu.use_connection_string" : "ui.PostgresLibraryMenu.use_service",
                preferences.LibraryUseService ? "Use a PostgreSQL connection string instead" : "Use a management service address instead") };
        // Each unverified external destination needs its own explicit warning.
        // A warning only ever confirms the exact address it was shown for.
        bool warnedInsecure = false;
        string? warnedInsecureAt = null;
        bool warnedLibrary = false;
        string? warnedLibraryAt = null;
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
        var dialog = new Window { Title = Labels.Translate("ui.PostgresLibraryMenu.window_title", "Remote project library"),
            Width = 510, MaxHeight = 560, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new ScrollViewer { Content = new StackPanel { Spacing = 12, Margin = new Thickness(18), Children = {
                servicePanel, manualPanel, message, switchMode, Row(connect, cancel) } } } };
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
        string ServiceMessage(RemoteLibraryFailure kind) => kind switch
        {
            RemoteLibraryFailure.Unauthorized => Labels.Translate("ui.PostgresLibraryMenu.invalid_credentials", "The username or password was rejected. Check the account and try again."),
            RemoteLibraryFailure.Unavailable => Labels.Translate("ui.PostgresLibraryMenu.service_unavailable", "The service is temporarily unavailable. Try again later."),
            RemoteLibraryFailure.Redirected => Labels.Translate("ui.PostgresLibraryMenu.redirect_refused", "The service tried to redirect to another address. The connection was refused."),
            RemoteLibraryFailure.InvalidResponse => Labels.Translate("ui.PostgresLibraryMenu.unexpected_response", "The service returned an unexpected response."),
            RemoteLibraryFailure.Rejected => Labels.Translate("ui.PostgresLibraryMenu.service_rejected", "The service refused the request."),
            _ => Labels.Translate("ui.PostgresLibraryMenu.service_failed", "Could not reach the service. Check the address and network."),
        };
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
    private async Task<T> RemoteRead<T>(LibraryTarget target, string action, string uuid, Func<BinaryReader, T> read)
    {
        var dir = Directory.CreateTempSubdirectory("oak-pg-");
        try
        {
            string response = Path.Combine(dir.FullName, "result");
            await ApplyRow(target, action, uuid, null, response, null);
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

    private async Task OpenRemote(LibraryTarget target, LibraryEntry entry, bool live, long? row = null)
    {
        if (picking || document != null || target != targetLibrary) return;
        picking = true;
        menu.IsEnabled = shellBody.IsEnabled = false;
        contention.Content = null;
        Guid session = Guid.NewGuid();
        LibraryRevision head = default;
        bool acquired = false;
        try
        {
            LibraryRevision Revision(BinaryReader r) => new(entry.Uuid, r.ReadInt64(), r.ReadInt64());
            if (live)
            {
                head = await RemoteRead(target, "head", entry.Uuid, Revision);
                if (row.HasValue && row != head.Row) throw new IOException(Labels.Translate("ui.PostgresLibraryMenu.project_replaced", "Project replaced"));
                await LeaseRequest(target, head, session, "acquire");
                acquired = true;
            }
            async Task<byte[]> Read()
            {
                var (version, bytes) = await RemoteRead(target, "read", entry.Uuid, r =>
                    (Revision(r), r.ReadBytes(checked((int)(r.BaseStream.Length - r.BaseStream.Position)))));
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
            Begin(EditorSession.RestoreOve(data));
            if (!live) return;
            StartWriter(entry, head, session);
            acquired = false;
        }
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
            picking = false;
            menu.IsEnabled = shellBody.IsEnabled = true;
        }
    }
}
