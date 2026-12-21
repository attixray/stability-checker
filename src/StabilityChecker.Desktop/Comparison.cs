using Avalonia.Controls.Primitives;
namespace StabilityChecker.Desktop;

// Back to front. Re-enabling a channel appends it above the remaining layers.
sealed class SeriesSelection
{
    readonly List<Signal> channels = [Signal.Heat];
    public IReadOnlyList<Signal> Channels => channels;
    public Signal Single
    {
        get => channels[^1];
        set { channels.Clear(); channels.Add(value); }
    }

    public void Toggle(Signal signal)
    {
        if (!channels.Contains(signal)) channels.Add(signal);
        else if (channels.Count > 1) channels.Remove(signal);
    }
}

sealed partial class Dashboard
{
    readonly SeriesSelection selection = new();
    Signal selected { get => selection.Single; set => selection.Single = value; }

    internal void CompareCpu()
    {
        selected = Signal.Heat;
        selection.Toggle(Signal.Power);
        selection.Toggle(Signal.Load);
        Remember();
        Rebuild();
    }

    void ToggleSeries(Signal signal)
    {
        selection.Toggle(signal);
        Remember();
        page = View.Overview;
        panel = "";
        Rebuild();
    }

    Control SensorTarget(Border box, Signal signal, string? hover = null)
    {
        string hint = Samples.Definitions[signal].Name + " · Click to show alone · Ctrl+click to add or remove";
        return Tap(box, () => SelectMetric(signal), hint, hover, () => ToggleSeries(signal));
    }

    Control Comparison()
    {
        Signal[] channels = selection.Channels.ToArray();
        var plot = new ComparisonPlot(data, channels, minutes, () => pinned, Seek) { Candles = candleMode };
        // Show the top layer first without reversing the painter's order.
        var readings = channels.Reverse().ToArray();
        var heading = H(9, UI.Icon("pulse", 20, Ink), Text("Compare", 16, Fg, 600),
            Rule(true).Pad(3), Text(candleMode.HasValue ? $"{minutes} s" : "Independent scales", 12, Sub));
        heading.Tip("Compare changes over time. Each line uses its own range. Point to a time for exact values.");
        var header = Col("*,Auto", heading, ChartControls()).Pad(15);
        var chart = Box(Row("48,*", header, plot.Pad(7)), Card, 9, Line);
        var time = Text("", 13, Ink, 600);
        var caption = Col("*,Auto", Text($"Readings ({channels.Length})", 15, Fg, 600), time.Right()).Pad(14);
        var entries = new List<Control>();
        var values = new List<TextBlock>();
        foreach (var signal in readings)
        {
            var meta = Samples.Definitions[signal];
            var color = Tone(meta.Color);
            var name = Text(meta.Name + (Samples.Estimated(signal) ? " · EST" : ""), 12.5, Fg, 500);
            var value = Text("", 13, color, 600);
            values.Add(value);
            var remove = Tap(Box(UI.Icon("close", 12, Sub).Middle(), radius: 4), () => ToggleSeries(signal),
                "Remove " + meta.Name);
            remove.Width = 22; remove.Height = 24; remove.VerticalAlignment = VerticalAlignment.Center;
            var label = Col("16,*,Auto", Dot(color), name, value.Right());
            var inspect = Tap(Box(label, radius: 4, pad: new(4, 0)), () => SelectMetric(signal),
                "Show only " + meta.Name, Hover, () => ToggleSeries(signal));
            var item = Col("*,4,22", inspect, new Border(), remove).Pad(10);
            item.MinHeight = 29;
            entries.Add(Rule().Pad(12));
            entries.Add(item);
        }
        void ReadValues()
        {
            int slot = plot.HoverSlot ?? CursorSlot;
            time.Text = data.Time(slot);
            for (int i = 0; i < readings.Length; i++)
                values[i].Text = Samples.Definitions[readings[i]].Format(data.Get(readings[i], slot));
        }
        plot.HoverChanged = ReadValues;
        Update(() => { plot.InvalidateVisual(); ReadValues(); });
        var rows = Row(string.Join(",", Enumerable.Repeat("1,*", channels.Length)), entries.ToArray());
        Control list = channels.Length <= 5 ? rows : new ScrollViewer
        {
            Content = rows, AllowAutoHide = false, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        var legend = Box(Row("38,*", caption, list), Card, 9, Line);
        return Col("2.14*,14,*", chart, new Border(), legend);
    }
}

sealed class ComparisonPlot : Control
{
    const double Inset = 28;
    readonly Samples data;
    readonly Signal[] channels;
    readonly int minutes;
    readonly Func<int?> pin;
    double? hoverX;
    internal CandleBody? Candles { get; init; }
    public Action? HoverChanged { get; set; }
    public int? HoverSlot
    {
        get
        {
            if (hoverX is not double x || data.Count == 0) return null;
            var (_, count, end) = data.Viewport(minutes, pin());
            double fraction = Math.Clamp((x - Inset) / Math.Max(1, Bounds.Width - 2 * Inset), 0, 1);
            return end - count + 1 + (int)Math.Round(fraction * (count - 1));
        }
    }

