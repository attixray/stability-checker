namespace StabilityChecker.Desktop;

// The track groups earlier boots on the left. Each boot has its own data,
// so no chart or candle connects readings across a restart.
sealed class RecordingTimeline(Samples previous, Samples current)
{
    readonly List<Samples> older = [];
    internal IEnumerable<Samples> History => older.Append(previous).Where(s => s.Count > 0);
    internal IEnumerable<Samples> Sessions => History.Append(current);
    internal bool Split => History.Any() && current.Count > 0;
    internal Samples First => History.FirstOrDefault() ?? current;
    internal Samples Last => current.Count > 0 ? current : History.LastOrDefault() ?? current;

    internal void Update(Reading[][]? archive, long earliest)
    {
        if (archive != null)
        {
            older.Clear();
            foreach (var rows in archive)
            {
                var session = new Samples(true);
                session.Replace(rows[0].BootId, rows);
                older.Add(session);
            }
        }
        foreach (var session in Sessions) session.TrimBefore(earliest);
        older.RemoveAll(s => s.Count == 0);
    }

    static (Samples Source, int Slot) AtIndex(Samples[] sessions, int index)
    {
        foreach (var item in sessions)
        {
            if (index < item.Count) return (item, item.First + Math.Max(0, index));
            index -= item.Count;
        }
        return (sessions[^1], sessions[^1].Now);
    }

    internal (Samples Source, int Slot) At(double fraction, double gap)
    {
        var history = History.ToArray();
        if (history.Length == 0) return (current, current.SlotAt(fraction));
        double span = Split ? (1 - gap) / 2 : 1;
        if (Split && fraction > .5) return (current, current.SlotAt((fraction - 1 + span) / span));
        return AtIndex(history, (int)Math.Round(Math.Clamp(fraction / span, 0, 1) * (history.Sum(s => s.Count) - 1)));
    }

    internal (Samples Source, int Slot) Step(Samples source, int slot, int delta)
    {
        var sessions = Sessions.Where(s => s.Count > 0).ToArray();
        if (sessions.Length == 0) return (current, current.Now);
        int index = sessions.TakeWhile(s => s != source).Sum(s => s.Count) + slot - source.First + delta;
        return AtIndex(sessions, index);
    }
}

sealed partial class Dashboard
{
    int CursorSlot => pinned ?? data.Now;
    readonly RecordingTimeline recordings;

    void Seek(int slot) => SelectTime((data, slot));

    void SelectTime((Samples Source, int Slot) point)
    {
        if (point.Source.Count == 0) return;
        bool changed = data != point.Source;
        data = point.Source;
        pinned = Math.Clamp(point.Slot, data.First, data.Now);
        if (changed) Rebuild();
        else foreach (var update in updates) update();
    }

    void StepTime(int step) => SelectTime(recordings.Step(data, CursorSlot, step));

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
        if (panel != "" || page != View.Overview || recordings.First.Count == 0) return false;
        int step = modifiers.HasFlag(KeyModifiers.Shift) ? 60 : 1;
        switch (key)
        {
            case Key.Left: StepTime(-step); break;
            case Key.Right: StepTime(step); break;
            case Key.Home: SelectTime((recordings.First, recordings.First.First)); break;
            case Key.End: data = recordings.Last; pinned = null; Rebuild(); break;
            default: return false;
        }
        return true;
    }

    Control Timeline()
    {
        var slider = new TimeTrack(recordings, () => (data, CursorSlot), SelectTime, StepTime);
        Update(slider.InvalidateVisual);
        Border Jump(string icon, Action click, string hint)
        {
            var b = Tap(Box(UI.Icon(icon, 14, Sub).Middle(), radius: 5), click, hint);
            b.Width = 26; b.Height = 28;
            return b;
        }
        var clock = Changing(() => data.Time(CursorSlot), 14, Ink, 600);
        clock.Width = 64; clock.TextAlignment = TextAlignment.Center;
        var stepper = Box(H(2, Jump("left", () => StepTime(-1), "Previous second (Left)"),
            clock, Jump("right", () => StepTime(1), "Next second (Right)")), Bg, 6, Line);
        var live = Tap(Box(H(6, Dot(Good, 7), Text("Live", 12.5, Fg, 600)).Middle(),
            radius: 5, border: Line), GoLive, "Return to the latest readings in the current session");
        live.Width = 64; live.Height = 30; live.VerticalAlignment = VerticalAlignment.Center;
        var actions = H(10);
        if (data.ThrottleMask != 0)
        {
            var bands = H(2);
            string[] labels = ["Thermal", "Power", "Current"];
            for (int i = 0; i < Signal.Throttles.Length; i++)
            {
                int bit = 1 << i;
                if ((data.ThrottleMask & bit) == 0) continue;
                var signal = Signal.Throttles[i];
                bool enabled = (VisibleThrottles & bit) != 0;
                var color = Tone(signal.Metric.Color);
                var dash = Box(fill: enabled ? color : Quiet, radius: 1);
                dash.Width = 13; dash.Height = 3; dash.VerticalAlignment = VerticalAlignment.Center;
                var label = Text(labels[i], 12, enabled ? Fg : Quiet, 500);
                var toggle = Tap(Box(H(5, dash, label), radius: 4, pad: new(5, 4)), () =>
                {
                    hiddenThrottleMask ^= bit;
                    Remember();
                    Rebuild();
                }, $"{(enabled ? "Hide" : "Show")} CPU {labels[i].ToLowerInvariant()} throttling above the time axis. Recording continues.");
                Update(() => label.Foreground = B(enabled && data.Get(signal, CursorSlot) == 1 ? color : enabled ? Fg : Quiet));
                bands.Children.Add(toggle);
            }
            actions.Children.Add(bands);
            actions.Children.Add(Rule(true));
        }
        actions.Children.Add(stepper);
        actions.Children.Add(live);
        return Box(Col("Auto,*,Auto", H(10, UI.Icon("history", 17, Ink), Text("Timeline", 13, Fg, 600),
            Rule(true)), slider.Pad(10), actions).Pad(14), Card, 8, Line);
    }
}

