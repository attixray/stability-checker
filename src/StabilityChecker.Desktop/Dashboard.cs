using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using Avalonia.Controls.Primitives;
using Avalonia.Styling;
using System.Text;
using Prefs = StabilityChecker.Desktop.Settings;
namespace StabilityChecker.Desktop;

sealed partial class Dashboard : Window
{
    readonly Samples current = new(false), previous = new(true);
    Samples data;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly List<Action> updates = [];
    readonly bool renderOnly;
    readonly Prefs initialPrefs;
    SensorStore store;
    string? customFile;
    bool fetching, disposed, sensorOfferSeen;
    bool readerActive;
    string problem = "";
    string Status => data.Prior ? (data.Count == 0 ? "No recording" : "Saved session") : paused ? "View paused" : problem != "" ? "Disconnected" :
        current.Count == 0 ? "Connecting" : !Fresh ? "Stale" : MissingBoard ? "Partial data" : "Live";
    bool Fresh => current.Count > 0 && DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - current.LastMs is >= -2000 and < 5500;
    bool MissingBoard => !double.IsFinite(current.Get(Signal.Heat, current.Now)) || !double.IsFinite(current.Get(Signal.CoreV, current.Now));
    string StatusColor => data.Prior ? Quiet : paused ? "#F4B94E" : problem != "" ? Hot : Fresh && !MissingBoard ? Good : "#F4B94E";
    enum View { Overview, Extremes, Events }
    View page;
    bool paused;
    Signal fanCard = Signal.Fan;
    int minutes = 60, group;
    int? pinned;
    int hiddenThrottleMask;
    int VisibleThrottles => data.ThrottleMask & ~hiddenThrottleMask;