    public ComparisonPlot(Samples source, Signal[] channels, int minutes, Func<int?> pin, Action<int> seek)
    {
        data = source; this.channels = channels; this.minutes = minutes; this.pin = pin;
        ClipToBounds = true;
        Cursor = new Cursor(StandardCursorType.Cross);
        void Hover(double? x) { hoverX = x; HoverChanged?.Invoke(); InvalidateVisual(); }
        PointerMoved += (_, e) => Hover(e.GetPosition(this).X);
        PointerExited += (_, _) => Hover(null);
        PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            hoverX = e.GetPosition(this).X;
            var target = HoverSlot;
            hoverX = null;
            if (target.HasValue) seek(target.Value);
            e.Handled = true;
        };
    }

    public override void Render(DrawingContext dc)
    {
        base.Render(dc);
        double width = Bounds.Width - 2 * Inset, bottom = Bounds.Height - 29;
        const double top = 9;
        if (width < 1 || bottom < top) return;
        dc.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        var (start, count, end) = data.Viewport(minutes, pin());
        void Empty(string text)
        {
            var msg = Label(text, Sub, 13);
            dc.DrawText(msg, new((Bounds.Width - msg.Width) / 2, (bottom - msg.Height) / 2));
        }
        if (count < 2) { Empty("Waiting for readings"); return; }
        int first = end - count + 1;
        double X(int i) => Inset + width * i / (count - 1);
        int ticks = Math.Min(6, count - 1);
        for (int j = 0; j <= ticks; j++)
        {
            int i = j * (count - 1) / ticks;
            double x = X(i);
            var label = Label(data.Time(first + i), Sub, 11.5);
            dc.DrawLine(new Pen(B(Line)), new(x, top), new(x, bottom));
            dc.DrawText(label, new(x - label.Width / 2, bottom + 8));
        }

        if (Candles is { } mode)
        {
            int slot = HoverSlot ?? pin() ?? -1;
            if (slot >= first && slot <= end)
            {
                double x = X(slot - first);
                dc.DrawLine(new Pen(B(Sub), 1, new DashStyle([3,3],0)), new(x,top), new(x,bottom));
            }
            bool any = false;
            (Signal Sensor, Candle Bar)? active = null;
            foreach (var channel in channels)
            {
                var stats = data.ChartStats(channel, minutes, pin());
                if (stats.Count == 0) continue;
                any = true;
                var meta = Samples.Definitions[channel];
                double low = Math.Min(stats.Min, meta.Low), high = Math.Max(stats.Max, meta.High);
                double Y(double value) => bottom - (value - low) / (high - low) * (bottom - top);
                var bar = CandleDrawing.Draw(dc, data, channel, first, end, minutes, mode, X, Y, slot, true);
                if (bar.HasValue) active = (channel, bar.Value);
            }
            if (!any) Empty("No readings in this interval");
            if (hoverX.HasValue && active.HasValue)
                CandleDrawing.Tooltip(dc, data, active.Value.Sensor, active.Value.Bar, mode, hoverX.Value, Bounds.Width, top);
            return;
        }
        // All channels share time, never a numeric Y axis. Preserve a signal's
        // normal scale as in the single chart, expanding it for outliers.
        var layers = new List<(StreamGeometry Area, StreamGeometry Line, string Color, List<Point> Dots)>();
        int cursor = (HoverSlot ?? pin() ?? end) - first;
        int chunk = Math.Max(1, (int)Math.Ceiling(count / width * 1.5));
        foreach (var signal in channels)
        {
            var meta = Samples.Definitions[signal];
            var color = Tone(meta.Color);
            var series = data.Window(signal).Series;
            var stats = Samples.Summary(series.AsSpan(start, count));
            if (stats.Count == 0) continue;
            double low = Math.Min(meta.Low, stats.Min), high = Math.Max(meta.High, stats.Max);
            Point At(int i) => new(X(i), bottom - (series[start + i] - low) / (high - low) * (bottom - top));
            bool Valid(int i) => double.IsFinite(series[start + i]);
            var dots = new List<Point>();
            if (cursor >= 0 && cursor < count && Valid(cursor)) dots.Add(At(cursor));
            var line = new StreamGeometry(); var area = new StreamGeometry();
            using var stroke = line.Open();
            using var fill = area.Open();
            int i = 0;
            while (i < count)
            {
                if (!Valid(i)) { i++; continue; }
                int begin = i;
                stroke.BeginFigure(At(i), false);
                fill.BeginFigure(new(X(i), bottom), true);
                fill.LineTo(At(i));
                void Add(int index) { var pt = At(index); stroke.LineTo(pt); fill.LineTo(pt); }
                // Draw both local extremes in time order. Never bridge missing readings.
                while (i < count && Valid(i))
                {
                    int min = i, max = i, stop = Math.Min(count, i + chunk);
                    while (i < stop && Valid(i))
                    {
                        if (series[start + i] < series[start + min]) min = i;
                        if (series[start + i] > series[start + max]) max = i;
                        i++;
                    }
                    Add(Math.Min(min, max));
                    if (min != max) Add(Math.Max(min, max));
                }
                Add(i - 1);
                if (i - begin == 1) dots.Add(At(begin));
                stroke.EndFigure(false);
                fill.LineTo(new(X(i - 1), bottom)); fill.EndFigure(true);
            }
            layers.Add((area, line, color, dots));
        }
        if (layers.Count == 0) { Empty("No readings in this interval"); return; }
        if (cursor >= 0 && cursor < count && (hoverX.HasValue || pin().HasValue))
            dc.DrawLine(new Pen(B(Sub), 1, new DashStyle([3,3],0)), new(X(cursor), top), new(X(cursor), bottom));

        // Finish each layer before drawing the next, including its cursor and isolated samples.
        var outline = new Pen(B(Card), 1.4);
        foreach (var layer in layers)
        {
            var brush = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(.5, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(.5, 1, RelativeUnit.Relative),
                GradientStops = [new GradientStop(Color.Parse(Tint(layer.Color, 40)), 0),
                    new GradientStop(Color.Parse(Tint(layer.Color, 3)), 1)]
            };
            dc.DrawGeometry(brush, null, layer.Area);
            dc.DrawGeometry(null, new Pen(B(Tint(layer.Color, 210)), 1.7, lineJoin: PenLineJoin.Round), layer.Line);
            foreach (var dot in layer.Dots)
                dc.DrawEllipse(B(layer.Color), outline, dot, 3.8, 3.8);
        }
    }
}
