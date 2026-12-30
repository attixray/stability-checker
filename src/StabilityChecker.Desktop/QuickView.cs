using System.Runtime.InteropServices;

namespace StabilityChecker.Desktop;

sealed partial class Dashboard
{
    QuickViewWindow? quickView;

    [DllImport("user32.dll")]
    static extern bool GetCursorPos(out System.Drawing.Point point);

    void OpenQuickView(bool fromTray)
    {
        if (disposed) return;
        if (powerDialog != null) { powerDialog.Activate(); return; }
        if (quickView != null) { quickView.Activate(); return; }

        // A sign-in launch may never have shown the dashboard. Use an unowned
        // window and the tray monitor's work area, even on mixed-DPI desktops.
        PixelPoint? anchor = null;
        if (!fromTray && IsVisible)
            anchor = this.PointToScreen(new Point(Bounds.Width - 18, Bounds.Height - 42));
        else if (GetCursorPos(out var cursor))
            anchor = new PixelPoint(cursor.X, cursor.Y);

        var popup = new QuickViewWindow(this);
        quickView = popup;
        popup.Closed += (_, _) => quickView = null;
        var screen = anchor.HasValue ? Screens.ScreenFromPoint(anchor.Value) : Screens.Primary;
        if (screen != null)
        {
            var area = screen.WorkingArea;
            var point = anchor ?? area.BottomRight;
            var size = PixelSize.FromSize(popup.DesiredSize, screen.Scaling);
            popup.Position = QuickViewPosition(area, point, size, (int)Math.Ceiling(8 * screen.Scaling));
        }
        popup.Show();
        popup.Activate();
    }

    internal static PixelPoint QuickViewPosition(PixelRect area, PixelPoint anchor, PixelSize size, int gap)
    {
        int left = area.X + gap;
        int top = area.Y + gap;
        int x = Math.Clamp(anchor.X - size.Width, left, Math.Max(left, area.Right - size.Width - gap));
        int y = anchor.Y - size.Height - gap;
        if (y < top) y = anchor.Y + gap;
        return new PixelPoint(x, Math.Clamp(y, top, Math.Max(top, area.Bottom - size.Height - gap)));
    }

    sealed class QuickViewWindow : Window
    {
        readonly Dashboard host;
        readonly TextBlock status = Text("", 12, Sub);
        readonly Border indicator = Dot(Good);
        readonly Border pauseButton = Box();
        readonly List<Action> refresh = [];
        bool? shownPause;

        internal QuickViewWindow(Dashboard host)
        {
            this.host = host;
            Title = "Stability Checker · Quick view";
            FontFamily = host.FontFamily;
            RequestedThemeVariant = host.RequestedThemeVariant;
            ShowInTaskbar = false;
            Topmost = true;
            CanResize = false;
            WindowStartupLocation = WindowStartupLocation.Manual;
            ConfigureWindow(this);
            Width = 320;
            SizeToContent = SizeToContent.Height;

            var close = Tap(Box(UI.Icon("close", 16), radius: 4, pad: new(6)), Close, "Close quick view");
            var header = Col("*,Auto", H(10, Mark(24), Text("Stability Checker", 15, Fg, 600)), close);
            var summary = Col("*,1,*", StatCell(Signal.Heat).Middle(), new Border { Width = 1, Background = B(Line) },
                StatCell(Signal.Power).Middle());
            var controls = V(1, MenuAction("window", "Open Stability Checker", host.ShowMain), pauseButton,
                MenuAction("gear", "Settings", host.ShowSettings), Rule().Pad(2, 4),
                MenuAction("off", "Exit application", host.ExitApplication));
            var frame = WindowFrame(V(12, header, H(7, indicator, status),
                Box(summary, Bg, 7, Line, new(8, 12)), controls), Card, new(15));
            Content = frame;
            RefreshReadings();
            Measure(Size.Infinity);

            KeyDown += (_, e) =>
            {
                if (e.Key != Key.Escape) return;
                e.Handled = true;
                Close();
            };
            Deactivated += (_, _) => Dispatcher.UIThread.Post(() =>
            {
                if (IsVisible && !IsActive) Close();
            });
        }

        static Border MenuAction(string icon, string label, Action action) =>
            Tap(Box(H(10, UI.Icon(icon, 17), Text(label, 13, Fg, 500)), radius: 5, pad: new(9, 8)), action);

        Control StatCell(Signal signal)
        {
            var value = Text("", 22, Fg, 600);
            var minimum = Text("", 12, Fg, 500);
            var maximum = Text("", 12, Fg, 500);
            refresh.Add(() =>
            {
                var stats = host.current.Window(signal).Stats;
                value.Text = signal.Metric.Format(host.current.Get(signal, host.current.Now));
                minimum.Text = "Min " + signal.Metric.Format(stats.Min);
                maximum.Text = "Max " + signal.Metric.Format(stats.Max);
            });
            return V(3, Text(signal == Signal.Heat ? "CPU temp" : "CPU power", 12, Sub), value,
                H(5, Dot(MinColor, 7), minimum), H(5, Dot(MaxColor, 7), maximum));
        }

        internal void RefreshReadings()
        {
            status.Text = host.CurrentStatus();
            indicator.Background = B(host.paused || !host.Fresh || host.MissingBoard || host.problem != "" ? "#F4B94E" : Good);
            foreach (var update in refresh) update();
            if (shownPause == host.paused) return;
            shownPause = host.paused;
            pauseButton.Child = MenuAction(host.paused ? "play" : "pause",
                host.paused ? "Resume view" : "Pause view", host.Pause);
        }
    }
}
