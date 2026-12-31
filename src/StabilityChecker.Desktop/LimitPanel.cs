namespace StabilityChecker.Desktop;

sealed record LimitPlan(int PL1, int PL2)
{
    internal bool Valid => PowerLimits.Valid(PL1, PL2);
}

sealed partial class Dashboard
{
    LimitPlan? savedTargets;
    internal Func<LimitRequest?> ReadBootProfile { get; init; } = LimitRequest.LoadBootProfile;
    internal Func<LimitRequest, Task<LimitReply>> SendPowerRequest { get; init; } = PowerClient.SendAsync;
    PowerDialog? powerDialog;

    internal async void OpenLimits()
    {
        if (powerDialog != null) { powerDialog.Activate(); return; }
        if (disposed || renderOnly || !IsVisible || setupRunning || checking) return;
        panel = "settings";
        powerDialog = new PowerDialog(this, CpuRange.Current);
        Rebuild();
        try { await powerDialog.ShowDialog(this); }
        finally
        {
            powerDialog = null;
            if (!disposed)
            {
                panel = "settings";
                Rebuild();
                powerButton?.Focus();
            }
        }
    }

    Border? powerButton;

    // This window owns every uncommitted edit. Closing it simply drops the draft.
    internal sealed class PowerDialog : Window
    {
        readonly Dashboard host;
        readonly NumericUpDown pl1, pl2;
        readonly TextBlock status = Text("Reading CPU power limits…", 14, Fg, 600);
        readonly TextBlock times = Text("The service refreshes the active limits every 3 seconds.", 12.5, Sub);
        readonly TextBlock longTime = Text("Reading averaging time…", 12.5, Sub);
        readonly TextBlock shortTime = Text("Reading spike window…", 12.5, Sub);
        readonly TextBlock explanation = Text("", 12.5, Ink, 500);
        readonly TextBlock bootText = Text("", 12, Sub);
        readonly TextBlock restoreText = Text("", 12, Sub);
        readonly Border switchHost = Box();
        readonly Border restoreHost = Box();
        readonly Border ok;
        readonly Control fields, profile, body;
        LimitPlan? baseline, startup;
        bool boot, profileKnown, restore, pendingSave, busy, writable;
        readonly CpuRange cpu;
        readonly bool wakeAware = SupportsWake();
        static bool SupportsWake()
        {
            try
            {
                using var service = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                    @"SYSTEM\CurrentControlSet\Services\StabilityCheckerPower");
                return Version.TryParse(service?.GetValue("StabilityCheckerVersion") as string, out var version)
                    && version >= new Version(1, 0, 26);
            }
            catch (Exception) { return false; }
        }
        bool supported => cpu.Supported;
        string readingHint = "Waiting for a live reading from the power service.";
        LimitPlan Input => new(Watts(pl1), Watts(pl2));
        static int Watts(NumericUpDown editor) => int.TryParse(editor.Text, out int watts) ? watts : 0;