sealed class TimeTrack : Control
{
    readonly RecordingTimeline recordings;
    readonly Func<(Samples Source, int Slot)> position;
    const double Inset = 10, Break = 32;

    public TimeTrack(RecordingTimeline recordings, Func<(Samples, int)> position,
        Action<(Samples, int)> select, Action<int> step)
    {
        this.recordings = recordings;
        this.position = position;
        Cursor = new Cursor(StandardCursorType.Hand);
        Focusable = true;
        this.Tip("Drag across all retained sessions. The break skips unrecorded time. Home goes to the first reading.");
        PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed ||
                TopLevel.GetTopLevel(this) is not Window window || Bounds.Width <= Break + 2 * Inset) return;

            // Changing sessions rebuilds the chart and track. Capture on the stable window
            // so the same drag continues after the original track has been detached.
            double width = Bounds.Width - 2 * Inset;
            double left = e.GetPosition(window).X - e.GetPosition(this).X + Inset;
            var pointer = e.Pointer;
            void Move(object? sender, PointerEventArgs args)
            {
                if (args.Pointer != pointer) return;
                select(recordings.At((args.GetPosition(window).X - left) / width, Break / width));
                args.Handled = true;
            }
            void Release(object? sender, PointerReleasedEventArgs args)
            {
                if (args.Pointer != pointer) return;
                Move(sender, args);
                pointer.Capture(null);
            }
            void EndDrag(object? sender, PointerCaptureLostEventArgs args)
            {
                if (args.Pointer != pointer) return;
                window.PointerMoved -= Move;
                window.PointerReleased -= Release;
                window.PointerCaptureLost -= EndDrag;
            }
            Focus();
            pointer.Capture(window);
            window.PointerMoved += Move;
            window.PointerReleased += Release;
            window.PointerCaptureLost += EndDrag;
            Move(window, e);
        };
        PointerWheelChanged += (_, e) =>
        {
            int steps = Math.Sign(e.Delta.Y != 0 ? -e.Delta.Y : e.Delta.X);
            step(steps * (e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 60 : 1));
            e.Handled = true;
        };
    }

    public override void Render(DrawingContext dc)
    {
        double width = Bounds.Width - 2 * Inset, y = Bounds.Height / 2 + 9;
        if (width <= Break) return;
        dc.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        var (source, slot) = position();
        void Segment(Samples[] sessions, double left, double span)
        {
            var session = sessions[0];
            bool active = sessions.Contains(source);
            int total = sessions.Sum(s => s.Count);
            int offset = sessions.TakeWhile(s => s != source).Sum(s => s.Count);
            double fraction = total < 2 ? 1 : (offset + slot - source.First) / (double)(total - 1);
            double x = left + span * Math.Clamp(fraction, 0, 1);
            var title = Label(sessions.Length > 1 ? $"Earlier boots ({sessions.Length})" : session.Prior ? "Before restart" : "Current session",
                active ? Ink : Sub, 12, FontWeight.SemiBold);
            var range = Label(session.Count == 0 ? "Waiting for data" :
                $"{session.Time(session.First)} – {sessions[^1].Time(sessions[^1].Now)}", Sub, 11.5);
            dc.DrawText(title, new(left, y - 25));
            if (title.Width + range.Width + 10 <= span)
                dc.DrawText(range, new(left + span - range.Width, y - 25));
            dc.DrawRectangle(B(active ? Line : Tint(Quiet, 130)), null, new Rect(left, y - 2, span, 4), 2, 2);
            if (active && x > left)
                dc.DrawRectangle(B(Tint(Accent, 175)), null, new Rect(left, y - 2, x - left, 4), 2, 2);
            for (int i = 0; i <= 6; i++)
                dc.DrawEllipse(B(Quiet), null, new Point(left + span * i / 6, y), 1.5, 1.5);
            int boundary = 0;
            foreach (var boot in sessions.SkipLast(1))
            {
                boundary += boot.Count;
                double mark = left + span * boundary / total;
                dc.DrawLine(new Pen(B(Fg)), new(mark, y - 4), new(mark, y + 4));
            }
            if (!active || session.Count == 0) return;
            dc.DrawEllipse(B(Tint(Accent, 50)), null, new Point(x, y), 10, 10);
            dc.DrawEllipse(B(Ink), new Pen(B(Card), 1.5), new Point(x, y), 6.5, 6.5);
        }
        var saved = recordings.History.ToArray();
        if (!recordings.Split) { Segment(saved.Length > 0 ? saved : [recordings.First], Inset, width); return; }
        double half = (width - Break) / 2;
        Segment(saved, Inset, half);
        Segment([recordings.Last], Inset + half + Break, half);
        var pen = new Pen(B(Sub), 1.5);
        double mid = Inset + width / 2;
        foreach (var offset in new[] {-2, 2})
            dc.DrawLine(pen, new(mid + offset - 2, y + 5), new(mid + offset + 2, y - 5));
    }
}
