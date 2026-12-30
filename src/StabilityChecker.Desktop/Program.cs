using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Themes.Fluent;
using System.Globalization;
using Microsoft.Win32;
using Velopack;
using System.Security.Principal;
using System.Reflection;
namespace StabilityChecker.Desktop;

static class Login
{
    const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string Name = "StabilityChecker.Desktop";
    static string Command => "\"" + Environment.ProcessPath + "\" --tray";
    public static bool Enabled
    {
        get { try { using var reg = Registry.CurrentUser.OpenSubKey(Key); return string.Equals(reg?.GetValue(Name) as string, Command, StringComparison.OrdinalIgnoreCase); } catch { return false; } }
    }
    public static bool Set(bool on)
    {
        try
        {
            using var reg = Registry.CurrentUser.CreateSubKey(Key, true);
            if (on) reg.SetValue(Name, Command, RegistryValueKind.String);
            else if (Enabled) reg.DeleteValue(Name, false);
            return Enabled == on;
        }
        catch { return false; }
    }
}

static class Program
{
    internal static string Version => typeof(Program).Assembly.GetName().Version!.ToString(3);
    internal static string? CheckPath;
    internal static bool StartTray, OpenPrevious, StartComparison;
    internal static bool RestartedAfterUpdate;
    internal static EventWaitHandle? Activation;
    internal static string? Database;
    [STAThread]
    public static int Main(string[] args)
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
        if (args is ["--sensor-reader", var parent, var tag])
        {
            try { return Advanced.RunReader(parent, tag); } catch { return 8; }
        }
        VelopackApp.Build().SetAutoApplyOnStartup(false)
            .OnRestarted(_ => RestartedAfterUpdate = true)
            .OnBeforeUninstallFastCallback(_ => Login.Set(false)).Run();
        SQLitePCL.Batteries_V2.Init();
        if (args is ["--check", var file]) CheckPath = Path.GetFullPath(file);
        if (args is ["--database", var path]) Database = Path.GetFullPath(path);
        if (args is ["--check", var output, "--database", var db])
        {
            CheckPath = Path.GetFullPath(output);
            Database = Path.GetFullPath(db);
        }
        StartTray = args is ["--tray"];
        StartComparison = args is ["--compare-cpu"];
        OpenPrevious = args is ["--before-restart"];
        var name = @"Local\StabilityChecker.Desktop." + WindowsIdentity.GetCurrent().User!.Value;
        if (CheckPath != null) name += ".Diagnostics." + Environment.ProcessId;
        using var act = new EventWaitHandle(false, EventResetMode.AutoReset, name + ".Activate");
        using var guard = new Mutex(false, name);
        bool owns;
        try { owns = guard.WaitOne(0); } catch (AbandonedMutexException) { owns = true; }
        if (!owns) { if (!StartTray) act.Set(); return 0; }
        Activation = act;
        try
        {
            return AppBuilder.Configure<App>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex) when (CheckPath != null)
        {
            File.WriteAllText(CheckPath, ex.ToString()); return 2;
        }
        finally { guard.ReleaseMutex(); }
    }
    internal static byte[] Draw(Control target, int w, int h)
    {
        target.Measure(new Size(w, h)); target.Arrange(new Rect(0, 0, w, h));
        using var bitmap = new RenderTargetBitmap(new PixelSize(w, h), new Vector(96, 96));
        bitmap.Render(target);
        using var buffer = new MemoryStream(); bitmap.Save(buffer); return buffer.ToArray();
    }
    internal static WindowIcon MakeIcon(bool paused, string? output = null)
    {
        var planes = new List<(int Size, byte[] Png)>();
        foreach (int n in new[] { 16, 20, 24, 32, 48, 64, 128, 256 })
        {
            var b = Box(UI.Icon("pulse", n * .86, "#16181A"), paused ? "#AFB6C3" : "#FF983F", n * .24);
            var view = new Grid(); view.Children.Add(b);
            if (output == null)
            {
                var dot = Box(fill: paused ? "#FAC369" : "#46E4A1", radius: n * .21, border: "#101216");
                dot.Width = n * .4; dot.Height = n * .4; dot.BorderThickness = new(Math.Max(1, n * .048));
                dot.HorizontalAlignment = HorizontalAlignment.Right; dot.VerticalAlignment = VerticalAlignment.Bottom;
                view.Children.Add(dot);
            }
            planes.Add((n, Draw(view, n, n)));
        }
        using var io = new MemoryStream();
        using var bw = new BinaryWriter(io);
        bw.Write((ushort)0); bw.Write((ushort)1); bw.Write((ushort)planes.Count);
        int start = 6 + planes.Count * 16;
        foreach (var (n, png) in planes)
        {
            bw.Write((byte)n); bw.Write((byte)n); bw.Write((ushort)0); bw.Write((ushort)1); bw.Write((ushort)32);
            bw.Write(png.Length); bw.Write(start); start += png.Length;
        }
        foreach (var plane in planes) bw.Write(plane.Png);
        bw.Flush();
        if (output != null) { Directory.CreateDirectory(Path.GetDirectoryName(output)!); File.WriteAllBytes(output, io.ToArray()); }
        io.Position = 0; return new WindowIcon(io);
    }
}