        public PowerDialog(Dashboard owner, CpuRange cpu)
        {
            host = owner;
            this.cpu = cpu;
            Title = "CPU power limits";
            FontFamily = owner.FontFamily;
            RequestedThemeVariant = owner.RequestedThemeVariant;
            ShowInTaskbar = false;
            CanResize = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ConfigureWindow(this);
            Width = 560;
            SizeToContent = SizeToContent.Height;
            ReadStartup();
            pl1 = Editor();
            pl2 = Editor();

            var title = Box(H(10, UI.Icon("bolt", 21, Ink), Text(Title, 18, Fg, 600)));
            title.PointerPressed += (_, e) =>
            {
                if (e.GetCurrentPoint(title).Properties.IsLeftButtonPressed) BeginMoveDrag(e);
            };
            var close = Tap(Box(UI.Icon("close", 16), radius: 4, pad: new(6)), Cancel, "Cancel and close");
            var header = Col("*,Auto", title, close);
            var info = Box(V(6, Text(supported ? $"Intel Core {cpu.Model}  ·  CPU package only" : "CPU compatibility", 12, Sub),
                status, times), Bg, 8, Line, new(14));
            if (!supported)
            {
                status.Text = "This CPU is not supported.";
                readingHint = "Requires a supported 12th–14th Gen Intel Core desktop CPU.";
            }

            fields = Col("*,*",
                Field("PL1  ·  Sustained power", pl1, "Limits average CPU package power.", longTime),
                Field("PL2  ·  Short bursts", pl2, "Controls brief spikes in CPU power.", shortTime));
            var restoreRow = Col("*,Auto", V(3, Text("Restore previous CPU limits", 13, Fg, 600), restoreText), restoreHost);
            var profileLabel = Text(wakeAware ? "Apply at startup and check after wake" :
                "Apply saved targets at Windows startup", 14, Fg, 600);
            profileLabel.Tip(wakeAware ? "After wake, reapply only if both limits match the original pair for this boot."
                : "Update the CPU power service using the full installer to enable wake checks.");
            profile = Col("*,Auto", V(4, profileLabel, bootText), switchHost);

            var cancel = UI.Button("close", "Cancel", Cancel);
            ok = UI.Button("check", "OK", async () => await Confirm(), true);
            ok.MinWidth = cancel.MinWidth = 100;
            var footer = H(10, ok, cancel).Middle();
            body = V(13, header, info, fields, V(5, explanation,
                Text(supported ? $"{cpu.Minimum}–{cpu.Maximum} W. Time windows do not set turbo duration. Brief overshoots are possible."
                    : "Monitoring is available independently of power control.", 12, Sub)),
                restoreRow, Rule(), profile, Rule(), footer);
            Content = WindowFrame(body, Card, new(20));
            pl1.PropertyChanged += OnEdit;
            pl2.PropertyChanged += OnEdit;
            pollTimer.Tick += async (_, _) => await Poll();
            Opened += (_, _) =>
            {
                UpdateDraft();
                if (supported) { pollTimer.Start(); _ = Poll(); }
            };
            Closed += (_, _) => { closed = true; pollTimer.Stop(); };
            Closing += (_, e) => { if (busy && e.CloseReason == WindowCloseReason.WindowClosing) e.Cancel = true; };
            AddHandler(KeyDownEvent, (_, e) =>
            {
                if (e.Key == Key.Escape) { e.Handled = true; Cancel(); }
            }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
            KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter && !busy && ok.IsEnabled)
                {
                    e.Handled = true;
                    _ = Confirm();
                }
            };
            RefreshActions();
            UpdateDraft();
        }

        void ReadStartup(bool keepDraft = false)
        {
            try
            {
                var request = host.ReadBootProfile();
                startup = request is { } pair ? new(pair.PL1, pair.PL2) : null;
                profileKnown = true;
                if (!keepDraft) boot = startup != null;
                if (startup != null) host.savedTargets = startup;
            }
            catch { profileKnown = false; }
        }

        NumericUpDown Editor() => new()
        {
            Minimum = cpu.Minimum, Maximum = cpu.Maximum, Increment = 1, FormatString = "0",
            Width = 128, Height = 36, HorizontalAlignment = HorizontalAlignment.Left
        };

        static Control Field(string title, NumericUpDown editor, string first, TextBlock second) =>
            V(7, Text(title, 14, Fg, 600), V(2, Text(first, 12.5, Sub), second),
                H(8, editor, Text("W", 14, Fg)));

        void SetValues(LimitPlan value) { pl1.Value = value.PL1; pl2.Value = value.PL2; }
        void Cancel() { if (!busy) Close(); }
        void Error(string message) { failure = message; times.Text = message; times.Foreground = B(Hot); }
        void OnEdit(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == NumericUpDown.TextProperty) { failure = null; UpdateDraft(); }
        }
        void RefreshActions()
        {
            restoreHost.Child = UI.Button(restore ? "back" : "erase", restore ? "Undo" : "Remove override", () =>
            {
                failure = null;
                restore = !restore;
                RefreshActions();
                UpdateDraft();
            });
            switchHost.Child = host.Segments(["Off", "On"], !profileKnown ? -1 : boot && !restore ? 1 : 0, index =>
            {
                failure = null;
                if (index == 1 && !writable && startup == null) return;
                boot = index == 1;
                RefreshActions();
                UpdateDraft();
            });
        }
        readonly DispatcherTimer pollTimer = new() { Interval = TimeSpan.FromSeconds(3) };
        bool polling, closed;
        int revision;
        string? failure;

        async Task Poll()
        {
            if (polling || closed || busy || !IsVisible || !supported) return;
            if (!profileKnown) { ReadStartup(); RefreshActions(); }
            int started = revision;
            polling = true;
            try
            {
                var reply = await host.SendPowerRequest(new(LimitAction.Read));
                if (closed || busy || started != revision) return;
                if (reply.Code < 0) { Offline(PowerLimits.Describe(reply.Code)); return; }
                ShowReading(reply, "Live");
                // The first live pair initializes blank fields. Never infer active limits
                // from saved preferences or replace an edit during a later refresh.
                var current = Editable(reply.Code);
                writable = (reply.Code & (1 << 30)) == 0;
                readingHint = !writable ? "The CPU power limits are locked."
                    : current == null ? "Current limits are outside the range below. Enter both targets to replace them."
                    : "Live readings refresh every 3 seconds. Edits stay in the fields below.";
                if (current != baseline && !restore && !Edited && !ProfileChanged &&
                    !pl1.IsKeyboardFocusWithin && !pl2.IsKeyboardFocusWithin)
                {
                    baseline = current;
                    if (current != null) SetValues(current);
                    else { pl1.Value = null; pl2.Value = null; }
                }
                UpdateDraft();
            }
            catch (Exception)
            {
                if (!closed && !busy && started == revision) Offline(PowerLimits.Describe(-6));
            }
            finally { polling = false; }
        }

        void Offline(string message)
        {
            status.Text = message;
            status.Foreground = B(Hot);
            writable = false;
            readingHint = "No live reading. Retrying while this dialog is open.";
            UpdateDraft();
        }

        LimitPlan? Editable(int code)
        {
            int a = code & 32767, b = (code >> 15) & 32767;
            return (a | b) % 8 == 0 && cpu.Allows(a / 8, b / 8) ? new(a / 8, b / 8) : null;
        }

        void ShowReading(LimitReply reply, string state)
        {
            var (tau, burst) = PowerLimits.Windows(reply.Units, reply.Limits);
            status.Foreground = B(Fg);
            status.Text = $"{DateTime.Now:HH:mm:ss}   {state}   " + PowerLimits.Describe(reply.Code);

            longTime.Text = $"Averaging time (Tau) is {tau}.";
            shortTime.Text = $"Register window is {burst}.";
        }
        bool ProfileChanged => boot != (startup != null) || pendingSave;
        bool Edited => baseline != null ? Input != baseline : !string.IsNullOrEmpty(pl1.Text) || !string.IsNullOrEmpty(pl2.Text);
        bool NeedsPair => Edited || (boot && startup == null);
        bool CanConfirm => profileKnown && (restore ? supported :
            (!NeedsPair || (writable && cpu.Allows(Input.PL1, Input.PL2))));

        void UpdateDraft()
        {
            var pair = Input;
            explanation.Text = baseline == null && !writable ? "The fields show the active limits after the first reading."
                : !cpu.Allows(pair.PL1, pair.PL2) ? $"Use whole watts from {cpu.Minimum} to {cpu.Maximum}. PL2 must be at least PL1."
                : pair.PL1 == pair.PL2 ? $"Both targets are {pair.PL1} W. PL2 allows no extra power above PL1."
                : $"PL2 allows up to {pair.PL2 - pair.PL1} W more than PL1 for short bursts.";
            var nextBoot = Edited || ProfileChanged ? pair : startup;
            bootText.Text = !profileKnown ? "Could not read the startup profile. Retrying…"
                : !boot || restore ? "The service will leave CPU limits unchanged."
                : nextBoot is { Valid: true }
                    ? $"PL1 {nextBoot.PL1} W / PL2 {nextBoot.PL2} W" +
                        (wakeAware ? " at service start. Check 3 s after wake." : " at Windows startup or service restart.")
                    : "Enter valid limits for the startup profile.";
            restoreText.Text = restore ? "OK restores previous limits and turns off startup." : "Turns off the startup profile. Keeps saved targets.";
            if (failure == null)
            {
                times.Foreground = B(Sub);
                times.Text = readingHint;
            }
            fields.IsEnabled = !restore && profileKnown && writable;
            // A saved startup override can still be turned off without a CPU reading.
            profile.IsEnabled = !restore && profileKnown && (writable || startup != null);
            restoreHost.IsEnabled = supported && profileKnown;
            ok.IsEnabled = CanConfirm;
            ok.Opacity = ok.IsEnabled ? 1 : .45;
        }

        // Only OK commits the draft. If saving fails after a verified change,
        // retry the save without issuing a second CPU write.
        async Task Confirm()
        {
            if (busy || !CanConfirm) return;
            // Another client (or a service request whose reply was lost) may have
            // changed the profile. Never silently close over a different setting.
            var known = startup;
            ReadStartup(keepDraft: true);
            if (!profileKnown || known != startup)
            {
                if (profileKnown) boot = startup != null;
                Error(profileKnown ? "Startup profile changed. Review it before confirming."
                    : "Cannot verify the startup profile.");
                RefreshActions();
                UpdateDraft();
                return;
            }
            var value = Input;
            bool write = !restore && Edited;
            if (!write && !restore && !ProfileChanged) { Close(); return; }
            revision++;
            failure = null;
            busy = true;
            body.IsEnabled = false;
            status.Foreground = B(Fg);
            status.Text = "Applying changes…";
            bool success = false;
            try
            {
                if (restore)
                    success = await Restore();
                else
                {
                    if (write)
                    {
                        if (!await Hardware(new(LimitAction.Apply, value.PL1, value.PL2))) return;
                        baseline = value;
                        pendingSave = true;
                    }
                    if (ProfileChanged && !await CommitProfile(value)) return;
                    success = true;
                }
            }
            catch (UnauthorizedAccessException) { Error("Power service access denied for this Windows account."); }
            catch (Exception) { Error("Could not verify changes. Check the power service."); }
            finally
            {
                if (failure != null) status.Text = "Could not verify all changes.";
                busy = false;
                body.IsEnabled = true;
                RefreshActions();
                UpdateDraft();
            }
            if (success) Close();
        }

        async Task<bool> CommitProfile(LimitPlan value)
        {
            bool rememberPair = pendingSave || boot;
            if (boot ? startup != value : startup != null)
            {
                var request = boot ? new LimitRequest(LimitAction.EnableBoot, value.PL1, value.PL2)
                    : new LimitRequest(LimitAction.DisableBoot);
                var expected = boot ? value : null;
                // The registry is authoritative even when the pipe disconnects
                // after the service has committed the change.
                try { await host.SendPowerRequest(request); }
                catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException) { }
                ReadStartup(keepDraft: true);
                if (!profileKnown || startup != expected)
                {
                    Error("Could not verify the startup profile. Check the power service.");
                    return false;
                }
            }
            // Disabling startup alone must not replace the saved pair with an
            // unrelated live reading (or with empty fields while offline).
            if (!rememberPair) return true;
            var previous = host.savedTargets;
            host.savedTargets = value;
            pendingSave = true;
            if (host.Remember()) { pendingSave = false; return true; }
            host.savedTargets = previous;
            Error("Could not save local preferences. Check the startup profile.");
            return false;
        }

        async Task<bool> Restore()
        {
            if (host.savedTargets != null && !host.Remember())
            {
                Error("Could not preserve saved targets. Limits unchanged.");
                return false;
            }
            bool restored;
            try { restored = await Hardware(new(LimitAction.Restore)); }
            finally { ReadStartup(); }
            if (!restored) return false;
            restore = pendingSave = false;
            if (!profileKnown) { Error("Limits restored. Check the startup profile."); return false; }
            if (boot) { Error("Limits restored. Startup profile is still on."); return false; }
            return true;
        }

        async Task<bool> Hardware(LimitRequest request)
        {
            var reply = await host.SendPowerRequest(request);
            int code = reply.Code;
            if (code < 0)
            {
                Error(request.Action == LimitAction.Restore && code == -4
                    ? "Update the power service to restore previous limits." : PowerLimits.Describe(code));
                return false;
            }
            bool applying = request.Action == LimitAction.Apply;
            if ((code & (1 << 30)) != 0) { Error("CPU limits are locked. Active limits unchanged."); return false; }
            if (applying && code != (request.PL1 * 8 | (request.PL2 * 8 << 15)))
            {
                Error("The requested limits could not be verified.");
                return false;
            }
            if (!applying && Editable(code) is { } original)
            {
                baseline = original;
                SetValues(original);
            }
            ShowReading(reply, applying ? "Verified" : "Restored");
            return true;
        }
    }
}
