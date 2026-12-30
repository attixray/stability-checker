using Avalonia.Platform.Storage;
using Prefs = StabilityChecker.Desktop.Settings;
using Velopack;
using Velopack.Sources;
namespace StabilityChecker.Desktop;

sealed partial class Dashboard
{
    TrayIcon? tray;
    NativeMenuItem? pauseItem;
    WindowIcon? runningIcon, pausedIcon;
    bool closeToTray;
    void InitTray()
    {
        runningIcon = Program.MakeIcon(false);
        pausedIcon = Program.MakeIcon(true);
        Icon = runningIcon;
        var menu = new NativeMenu();
        NativeMenuItem Item(string title, Action act)
        {
            var it = new NativeMenuItem(title);
            it.Click += (_, _) => Dispatcher.UIThread.Post(() =>
            {
                if (powerDialog != null) powerDialog.Activate();
                else act();
            });
            menu.Add(it); return it;
        }
        Item("Quick view", () => OpenQuickView(fromTray: true));
        Item("Open Stability Checker", ShowMain);
        pauseItem = Item("Pause view", Pause);
        Item("Settings", ShowSettings);
        menu.Add(new NativeMenuItemSeparator());
        Item("Exit application", ExitApplication);
        tray = new TrayIcon { Icon = runningIcon, Menu = menu, IsVisible = true };
        tray.Clicked += (_, _) => Dispatcher.UIThread.Post(() => OpenQuickView(fromTray: true));
        Closing += (_, e) =>
        {
            if (powerDialog != null && e.CloseReason == WindowCloseReason.WindowClosing)
            {
                e.Cancel = true;
                powerDialog.Activate();
                return;
            }
            if (closeToTray && e.CloseReason == WindowCloseReason.WindowClosing)
            {
                e.Cancel = true; HideToTray();
            }
        };
        SetTray();
    }
    void ShowMain() => ShowDashboard("");
    void ShowSettings() => ShowDashboard("settings");
    void ShowDashboard(string target)
    {
        if (powerDialog != null) { powerDialog.Activate(); return; }
        quickView?.Close();
        panel = target;
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate(); Rebuild();
    }
    void ExitApplication() { closeToTray = false; Close(); }
    void HideToTray()
    {
        if (renderOnly) return;
        panel = ""; Hide();
    }
    string CurrentStatus() => paused ? "View paused" : problem != "" ? "Disconnected" : !Fresh ? "Waiting for data" : MissingBoard ? "Partial data" : "Live";
    void SetTray()
    {
        quickView?.RefreshReadings();
        if (tray == null || pauseItem == null) return;
        var img = paused || !Fresh || MissingBoard || problem != "" ? pausedIcon : runningIcon;
        if (!ReferenceEquals(tray.Icon, img)) tray.Icon = img;
        var heat = Signal.Heat.Metric.Format(current.Get(Signal.Heat, current.Now));
        var power = Signal.Power.Metric.Format(current.Get(Signal.Power, current.Now));
        var minHeat = Signal.Heat.Metric.Format(current.Window(Signal.Heat).Stats.Min);
        var minPower = Signal.Power.Metric.Format(current.Window(Signal.Power).Stats.Min);
        var maxHeat = Signal.Heat.Metric.Format(current.Window(Signal.Heat).Stats.Max);
        var maxPower = Signal.Power.Metric.Format(current.Window(Signal.Power).Stats.Max);
        string update = pending == null ? "" : " · Update available";
        tray.ToolTipText = $"Stability Checker{update}\n{CurrentStatus()} · CPU {heat} · {power}\nMin (1 h) {minHeat} · {minPower}\nMax (1 h) {maxHeat} · {maxPower}";
        pauseItem.Header = paused ? "Resume view" : "Pause view";
    }
    Control Overlay()
    {
        var scrim = new Grid { Background = panel == "sessions" ? Brushes.Transparent : B("#8B06090E") };
        var outside = Box();
        outside.PointerReleased += (_, e) => { e.Handled = true; panel = ""; Rebuild(); };
        scrim.Children.Add(outside);
        if (panel == "sensors")
        {
            bool installed = Advanced.DriverVersion != null;
            var enable = UI.Button("cpu", installed ? "Enable sensors" : "Install PawnIO", async () =>
            {
                panel = "settings";
                await EnableSensors();
            }, true);
            var prompt = WindowFrame(V(12,
                Col("*,Auto", Text("Enable hardware sensors", 18, Fg, 600), TinyClose()),
                Text("Read CPU temperature, fan speeds and voltages on supported hardware.", 13, Sub),
                Text(installed ? "PawnIO is installed. Approve Windows access for this session."
                    : "Download the verified PawnIO driver, then enable sensors in Settings.", 13, Fg),
                Text("For automatic access, select Install sensor service in Windows setup.", 12.5, Sub),
                H(9, UI.Button("close", "Later", () => Toggle("sensors")), enable).Right()), Card, new(20));
            prompt.Width = 495;
            scrim.Children.Add(prompt.Middle());
        }
        else if (panel == "sessions")
        {
            var list = V(3);
            foreach (var session in recordings.History.Any() ? recordings.Sessions.Reverse() : new[] { current, previous })
            {
                bool was = session.Prior;
                var icon = UI.Icon(was ? "history" : "time", 17, Sub);
                var txt = V(2, Text(session == previous ? "Before restart" : was ? $"Boot {session.Boot}" : "Current session", 13, Fg, 600), Text(session.Count == 0 ? (was ? "No previous recording yet" : "Waiting for data") : session.DateLabel + " · " + session.Time(session.Now), 11.5, Sub));
                var item = Col("28,*,22", icon, txt, session == data ? UI.Icon("check", 17, Ink) : new Border());
                list.Children.Add(Tap(Box(item, session == data ? Hover : null, 6, pad: new(10, 9)), () =>
                {
                    data = session; page = View.Overview; pinned = null; panel = ""; Rebuild();
                }));
            }
            var drop = Box(new ScrollViewer { Content = list, MaxHeight = 440 }, Card, 9, Line, new(5)); drop.Width = 284;
            drop.HorizontalAlignment = HorizontalAlignment.Right; drop.VerticalAlignment = VerticalAlignment.Top;
            drop.Margin = new(0, 93, data.Prior ? 138 : 239, 0);
            scrim.Children.Add(drop);
        }
        else scrim.Children.Add(Settings().Middle());
        return scrim;
    }
    Control TinyClose() => Tap(Box(UI.Icon("close", 16), radius: 4, pad: new(6)), () => { panel = ""; Rebuild(); }, "Close");
    string info = "";
    bool setupRunning;
    UpdateManager? updater;
    UpdateInfo? pending;
    ProfileVersion? profileUpdate;
    async Task SwitchSource(bool auto)
    {
        if (renderOnly || fetching) { info = "Refresh in progress. Try again."; Rebuild(); return; }
        string? path = null;
        if (!auto)
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Choose recorder database",
                AllowMultiple = false,
                FileTypeFilter = [new("SQLite databases") { Patterns = ["*.sqlite", "*.db", "*.sqlite3"] }]
            });
            path = files.FirstOrDefault()?.TryGetLocalPath(); if (path == null) return;
        }
        try
        {
            var found = auto ? Prefs.Discover() : path;
            var next = new SensorStore(found);
            if (!next.External && !store.External)
            {
                next.Dispose();
                customFile = path;
                Remember();
                info = "The built-in recorder is already active.";
                Rebuild();
                return;
            }
            if (next.External)
            {
                try { await Task.Run(() => next.Poll(-1, 0, -1)); }
                catch { next.Dispose(); throw; }
            }
            var prev = store; store = next; prev.Dispose();
            customFile = path; Remember();
            current.Replace(-1, []); previous.Replace(-1, []); recordings.Update([], 0);
            data = current; pinned = null; paused = false; problem = ""; info = "Data source connected.";
            Refresh();
        }
        catch { info = "Could not open this recorder database."; }
        Rebuild();
    }
    async Task EnableSensors()
    {
        if (setupRunning || renderOnly) return;
        try
        {
            setupRunning = true; info = "Waiting for Windows approval…"; Rebuild();
            info = await Advanced.StartAsync(store.External);
        }
        catch { info = "Setup cancelled or access was denied."; }
        finally { setupRunning = false; Rebuild(); }
    }
    bool checking;
    internal Func<bool> SensorUpdatePending { get; init; } = SensorServiceUpdate.Pending;
    internal Func<Task<string>> ApplySensorUpdate { get; init; } = SensorServiceUpdate.ApplyAsync;

    internal async Task FinishSensorUpdate()
    {
        if (disposed || renderOnly || checking || setupRunning || powerDialog != null || !SensorUpdatePending()) return;
        setupRunning = true;
        try
        {
            info = "Updating sensor service. Approve the Windows prompt…";
            ShowSettings();
            info = await ApplySensorUpdate();
        }
        catch (Exception) { info = "Sensor service update failed. Retry in Settings."; }
        finally
        {
            setupRunning = false;
            if (!disposed) Rebuild();
        }
    }

    const string ReleasesRepo = "https://github.com/attixray/stability-checker";

    async Task CheckUpdates()
    {
        if (checking || setupRunning || renderOnly || disposed) return;
        bool applying = pending != null && updater != null;
        checking = true;
        try
        {
            if (applying)
            {
                setupRunning = true;
                info = "Downloading from GitHub…"; Rebuild();
                await updater!.DownloadUpdatesAsync(pending!);
                if (disposed) return;
                updater.ApplyUpdatesAndRestart(pending!.TargetFullRelease);
                return;
            }
            if (profileUpdate != null)
            {
                info = "Downloading sensor profiles…"; Rebuild();
                await ProfileFiles.DownloadAsync(profileUpdate);
                profileUpdate = null;
                info = "Sensor profiles updated. Restart the app to use them.";
                return;
            }
            info = "Checking GitHub Releases…"; Rebuild();
            updater = new UpdateManager(new GithubSource(ReleasesRepo, null, false));
            if (!updater.IsInstalled)
            {
                info = "Updates require the installed Windows app.";
                return;
            }
            pending = await updater.CheckForUpdatesAsync();
            if (pending != null) info = SensorConnection.Installed
                ? $"Version {pending.TargetFullRelease.Version} available. Windows may ask to update sensors."
                : $"Version {pending.TargetFullRelease.Version} available. Apply and restart?";
            else
            {
                profileUpdate = await ProfileFiles.CheckAsync();
                info = profileUpdate != null ? "A sensor profile update is available." :
                    SensorUpdatePending() ? "The app is current. A sensor service update is available." : "You are up to date.";
            }
        }
        catch
        {
            info = "Update failed. Check your connection and try again.";
            pending = null;
            profileUpdate = null;
        }
        finally
        {
            checking = false;
            if (applying) setupRunning = false;
            if (!disposed) Rebuild();
        }
    }

    Control StorageOption()
    {
        // Only the built-in writer and our discovered background recorder
        // understand the limit file. Never modify a user-selected third-party DB.
        var database = store.Database;
        bool managed = !store.External || (!renderOnly && string.Equals(database, Prefs.Discover(), StringComparison.OrdinalIgnoreCase));
        if (!managed)
            return Col("*,Auto", Text("Database size limit", 14, Fg, 600), Text("Managed by the external recorder", 12, Sub)).Pad(20, 10);
        int limit = DatabaseLimit.Read(database);
        var size = new NumericUpDown
        {
            Minimum = 1, Maximum = DatabaseLimit.MaximumMb, Value = limit, Increment = 1, FormatString = "0",
            Width = 116, Height = 34, HorizontalAlignment = HorizontalAlignment.Left
        };
        int? confirmed = null;
        var hint = Text("Oldest readings are removed when the file fills up.", 12, Sub);
        var button = Box();
        void Reset()
        {
            confirmed = null;
            button.Child = UI.Button("check", "Apply", ApplyLimit);
            hint.Text = "Oldest readings are removed when the file fills up.";
            hint.Foreground = B(Sub);
        }
        void ApplyLimit()
        {
            if (renderOnly || store.Database != database) return;
            if (!int.TryParse(size.Text, out int mb) || mb is < 1 or > DatabaseLimit.MaximumMb)
            {
                hint.Text = $"Enter a whole number from 1 to {DatabaseLimit.MaximumMb} MB.";
                hint.Foreground = B(Hot);
                return;
            }
            if (mb < limit && confirmed != mb)
            {
                confirmed = mb;
                hint.Text = "Reducing the limit may delete older readings.";
                hint.Foreground = B(Ink);
                button.Child = UI.Button("check", "Confirm", ApplyLimit, true);
                return;
            }
            try
            {
                DatabaseLimit.Save(database, mb);
                limit = mb;
                Reset();
                info = $"Saved a {mb} MB database limit. Temporary files are separate.";
                Rebuild();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                hint.Text = "Could not save the size limit.";
                hint.Foreground = B(Hot);
            }
        }
        Reset();
        size.PropertyChanged += (_, e) => { if (e.Property == NumericUpDown.TextProperty && confirmed != null) Reset(); };
        return Col("*,Auto", V(2, Text("Database size limit", 14, Fg, 600), hint),
            H(8, size, Text("MB", 13, Fg), button)).Pad(20, 9);
    }

    async Task CopySensorReport()
    {
        if (renderOnly || store.External) return;
        var report = Advanced.ReadReport();
        if (report != null && Clipboard is { } clipboard)
        {
            try
            {
                await clipboard.SetTextAsync(report + Environment.NewLine + "Graphics: " + Advanced.Graphics);
                info = "Sensor report copied.";
            }
            catch (Exception) { info = "Could not copy the report."; }
        }
        else info = "No fresh report yet. Wait for the sensor reader and try again.";
        if (!disposed) Rebuild();
    }

    Border Settings()
    {
        Control option(string name, string help, Control editor) =>
            Col("*,Auto", V(2, Text(name, 14, Fg, 600), Text(help, 12, Sub)), editor).Pad(20, 8);
        var header = Col("*,Auto,Auto", H(10, UI.Icon("gear", 19, Ink), Text("Settings", 18, Fg, 600)), Text("Version " + Program.Version, 12, Sub).Pad(14), TinyClose()).Pad(20, 13);
        var themes = Segments(["Dark", "Light"], Light ? 1 : 0, i => { Light = i == 1; Remember(); Rebuild(); });
        var colors = H(8);
        foreach (var c in new[] { "#FF983F", "#70B7FF", "#53DBB0", "#BB9BFF", "#FB869A" })
        {
            var circle = Box(Accent == c ? UI.Icon("check", 15, "#15171A") : null, c, 15);
            circle.Width = 25; circle.Height = 25;
            colors.Children.Add(Tap(circle, () => { Accent = c; Remember(); Rebuild(); }, "Use accent " + c, c));
        }
        var switches = Segments(["Exit application", "Hide to tray"], closeToTray ? 1 : 0, i => { closeToTray = i == 1; Remember(); Rebuild(); });
        var source = H(6, UI.Button("history", "Auto", async () => await SwitchSource(true)), UI.Button("table", "Choose file", async () => await SwitchSource(false)));
        string? driver = Advanced.DriverVersion;
        Control driverAction = driver != null && (store.External || Advanced.Active)
            ? store.External
                ? H(7, UI.Icon("check", 16, Good), Text("External reader", 12.5, Good, 600))
                : UI.Button("info", "Copy sensor report", async () => await CopySensorReport())
            : UI.Button("cpu", driver == null ? "Install PawnIO" : "Enable sensors", async () => await EnableSensors());
        var updateButtons = H(6);
        bool servicePending = !renderOnly && SensorUpdatePending();
        if (servicePending)
            updateButtons.Children.Add(UI.Button("cpu", "Update service", async () => await FinishSensorUpdate()));
        updateButtons.Children.Add(UI.Button("history", checking ? (pending == null && profileUpdate == null ? "Checking…" : "Downloading…") :
            profileUpdate != null ? "Update profiles" : pending == null ? "Check for updates" : "Apply & restart", async () => await CheckUpdates()));
        updateButtons.IsEnabled = !checking && !setupRunning;
        var content = V(0, header, Rule(),
            option("Appearance", "Choose a theme for the dashboard.", themes),
            Rule().Pad(20), option("Accent color", "Minimum and maximum markers stay blue and red.", colors),
            Rule().Pad(20), option("When closing", "You can also exit from the tray menu.", switches),
            Rule().Pad(20), option("Start at sign-in", "Open the dashboard in the notification area.",
                Segments(["Off", "On"], Login.Enabled ? 1 : 0, i =>
                {
                    if (!renderOnly) info = Login.Set(i == 1) ? "Sign-in preference saved." : "Cannot change the sign-in entry.";
                    Rebuild();
                })),
            Rule().Pad(20), option("Data source · " + store.SourceName,
                store.External ? "Read-only connection to the recorder database." : "Local recording runs while this app is open.", source),
            Text(store.Database, 11.5, Sub).Tip(store.Database).Pad(20, 1),
            Rule().Pad(20, 4), StorageOption(),
            Rule().Pad(20), option(driver == null ? "PawnIO driver" : "PawnIO " + driver,
                driver == null ? "Downloads the signed installer from GitHub." :
                store.External ? "The background recorder owns sensor permissions." :
                SensorConnection.Active ? "Sensor service connected. Automatic access is active." :
                Advanced.Active ? "Sensor reader running for this session." :
                SensorConnection.Installed ? "Service disconnected. Enable access for this session." :
                "Read CPU and board sensors for this session.", driverAction),
            Rule().Pad(20), option("CPU power limits", "Adjust PL1 and PL2 using the local power service.",
                powerButton = UI.Button("bolt", "Power limits", OpenLimits)),
            Rule().Pad(20), option("Updates", servicePending ? "Sensor service update available." :
                "Checks GitHub only when you request it.", updateButtons),
            Rule(), Col("*,Auto", Text(info == "" ? "All readings and preferences stay on this PC." : info, 12, Sub), UI.Button("check", "Done", () => { info = ""; Toggle("settings"); }, true)).Pad(20, 12));
        var dialog = WindowFrame(content, Card); dialog.Width = 610; return dialog;
    }
}
