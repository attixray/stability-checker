using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Avalonia.VisualTree;
using StabilityChecker.Desktop;

// Run the actual controls with an isolated settings file and an in-memory service.
// No dependency on an installed driver, a particular processor or administrator rights.
static class PowerDialogChecks
{
    internal static void Run(string root)
    {
        AppBuilder.Configure<Application>().UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        Application.Current!.Styles.Add(new FluentTheme());
        var path = Path.Combine(root, "dialog.json");
        using var store = new SensorStore(Path.Combine(root, "unused.sqlite"), readOnly: true);
        var writes = new List<LimitRequest>();
        LimitRequest? startup = null;
        ulong raw = 0x004385A000DF83E8UL; // 125 / 180 W
        var waiting = new TaskCompletionSource<LimitReply>();
        bool offline = false, unknown = false, loseReply = false, reject = false;
        LimitReply Read() => new(PowerLimits.Pack(raw), 0xA0E03UL, raw);
        Task<LimitReply> Send(LimitRequest req)
        {
            if (req.Action == LimitAction.Read)
                return !waiting.Task.IsCompleted ? waiting.Task : Task.FromResult(offline ? new(-6) : Read());
            writes.Add(req);
            if (reject) return Task.FromResult(new LimitReply(-5));
            if (req.Action == LimitAction.Apply)
            {
                raw = PowerLimits.Encode(raw, req.PL1, req.PL2);
                return Task.FromResult(Read());
            }
            if (req.Action == LimitAction.Restore) throw new InvalidOperationException("Unexpected restore");
            startup = req.Action == LimitAction.EnableBoot ? req : null;
            return loseReply ? Task.FromException<LimitReply>(new TimeoutException()) : Task.FromResult(LimitReply.ProfileSaved);
        }
        var owner = new Dashboard(store, Settings.Load(path) with { SavedLimits = new(160, 190) })
        {
            SendPowerRequest = Send, ReadBootProfile = () => unknown ? throw new IOException() : startup
        };
        static void CheckFrame(Window window, bool square)
        {
            Check(window.Content is Border { ClipToBounds: true } frame &&
                frame.CornerRadius == new CornerRadius(square ? 0 : 12) &&
                window.Background is Avalonia.Media.ISolidColorBrush { Color.A: 0 } &&
                window.TransparencyLevelHint.Contains(WindowTransparencyLevel.Transparent),
                "Window frame must clip the content and expose the rounded corners");
        }
        CheckFrame(owner, false);
        owner.WindowState = WindowState.Maximized;
        CheckFrame(owner, true);
        owner.WindowState = WindowState.Normal;
        CheckFrame(owner, false);
        var dialog = Open();
        CheckFrame(dialog, false);
        Dashboard.PowerDialog Open()
        {
            var d = new Dashboard.PowerDialog(owner, CpuRange.Match("Intel(R) Core(TM) i7-14700K"));
            d.Show();
            Dispatcher.UIThread.RunJobs();
            d.UpdateLayout();
            return d;
        }
        void Pump() { Dispatcher.UIThread.RunJobs(); if (dialog.IsVisible) dialog.UpdateLayout(); }
        static void Check(bool v, string message) { if (!v) throw new Exception(message); }
        IEnumerable<TextBlock> Labels() => dialog.GetVisualDescendants().OfType<TextBlock>();
        TextBlock Find(string text) => Labels().First(x => x.Text == text);
        NumericUpDown[] Fields() => dialog.GetVisualDescendants().OfType<NumericUpDown>().ToArray();
        void Tap(string text)
        {
            var label = Find(text);
            var p = label.TranslatePoint(new Point(5, label.Bounds.Height / 2), dialog)!.Value;
            dialog.MouseMove(p); Pump();
            dialog.MouseDown(p, MouseButton.Left); Pump();
            dialog.MouseUp(p, MouseButton.Left); Pump();
        }
        Check(!Find("On").IsEffectivelyEnabled && Fields().All(x => !x.IsEffectivelyEnabled && x.Value == null),
            "No cached limits or startup enable during a delayed first read");
        Check(!Labels().Any(t => t.Text is "Apply" or "Load" or "Save targets" or "Saved targets" or "Read back"),
            "The simplified dialog only commits on OK");
        waiting.SetResult(Read()); Pump();
        Check(Fields()[0].Value == 125 && Fields()[1].Value == 180 && Find("On").IsEffectivelyEnabled,
            "Initial read supplies fresh limits");
        Tap("On"); loseReply = true; Tap("OK"); loseReply = false;
        Check(!dialog.IsVisible && writes.Count == 1 && startup == new LimitRequest(LimitAction.EnableBoot, 125, 180),
            "A lost reply is verified against the persisted startup profile");
        raw = PowerLimits.Encode(raw, 135, 170);
        dialog = Open();
        Check(Fields()[0].Value == 135 && Labels().Any(t => t.Text?.StartsWith("PL1 125 W / PL2 180 W") == true),
            "Separate active and startup pairs");
        Tap("OK");
        Check(!dialog.IsVisible && writes.Count == 1, "Unchanged OK is inert");
        offline = true;
        dialog = Open(); Tap("Off"); Tap("OK");
        Check(startup == null && !dialog.IsVisible && writes.Count == 2 &&
            Settings.Load(path).SavedLimits == new LimitPlan(125, 180), "Disable while offline preserves saved pair");
        offline = false; unknown = true;
        dialog = Open();
        Check(!Find("OK").IsEffectivelyEnabled && !Find("On").IsEffectivelyEnabled, "Unknown startup state blocks writes");
        Tap("Cancel"); unknown = false;
        dialog = Open();
        Fields()[0].Value = 175; Pump();
        Check(!Find("OK").IsEffectivelyEnabled, "PL1 above PL2 cannot be confirmed");
        Fields()[0].Value = 150; Pump();
        Tap("On"); Tap("Cancel");
        Check(writes.Count == 2 && !dialog.IsVisible, "Cancel discards edits");
        dialog = Open(); Tap("Remove override");
        dialog.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None); Pump();
        Check(writes.Count == 2 && !dialog.IsVisible, "Escape discards queued restore");
        dialog = Open(); Fields()[0].Value = 150; Pump(); Tap("On");
        reject = true; Tap("OK"); reject = false;
        Check(dialog.IsVisible && startup == null && writes.Count == 3, "Rejected live change does not arm startup");
        Tap("OK");
        Check(!dialog.IsVisible && writes.Count == 5 && startup == new LimitRequest(LimitAction.EnableBoot, 150, 170)
            && Settings.Load(path).SavedLimits == new LimitPlan(150, 170), "OK updates active, startup and saved pairs");
        owner.Close();
        Console.WriteLine("OK  Power dialog, delayed first read, offline disable, lost reply, validation, cancel and retry");
    }
}