    string panel = "", notice = "";
    DateTime noticeUntil;
    public Dashboard(SensorStore source, Prefs prefs, bool render = false)
    {
        store = source; data = current; renderOnly = render;
        recordings = new(previous, current);
        initialPrefs = prefs;
        sensorOfferSeen = prefs.SensorOfferSeen;
        hiddenThrottleMask = prefs.HiddenThrottleMask;
        if (!render && prefs.SavedLimits is { Valid: true } saved) savedTargets = saved;
        var initialChart = renderOnly ? ChartPreferences.FirstRun : prefs.Chart ?? ChartPreferences.FirstRun;
        (candleMode, preferredBody, minutes) = initialChart.Restore(selection);
        Light = prefs.Light; Accent = prefs.Accent; closeToTray = prefs.CloseToTray; customFile = prefs.Database;
        Title = "Stability Checker"; Width = 1120; Height = 804; MinWidth = 960; MinHeight = 708;
        FontFamily = new FontFamily("Segoe UI");
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ConfigureWindow(this);
        CanResize = true;
        // Windows shortcuts and snapping can change the state without the caption buttons.
        PropertyChanged += (_, e) =>
        {
            if (e.Property == WindowStateProperty && !disposed && WindowState != WindowState.Minimized)
                Rebuild();
        };
        // Handle the global shortcut before a focused button consumes Space.
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Space || e.KeyModifiers != KeyModifiers.Control) return;
            e.Handled = true;
            Pause();
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        KeyDown += (_, e) =>
        {
            if (Navigate(e.Key, e.KeyModifiers)) { e.Handled = true; return; }
            if (e.Key == Key.Escape) { panel = ""; pinned = null; Rebuild(); e.Handled = true; }
        };
        timer.Tick += (_, _) => Refresh();
        Opened += (_, _) => StartMonitoring();
        Closed += (_, _) => { disposed = true; timer.Stop(); quickView?.Close(); tray?.Dispose(); store.Dispose(); };
        Rebuild();
    }
    internal void StartMonitoring()
    {
        if (renderOnly || disposed || tray != null) return;
        InitTray();
        timer.Start();
        Refresh();
    }
    void Apply(Batch b)
    {
        if (b.Reset) { current.Replace(b.Boot, b.Frames); pinned = null; }
        else current.Append(b.Frames);
        if (b.Before != null) previous.Replace(b.PriorBoot, b.Before);
        recordings.Update(b.Older, b.Earliest);
        if (data.Prior && !recordings.History.Contains(data))
        {
            data = recordings.First;
            pinned = data.Count == 0 ? null : data.First;
        }
        if (b.Reset && Program.OpenPrevious && previous.Count > 0)
        {
            Program.OpenPrevious = false;
            data = previous; minutes = 5; pinned = previous.Now;
        }
    }
    async void Refresh()
    {
        if (fetching || disposed || renderOnly) return;
        fetching = true;
        string oldStatus = Status;
        bool first = current.Count == 0;
        var oldSession = data;
        int oldRevision = data.ChannelRevision;
        int oldSessionCount = recordings.History.Count();
        var active = store;
        try
        {
            var b = current.Boot; var t = current.LastMs; var p = previous.Boot;
            if (paused)
            {
                if (!active.External) await Task.Run(active.RecordOnly);
            }
            else
            {
                var batch = await Task.Run(() => active.Poll(b, t, p));
                if (disposed || active != store) return;
                if (!paused) Apply(batch);
                problem = "";
            }
        }
        catch (Exception ex) { problem = ex is FileNotFoundException ? "Recorder file not found. Open Settings." : "Cannot read sensor data. Check Settings."; }
        finally { fetching = false; }
        if (disposed) return;
        if (notice != "" && DateTime.UtcNow >= noticeUntil) notice = "";
        if (pinned.HasValue && pinned.Value < data.First) pinned = data.Count == 0 ? null : data.First;
        if (!sensorOfferSeen && IsVisible && panel == "" && !store.External && !Advanced.Active &&
            !SensorConnection.Installed && !setupRunning && !paused && !data.Prior && current.Count > 0)
        {
            sensorOfferSeen = true;
            panel = "sensors";
            Remember();
            Rebuild();
        }
        else if (readerActive != Advanced.Active || oldRevision != data.ChannelRevision || (page == View.Overview && fanCard != data.FanCard) || oldStatus != Status || oldSession != data || oldSessionCount != recordings.History.Count() ||
            (first && current.Count > 0)) Rebuild();
        else foreach (var update in updates) update();
        readerActive = Advanced.Active;
        SetTray();
    }
    bool Remember()
    {
        if (renderOnly) return false;
        var prefs = initialPrefs with
        {
            Light = Light, Accent = Accent, CloseToTray = closeToTray, Database = customFile,
            SensorOfferSeen = sensorOfferSeen,
            HiddenThrottleMask = hiddenThrottleMask,
            SavedLimits = savedTargets,
            Chart = ChartPreferences.Capture(selection, candleMode.HasValue, preferredBody, minutes)
        };
        if (!prefs.Save())
        {
            notice = "Could not save preferences"; noticeUntil = DateTime.UtcNow.AddSeconds(5);
            return false;
        }
        return true;
    }
    void Update(Action fn) { updates.Add(fn); fn(); }
    TextBlock Changing(Func<string> fn, double size = 13, string? color = null, int weight = 400)
    {
        var t = Text("", size, color, weight); Update(() => t.Text = fn()); return t;
    }
    void Pause() { paused = !paused; pinned = null; panel = ""; SetTray(); Rebuild(); if (!paused) Refresh(); }
    void SelectMetric(Signal s, int? anchor = null)
    {
        page = View.Overview; selected = s; pinned = anchor ?? pinned; panel = "";
        if (anchor.HasValue) minutes = 60;
        Remember();
        Rebuild();
    }
    void Toggle(string name) { panel = panel == name ? "" : name; Rebuild(); }
    void Rebuild()
    {
        updates.Clear();
        RequestedThemeVariant = Light ? ThemeVariant.Light : ThemeVariant.Dark;
        var root = new Grid();
        Control body = data.Prior && data.Count == 0 ? NoPrevious() : page switch { View.Extremes => Extremes(), View.Events => History(), _ => Overview() };
        root.Children.Add(Row("44,57,*,40", TitleBar(), Toolbar(), body, Footer()));
        if (panel != "") root.Children.Add(Overlay());
        if (powerDialog != null) root.Children.Add(Box(fill: "#8106090E"));
        else AddResizeHandles(root);
        Content = WindowFrame(root, Bg, square: WindowState is WindowState.Maximized or WindowState.FullScreen);
    }
    void AddResizeHandles(Grid g)
    {
        if (WindowState is WindowState.Maximized or WindowState.FullScreen) return;
        foreach (var (edge, cur, hor, ver) in new[]{
            (WindowEdge.West,StandardCursorType.SizeWestEast,HorizontalAlignment.Left,VerticalAlignment.Stretch),
            (WindowEdge.East,StandardCursorType.SizeWestEast,HorizontalAlignment.Right,VerticalAlignment.Stretch),
            (WindowEdge.North,StandardCursorType.SizeNorthSouth,HorizontalAlignment.Stretch,VerticalAlignment.Top),
            (WindowEdge.South,StandardCursorType.SizeNorthSouth,HorizontalAlignment.Stretch,VerticalAlignment.Bottom),
            (WindowEdge.SouthEast,StandardCursorType.BottomRightCorner,HorizontalAlignment.Right,VerticalAlignment.Bottom),
            (WindowEdge.SouthWest,StandardCursorType.BottomLeftCorner,HorizontalAlignment.Left,VerticalAlignment.Bottom),
            (WindowEdge.NorthEast,StandardCursorType.TopRightCorner,HorizontalAlignment.Right,VerticalAlignment.Top),
            (WindowEdge.NorthWest,StandardCursorType.TopLeftCorner,HorizontalAlignment.Left,VerticalAlignment.Top)
        })
        {
            var b = Box(); b.HorizontalAlignment = hor; b.VerticalAlignment = ver; b.Cursor = new(cur);
            bool corner = hor != HorizontalAlignment.Stretch && ver != VerticalAlignment.Stretch;
            if (hor != HorizontalAlignment.Stretch) b.Width = corner ? 8 : 4;
            if (ver != VerticalAlignment.Stretch) b.Height = corner ? 8 : 4;
            b.PointerPressed += (_, e) => { if (e.GetCurrentPoint(b).Properties.IsLeftButtonPressed) BeginResizeDrag(edge, e); };
            g.Children.Add(b);
        }
    }
    void MaximizeOrRestore()
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }
    Control TitleBar()
    {
        var badge = Text(Program.Version, 11, Quiet, 500);
        var title = Box(H(10, Mark(24), Text("Stability Checker", 16, Fg, 600), badge), pad: new Thickness(16, 0, 0, 0));
        title.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(title).Properties.IsLeftButtonPressed) return;
            if (e.ClickCount == 2) MaximizeOrRestore(); else BeginMoveDrag(e);
        };
        Border Caption(string key, string alt, Action click)
        {
            var b = Tap(Box(UI.Icon(key, key == "gear" ? 19 : 16, key == "gear" ? Sub : Fg)), click, alt, key == "close" ? "#B43740" : Hover);
            b.Width = 45; return b;
        }
        var buttons = Col("46,1,45,45,45", Caption("gear", "Settings", () => Toggle("settings")), Rule(true),
            Caption("min", "Minimize", () => WindowState = WindowState.Minimized),
            Caption(WindowState == WindowState.Maximized ? "restore" : "max", "Maximize or restore", MaximizeOrRestore),
            Caption("close", "Exit Stability Checker", () => Close()));
        return Box(Col("*,Auto", title, buttons), Bar);
    }
    Control Toolbar()
    {
        Control Tab(string name, string icon, bool active, Action go)
        {
            var c = active ? Ink : Sub;
            var tab = Tap(Box(Row("*,2", H(8, UI.Icon(icon, 17, c), Text(name, 14, c, 600)).Pad(5), Box(fill: active ? Ink : null))), go);
            tab.Height = 47; return tab;
        }
        void Open(View view) { page = view; pinned = null; panel = ""; Rebuild(); }
        var tabs = H(18, Tab("Overview", "home", page == View.Overview, () => Open(View.Overview)),
            Tab("Min & Max", "peak", page == View.Extremes, () => Open(View.Extremes)),
            Tab("Event log", "history", page == View.Events, () => Open(View.Events)));
        var session = Tap(Box(H(10, UI.Icon(data.Prior ? "history" : "time", 16), Text(data == previous ? "Before restart" : data.Prior ? $"Boot {data.Boot}" : "Current session", 13, Fg, 500), UI.Icon("down", 14)), Card, 6, Line, new(12, 0)), () => Toggle("sessions"), "Choose a recording session");
        session.Height = 34;
        var tools = H(9, session);
        if (!data.Prior) tools.Children.Add(UI.Button(paused ? "play" : "pause", paused ? "Resume" : "Pause view", Pause, false, "Freeze the view without interrupting collection (Ctrl+Space)"));
        tools.Children.Add(UI.Button("export", "Export CSV", async () => await SaveSamples(), true,
            page == View.Extremes ? "Export minima, maxima and their times for this range" : "Export recorded sensor data"));
        return Col("*,Auto", tabs, tools).Pad(18);
    }
    async Task SaveSamples()
    {
        if (renderOnly) return;
        if (data.Count == 0) { notice = "No readings to export"; noticeUntil = DateTime.UtcNow.AddSeconds(4); Rebuild(); return; }
        try
        {
            bool peaks = page == View.Extremes;
            var csv = peaks ? data.ExportExtremes(minutes) : data.Export();
            var dest = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = peaks ? "Export sensor minima and maxima" : "Export readings",
                SuggestedFileName = peaks ? $"StabilityChecker-min-max-{minutes}min-{data.CsvName}.csv" : $"StabilityChecker-{data.CsvName}.csv",
                DefaultExtension = "csv",
                FileTypeChoices = [new("CSV file") { Patterns = ["*.csv"] }]
            });
            if (dest == null) return;
            await using (var stream = await dest.OpenWriteAsync())
            {
                if (stream.CanSeek) stream.SetLength(0);
                await using var writer = new StreamWriter(stream, new UTF8Encoding(true));
                await writer.WriteAsync(csv);
            }
            notice = "CSV saved";
        }
        catch (Exception) { notice = "Export failed. Try another location."; }
        noticeUntil = DateTime.UtcNow.AddSeconds(5);
        Rebuild();
    }
    Control Footer()
    {
        var stateDot = Dot(StatusColor, 8);
        Update(() => stateDot.Background = B(pinned.HasValue ? Ink : StatusColor));
        var status = H(7, stateDot, Changing(() => pinned.HasValue ? "Inspecting" : Status, 12.5, Fg, 600), Rule(true).Pad(5),
            Text(store.SourceName, 12, Sub), Text("·", 12, Quiet), Changing(() => data.DateAt(CursorSlot), 12, Sub),
            Changing(() => data.Time(CursorSlot), 12, Sub));
        status.Tip(store.Database);
        var notes = Changing(() => notice != "" ? notice : problem != "" ? problem : (!store.External && MissingBoard ? "Check sensor access in Settings" : ""), 12, problem == "" ? Sub : Hot, 500).Middle();
        var tr = Tap(Box(H(7, UI.Icon("tray", 16), Text("Quick view", 12, Sub, 500)), radius: 5, pad: new(7, 5)), () => OpenQuickView(fromTray: false), "Show compact CPU readings");
        var min = Tap(Box(H(7, UI.Icon("down", 14), Text("Hide to tray", 12, Sub, 500)), radius: 5, pad: new(7, 5)), HideToTray, "Hide this window and keep Stability Checker in the notification area");
        if (pending != null)
            return Col("Auto,*,Auto", status, Tap(Box(Text("Update available", 12, Ink, 600), radius: 5, pad: new(8, 4)).Middle(), () => Toggle("settings")), H(8, tr, Rule(true), min)).Pad(18);
        if (!store.External && !Advanced.Active && !renderOnly && !data.Prior && problem == "")
        {
            string access = SensorConnection.Installed ? "Sensor service · check access" :
                Advanced.DriverVersion == null ? "Set up sensors" : "Enable sensors";
            return Col("Auto,*,Auto", status, Tap(Box(Text(access, 12, Ink, 600), radius: 5, pad: new(8, 4)).Middle(),
                () => Toggle("settings")), H(8, tr, Rule(true), min)).Pad(18);
        }
        return Col("Auto,*,Auto", status, notes, H(8, tr, Rule(true), min)).Pad(18);
    }
    Control Overview()
    {
        fanCard = data.FanCard;
        var cards = Col("*,9,*,9,*,9,*,9,*,9,*", MetricCard(Signal.Heat), new Border(),
            MetricCard(Signal.Power), new Border(), MetricCard(Signal.Load), new Border(),
            MetricCard(Signal.Gpu), new Border(), MetricCard(fanCard), new Border(), MetricCard(Signal.Clock));
        var graphRow = selection.Channels.Count > 1 ? Comparison() : Col("2.14*,14,*", Chart(), new Border(), Activity());
        var result = Row("120,10,*,8,44,8,0.90*", cards, new Border(), graphRow, new Border(), Timeline(), new Border(), Table());
        result.RowDefinitions[6].MaxHeight = 212;
        result.Margin = new(18, 6, 18, 0); return result;
    }
    Control MetricCard(Signal s)
    {
        var m = s.Metric;
        string color = Tone(m.Color);
        bool active = selection.Channels.Contains(s);
        var currentNumber = Changing(() => m.Number(data.Get(s, CursorSlot)), s.IsFan || s == Signal.Clock ? 23 : 26, Fg, 600);
        var unit = Text(m.Unit, 13, Sub, 500); unit.Margin = new(0, 8, 0, 0);
        var spark = new TracePlot(data, s, spark: true) { Height = 39, VerticalAlignment = VerticalAlignment.Center };
        Update(spark.InvalidateVisual);
        Control CardValue(bool min)
        {
            var c = min ? MinColor : MaxColor;
            return Col("Auto,*", H(3, Dot(c, 6), Text(min ? "Min" : "Max", 11, Sub),
                Changing(() => m.Format(min ? data.Window(s).Stats.Min : data.Window(s).Stats.Max), 11, Fg, 600)),
                Changing(() => min ? data.MinTime(data.Window(s).Stats) : data.MaxTime(data.Window(s).Stats), 11, Sub).Right());
        }
        var card = Row("21,*,18,18",
            H(6, UI.Icon(m.Icon, 16, color), Text(s.IsFan ? m.Name.Split(" · ")[0] : m.Name, 13, active ? Fg : Sub, 600)),
            Col("Auto,7,*", H(4, currentNumber, unit), new Border(), spark),
            CardValue(true), CardValue(false));
        var box = Box(card, active ? Tint(color, Light ? (byte)18 : (byte)22) : Card, 9,
            active ? color : Line, new(7, 11, 7, 10));
        return SensorTarget(box, s, active ? Tint(color, 42) : Hover);
    }
    Control Segments(string[] items, int active, Action<int> change, double padding = 11)
    {
        var h = H(1);
        for (int i = 0; i < items.Length; i++)
        {
            int index = i;
            var chip = Tap(Box(Text(items[i], 12.5, i == active ? Ink : Sub, i == active ? 600 : 400).Middle(), i == active ? Tint(Accent, Light ? (byte)38 : (byte)33) : null, 4,
                pad: new Thickness(padding, 0)), () => change(index), null, i == active ? Tint(Accent, 54) : Hover);
            chip.Height = 25; h.Children.Add(chip);
        }
        var border = Box(h, Light ? "#F3F5F8" : "#15171B", 6, Line, new(2)); border.VerticalAlignment = VerticalAlignment.Center;
        return border;
    }
    Control RangePicker() => Segments(["5 min", "15 min", "60 min"], minutes == 5 ? 0 : minutes == 15 ? 1 : 2,
        i => { minutes = new[] { 5, 15, 60 }[i]; Remember(); Rebuild(); }, 8);
    CandleBody? candleMode;
    CandleBody preferredBody = CandleBody.Median;
    Control ChartControls()
    {
        var mode = Segments(["Line", "Candles"], candleMode.HasValue ? 1 : 0, index =>
        {
            candleMode = index == 0 ? null : preferredBody;
            Remember();
            Rebuild();
        }, 8);
        var controls = H(7, mode);
        if (candleMode.HasValue)
        {
            var choice = new ComboBox
            {
                ItemsSource = Enum.GetNames<CandleBody>(), SelectedIndex = (int)preferredBody,
                Width = 102, Height = 31, MinHeight = 29, FontSize = 12.5,
                Padding = new(8, 3), VerticalContentAlignment = VerticalAlignment.Center,
                Background = B(Bg), Foreground = B(Ink), BorderBrush = B(Line)
            };
            string description = preferredBody switch
            {
                CandleBody.Median => "P25–P75 body with the median marked inside.",
                CandleBody.Average => "Mean ± one population SD, clipped to the low and high. The mark shows the mean.",
                _ => "First to last reading. Hollow rises, filled falls."
            };
            choice.Tip($"{minutes} s candles. {description} Wicks show the low and high.");
            choice.SelectionChanged += (_, _) =>
            {
                if (choice.SelectedIndex < 0 || preferredBody == (CandleBody)choice.SelectedIndex) return;
                preferredBody = (CandleBody)choice.SelectedIndex;
                candleMode = preferredBody;
                Remember();
                Dispatcher.UIThread.Post(Rebuild);
            };
            controls.Children.Add(choice);
        }
        controls.Children.Add(RangePicker());
        return controls;
    }
    Control Chart()
    {
        var m = selected.Metric;
        var plot = new TracePlot(data, selected, minutes, false, () => pinned, Seek)
            { Candles = candleMode, ThrottleMask = VisibleThrottles };
        Update(plot.InvalidateVisual);
        var header = H(9, UI.Icon("pulse", 20, Tone(m.Color)), Text(m.Name, m.Name.Length > 20 ? 14 : 16, Fg, 600));
        if (selected.Estimated)
            header.Children.Add(Box(Text("EST", 10, Sub, 600), Hover, 4, Line, new(5, 1)).Tip("Estimated voltage from a board sensor"));
        var head = Col("*,Auto", header, ChartControls()).Pad(15);
        var stat = data.ChartStats(selected, minutes, pinned);
        Update(() => stat = data.ChartStats(selected, minutes, pinned));
        Control ChartExtreme(bool min)
        {
            var color = min ? MinColor : MaxColor;
            return H(5, Dot(color, 7), Text(min ? "Min" : "Max", 12, Sub),
                Changing(() => m.Format(min ? stat.Min : stat.Max), 12.5, color, 600),
                Changing(() => min ? data.MinTime(stat) : data.MaxTime(stat), 11.5, Sub));
        }
        var summary = H(12, ChartExtreme(true), ChartExtreme(false),
            H(5, Text("Avg", 12, Quiet), Changing(() => m.Average(stat.Mean), 12, Fg, 600)));
        var key = H(7, Box(fill: Tint("#F7B54D", 105), radius: 1).Middle(), Changing(() => string.Format("{0} missing", data.Viewport(minutes, pinned).Count - stat.Count), 12, Sub));
        key.Children[0].Width = 9; key.Children[0].Height = 11;
        Update(() => key.IsVisible = stat.Count < data.Viewport(minutes, pinned).Count);
        var foot = Col("*,Auto", summary, key).Pad(18);
        return Box(Row("50,*,1,38", head, plot.Pad(7), Rule(), foot), Card, 9, Line);
    }
    Control EventLine(Incident e, bool expanded = false)
    {
        var c = Tone(e.Color);
        var symbol = Box(UI.Icon(e.Icon, 18, c), Tint(e.Color, 28), 7).Middle(); symbol.Width = 32; symbol.Height = 32;
        var title = V(3, Text(e.Title, 13.5, Fg, 600), Text(e.Detail, 12, Sub));
        var ts = Text(data.Time(e.Second), 12, Quiet, 500);
        Control content = expanded ?
            Col("105,40,*,170,80", ts, symbol, title, Text(e.Channel.Metric.Name, 13, Sub), H(6, Text("Inspect", 12, Ink), UI.Icon("right", 14, Ink))) :
            Col("33,11,*,Auto", symbol, new Border(), title, ts);
        return Tap(Box(content, pad: new Thickness(15, 0)), () => SelectMetric(e.Channel, e.Second), "Inspect this event on the graph");
    }
    Control Activity()
    {
        var see = Tap(Box(H(5, Text("View all", 12.5, Ink, 600), UI.Icon("arrow", 15, Ink)), radius: 5, pad: new(5, 4)), () => { page = View.Events; Rebuild(); });
        var title = Col("*,Auto", Text("Recent events", 16, Fg, 600), see).Pad(16);
        return Box(Row("46,*", title, EventList(false)), Card, 9, Line);
    }
    Control EventList(bool all)
    {
        Border host = Box();
        Incident[]? shown = null;
        Update(() =>
        {
            var rows = data.Events().Take(all ? int.MaxValue : 3).ToArray();
            if (shown != null && rows.SequenceEqual(shown)) return;
            shown = rows;
            if (rows.Length == 0) { host.Child = Text("No events in this session", 13, Sub).Middle(); return; }
            var parts = new List<Control>(); string shape = "";
            foreach (var item in rows)
            {
                parts.Add(Rule().Pad(15)); parts.Add(EventLine(item, all));
                shape += all ? "1,58," : "1,*,";
            }
            if (!all) for (int j = rows.Length; j < 3; j++) { shape += "*,"; parts.Add(new Border()); }
            host.Child = Row(shape.TrimEnd(','), parts.ToArray());
        });
        return host;
    }
    Control NoPrevious()
    {
        var view = Box(V(15, UI.Icon("history", 32, Sub), Text("No previous session yet", 20, Fg, 600).Middle(),
            Text("Retained readings will appear here after your next restart.", 14, Sub).Middle(),
            UI.Button("back", "Current session", () => { data = current; panel = ""; Rebuild(); }, true).Middle()).Middle(), Card, 9, Line);
        view.Margin = new(18, 6, 18, 0); return view;
    }
    Control Table()
    {
        bool hasBattery = data.Table(3).Length > 0;
        if (!hasBattery && group == 3) group = 2;
        string[] tabs = hasBattery ? ["Voltages", "Cooling", "Processors", "Battery"] : ["Voltages", "Cooling", "Processors"];
        var top = Col("*,Auto", H(9, UI.Icon("table", 18, Ink), Text("Sensor readings", 16, Fg, 600), Rule(true).Pad(4), Text("Ctrl + click to compare", 12, Sub)),
            Segments(tabs, group, i => { group = i; Rebuild(); })).Pad(16);
        const string cols = "2.1*,1.6*,1*,1*,2.05*,2.05*";
        Control header = Col(cols, Text("Sensor", 12, Sub), Text("Last 60 min", 12, Sub), Changing(() => pinned.HasValue ? "Selected" : data.Prior ? "Last" : "Current", 12, Sub).Right(),
            Text("Average", 12, Sub).Right(), ExtremeHeader(true, true), ExtremeHeader(false, true)).Pad(18);
        var items = new List<Control>();
        foreach (Signal s in data.Table(group))
        {
            var m = s.Metric; var color = Tone(m.Color);
            var spark = new TracePlot(data, s, spark: true) { Height = 22, MaxWidth = 166, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center };
            Update(spark.InvalidateVisual);
            var label = H(8, Dot(color, 7), Text(m.Name, 13, Fg, 500));
            if (s.IsBattery && m.Unit == "W") label.Tip("Positive power charges the battery. Negative power discharges it.");
            if (s.Estimated) label.Children.Add(Box(Text("EST", 9.5, Sub, 600), Hover, 4, Line, new(5, 1)).Tip("Estimated from a board sensor. Not a calibrated PSU measurement."));
            var cells = Col(cols, label, spark, Changing(() => m.Format(data.Get(s, CursorSlot)), 13, Fg, 600).Right(),
                Changing(() => m.Average(data.Window(s).Stats.Mean), 13, Sub).Right(),
                ExtremeCell(s, () => data.Window(s).Stats, true, 60, true),
                ExtremeCell(s, () => data.Window(s).Stats, false, 60, true));
            items.Add(Rule());
            var row = SensorTarget(Box(cells.Pad(18), selection.Channels.Contains(s) ? Tint(color, 26) : null), s);
            row.Height = 33;
            items.Add(row);
        }
        return Box(Row("48,27,*", top, Box(header, Light ? "#F1F4F7" : "#191C20"),
            new ScrollViewer { Content = V(0, items.ToArray()) }), Card, 9, Line);
    }
    Control History()
    {
        var header = Col("*,Auto", Text("Event log", 18, Fg, 600), Text(data.DateLabel + "  ·  " + (data.Prior ? "Before restart" : "Current session"), 12, Sub)).Pad(18);
        var columns = Box(Col("105,40,*,170,80", Text("Time", 12, Sub), new Border(), Text("Event", 12, Sub), Text("Sensor", 12, Sub), new Border()).Pad(15), Bg);
        var list = new ScrollViewer { Content = EventList(true) };
        var box = Box(Row("52,30,*", header, columns, list), Card, 9, Line); box.Margin = new(18, 6, 18, 0); return box;
    }
}