sealed class App : Application
{
    public override void Initialize() { Styles.Add(new FluentTheme()); }
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime lifetime)
        {
            bool check = Program.CheckPath != null;
            var prefs = Settings.Load();
            string? database = Program.Database ?? prefs.Database ?? Settings.Discover();
            if (check && database == null)
            {
                File.WriteAllText(Program.CheckPath!, "No external source found.");
                lifetime.Shutdown(4); return;
            }
            var window = new Dashboard(new SensorStore(database, readOnly: check || Program.Database != null), prefs, check);
            if (Program.StartComparison) window.CompareCpu();
            // Run outside Velopack's time-limited installation callbacks. This
            // also works when the previous desktop predates service updates.
            if (!check && Program.RestartedAfterUpdate)
                Dispatcher.UIThread.Post(async () => await window.FinishSensorUpdate(), DispatcherPriority.Normal);
            if (Environment.GetCommandLineArgs() is [_, "--show-power-limits"])
                Dispatcher.UIThread.Post(window.OpenLimits, DispatcherPriority.ApplicationIdle);
            // The desktop lifetime automatically shows MainWindow on startup.
            // A sign-in launch must not show or focus a window, even briefly.
            if (Program.StartTray)
            {
                lifetime.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                window.Closed += (_, _) => Dispatcher.UIThread.Post(() => lifetime.Shutdown());
                Dispatcher.UIThread.Post(() =>
                {
                    lifetime.MainWindow = window;
                    window.StartMonitoring();
                });
            }
            else lifetime.MainWindow = window;
            if (check)
            {
                window.Opacity = 0; window.ShowInTaskbar = false;
                window.Opened += (_, _) => Dispatcher.UIThread.Post(async () =>
                {
                    int code = 0;
                    try { await window.VerifyLive(Program.CheckPath!); }
                    catch (Exception e) { File.WriteAllText(Program.CheckPath!, e.ToString()); code = 3; }
                    lifetime.Shutdown(code);
                }, DispatcherPriority.ApplicationIdle);
            }
            else
            {
                var listener = ThreadPool.RegisterWaitForSingleObject(Program.Activation!, (_, _) => Dispatcher.UIThread.Post(window.ActivateExisting), null, Timeout.Infinite, false);
                window.Closed += (_, _) => listener.Unregister(null);
            }
        }
        base.OnFrameworkInitializationCompleted();
    }
}
sealed partial class Dashboard
{
    internal void ActivateExisting() { if (!disposed) ShowMain(); }
    internal async Task VerifyLive(string path)
    {
        if (!store.External) throw new InvalidOperationException("The read-only check needs a recorder.");
        var log = new List<string>();
        Apply(await Task.Run(() => store.Poll(-1, 0, -1)));
        var first = current.LastMs;
        await Task.Delay(2350);
        Apply(await Task.Run(() => store.Poll(current.Boot, first, previous.Boot)));
        if (current.Count == 0) throw new InvalidOperationException("No rows");
        log.Add($"v{Program.Version}; source={store.SourceName}; count={current.Count}; previous={previous.Count}; boot={current.Boot}; end={current.LastMs}; advanced={current.LastMs > first}; driver={Advanced.DriverVersion}");
        string stem = Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path));
        void Render(string suffix, int w = 1120, int h = 804)
        {
            Rebuild();
            File.WriteAllBytes(stem + "-" + suffix + ".png", Program.Draw((Control)Content!, w, h));
        }
        File.WriteAllText(stem + "-min-max.csv", current.ExportExtremes(60));
        foreach (var signal in Samples.Cards)
        {
            var st = current.Window(signal).Stats;
            log.Add($"{signal}: {st.Count} valid, {st.Min:F2} to {st.Max:F2}");
        }
        if (candleMode.HasValue || preferredBody != CandleBody.Median || minutes != 5 ||
            !selection.Channels.SequenceEqual(new[] { Signal.Power, Signal.Load, Signal.Heat }))
            throw new Exception("Expected the five-minute CPU comparison in Line mode");
        Render("first-run");
        selected = Signal.Heat;
        minutes = 60;
        Render("overview");
        candleMode = CandleBody.Median;
        Render("candles"); Render("candles-small", 960, 708);
        candleMode = preferredBody = CandleBody.Average;
        Render("average", 960, 708);
        candleMode = preferredBody = CandleBody.Last;
        Render("last", 960, 708);
        candleMode = preferredBody = CandleBody.Median;
        selected = Signal.Board; Render("candles-board", 960, 708);
        selected = Signal.Heat; candleMode = null;
        Render("compact-overview", 960, 708);
        selected = Signal.Load; Render("usage", 960, 708);
        CompareCpu();
        Render("compare");
        candleMode = CandleBody.Median;
        Render("candles-compare", 960, 708);
        candleMode = null;
        selection.Toggle(Signal.Gpu); selection.Toggle(Signal.Fan);
        Render("compare-small", 960, 708);
        selection.Toggle(Signal.V12);
        Render("compare-extra", 960, 708);
        selected = Signal.V12; Render("voltage");
        page = View.Extremes; Render("ranges");
        page = View.Events; Render("events");
        page = View.Overview; panel = "settings"; Render("settings");
        panel = ""; data = previous; Render("before");
        if (previous.Count > 1)
        {
            minutes = 5;
            data = current;
            Rebuild();
            if (!Navigate(Key.Home, KeyModifiers.None) || data != recordings.First || CursorSlot != recordings.First.First)
                throw new Exception("Home did not reach the earlier session");
            Navigate(Key.Right, KeyModifiers.None);
            if (recordings.First.Count > 1 && CursorSlot != recordings.First.First + 1) throw new Exception("Step");
            Navigate(Key.End, KeyModifiers.None);
            if (data != current || CursorSlot != current.Now || pinned.HasValue) throw new Exception("End");
            SelectTime(recordings.At(.51, .06));
            if (data != current || CursorSlot != current.First) throw new Exception("Current boundary");
            Navigate(Key.Left, KeyModifiers.None);
            if (data != previous || CursorSlot != previous.Now) throw new Exception("Crossing back");
            Navigate(Key.Right, KeyModifiers.None);
            if (data != current || CursorSlot != current.First) throw new Exception("Crossing forward");
            SelectTime(recordings.At(.49, .06));
            if (data != previous || CursorSlot != previous.Now) throw new Exception("Previous boundary");
            log.Add($"Cross-session navigation passed: {previous.Time(previous.Now)} <-> {current.Time(current.First)}");

            Seek(Math.Max(previous.First, previous.Now - 27));
            Render("timeline", 960, 708);
            log.Add($"Timeline: {previous.Time(previous.First)} to {previous.Time(previous.Now)}; selected {previous.Time(CursorSlot)}; CPU {previous.Get(Signal.Heat, CursorSlot)} C; power {previous.Get(Signal.Power, CursorSlot)} W");
            GoLive();
            if (data != current || pinned.HasValue) throw new Exception("Live");
            minutes = 60;
        }
        data = current; Light = true; Render("compact", 960, 708);
        selected = Signal.Power; selection.Toggle(Signal.Load); selection.Toggle(Signal.V12);
        Render("compare-light", 960, 708);
        candleMode = preferredBody = CandleBody.Average;
        Render("candles-light", 960, 708);
        candleMode = null;
        InitTray();
        if (tray == null || !tray.IsVisible) throw new Exception("Tray did not start");
        Pause(); if (!paused) throw new Exception("Pause failed");
        Pause(); Hide(); ShowMain();
        if (!IsVisible) throw new Exception("Restore failed");
        log.Add("Tray and pause/restore checks passed.");
        closeToTray = false;
        File.WriteAllLines(path, log);
    }
}
