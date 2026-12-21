namespace StabilityChecker.Desktop;

sealed partial class Dashboard
{
    int CursorSlot => pinned ?? data.Now;

    void Seek(int slot)
    {
        if (data.Count == 0) return;
        pinned = Math.Clamp(slot, data.First, data.Now);
        foreach (var update in updates) update();
    }

    void GoLive()
    {
        data = current;
        paused = false;
        pinned = null;
        panel = "";
        Rebuild();
        SetTray();
        Refresh();
    }

    bool Navigate(Key key, KeyModifiers modifiers)
    {
        if (panel != "" || page != View.Overview || data.Count == 0) return false;
        int step = modifiers.HasFlag(KeyModifiers.Shift) ? 60 : 1;
        switch (key)
        {
            case Key.Left: Seek(CursorSlot - step); break;
            case Key.Right: Seek(CursorSlot + step); break;
            case Key.Home: Seek(data.First); break;
            case Key.End: pinned = null; foreach (var update in updates) update(); break;
            default: return false;
        }
        return true;
    }

    Control Timeline()
    {
        var slider = new TimeTrack(data, () => CursorSlot, Seek);
        Update(slider.InvalidateVisual);
        Border Jump(string icon, Action click, string hint)
        {
            var b = Tap(Box(UI.Icon(icon, 14, Sub).Middle(), radius: 5), click, hint);
            b.Width = 26; b.Height = 28;
            return b;
        }
        var start = Tap(Box(Changing(() => data.Time(data.First), 12, Sub), radius: 5, pad: new(6, 4)),
            () => Seek(data.First), "First recorded second (Home)");
        var end = Tap(Box(Changing(() => data.Time(data.Now), 12, Sub), radius: 5, pad: new(6, 4)),
            () => Navigate(Key.End, KeyModifiers.None), "Latest reading in this session (End)");
        var clock = Changing(() => data.Time(CursorSlot), 14, Ink, 600);
        clock.Width = 64; clock.TextAlignment = TextAlignment.Center;
        var stepper = Box(H(2, Jump("left", () => Seek(CursorSlot - 1), "Previous second (Left)"),
            clock, Jump("right", () => Seek(CursorSlot + 1), "Next second (Right)")), Bg, 6, Line);
        var live = Tap(Box(H(6, Dot(Good, 7), Text("Live", 12.5, Fg, 600)).Middle(),
            radius: 5, border: Line), GoLive, "Return to the latest readings in the current session");
        live.Width = 64; live.Height = 30; live.VerticalAlignment = VerticalAlignment.Center;
        return Box(Col("Auto,*,Auto", H(10, UI.Icon("history", 17, Ink), Text("Timeline", 13, Fg, 600),
            Rule(true), start), slider, H(10, end, stepper, live)).Pad(14), Card, 8, Line);
    }
}

sealed class TimeTrack : Control
{
    readonly Samples data;
    readonly Func<int> position;
    const double Inset = 10;
    public TimeTrack(Samples data, Func<int> position, Action<int> seek)
    {
        this.data = data;
        this.position = position;
        Cursor = new Cursor(StandardCursorType.Hand);
        Focusable = true;
        this.Tip("Drag to inspect readings. Scroll or use the arrow keys to step. Hold Shift to move by a minute.");
        void Move(PointerEventArgs e)
        {
            var ratio = (e.GetPosition(this).X - Inset) / Math.Max(1, Bounds.Width - 2 * Inset);
            seek(data.SlotAt(ratio));
        }
        PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            Focus(); e.Pointer.Capture(this); Move(e); e.Handled = true;
        };
        PointerMoved += (_, e) => { if (e.Pointer.Captured == this) Move(e); };
        PointerReleased += (_, e) =>
        {
            if (e.Pointer.Captured != this) return;
            Move(e); e.Pointer.Capture(null); e.Handled = true;
        };
        PointerWheelChanged += (_, e) =>
        {
            int steps = Math.Sign(e.Delta.Y != 0 ? -e.Delta.Y : e.Delta.X);
            seek(position() + steps * (e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 60 : 1));
            e.Handled = true;
        };
    }

    public override void Render(DrawingContext dc)
    {
        double w = Bounds.Width - 2 * Inset, y = Bounds.Height / 2;
        if (w <= 0) return;
        dc.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        double f = data.Count < 2 ? 1 : (position() - data.First) / (double)(data.Count - 1);
        double x = Inset + w * Math.Clamp(f, 0, 1);
        dc.DrawRectangle(B(Line), null, new Rect(Inset, y - 2, w, 4), 2, 2);
        dc.DrawRectangle(B(Tint(Accent, 175)), null, new Rect(Inset, y - 2, x - Inset, 4), 2, 2);
        for (int i = 0; i <= 12; i++)
            dc.DrawEllipse(B(Quiet), null, new Point(Inset + w * i / 12, y), 1.5, 1.5);
        dc.DrawEllipse(B(Tint(Accent, 50)), null, new Point(x, y), 10, 10);
        dc.DrawEllipse(B(Ink), new Pen(B(Card), 1.5), new Point(x, y), 6.5, 6.5);
    }
}
