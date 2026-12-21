namespace StabilityChecker.Desktop;

sealed partial class Dashboard
{
    void ShowExtreme(Signal signal, bool minimum, int range)
    {
        var stats = data.StatsFor(signal, range);
        if (stats.Count == 0) return;
        minutes = range;
        pinned = data.Now - (minimum ? stats.MinAge : stats.MaxAge);
        selected = signal;
        page = View.Overview;
        panel = "";
        group = Array.FindIndex(Samples.Tables, channels => channels.Contains(signal));
        Rebuild();
    }

    static Control KeyLabel(bool minimum, string label) =>
        H(6, Dot(minimum ? MinColor : MaxColor, 8), Text(label, 12.5, Sub, 600)).Right();

    Control ExtremeCell(Signal signal, Func<Stat> read, bool minimum, int range, bool compact = false)
    {
        var metric = Samples.Definitions[signal];
        string color = minimum ? MinColor : MaxColor;
        var value = Changing(() => metric.Format(minimum ? read().Min : read().Max),
            compact ? 13 : 14.5, color, 600).Right();
        var time = Changing(() => minimum ? data.MinTime(read()) : data.MaxTime(read()),
            compact ? 12 : 13, Sub).Right();
        var pair = Col("1.15*,1*", value, time);
        var target = Box(pair, radius: 5);
        var what = minimum ? "minimum" : "maximum";
        return Tap(target, () => ShowExtreme(signal, minimum, range),
            $"Inspect the {range}-minute {what} for {metric.Name}", Tint(color, 28));
    }

    static Control ExtremeHeader(bool minimum, bool compact = false)
    {
        string label = minimum ? "Minimum" : "Maximum";
        return Col("1.15*,1*", KeyLabel(minimum, compact ? label[..3] : label),
            Text(minimum ? "Min time" : "Max time", 12, Sub).Right());
    }

    Control Extremes()
    {
        const string cols = "2.2*,2.05*,1.02*,2.3*,2.3*,28";
        var title = H(10, UI.Icon("peak", 20, Ink), Text("Sensor ranges", 17, Fg, 600), Rule(true).Pad(6),
            Changing(() => data.Time(data.Now - data.Length(minutes) + 1) + " – " + data.Time(data.Now), 12.5, Sub));
        var heading = Col("*,Auto", title, RangePicker()).Pad(18);
        var labels = Col(cols, Text("Sensor", 12, Sub), Text("Trend", 12, Sub), Text(data.Prior ? "Last" : "Current", 12, Sub).Right(),
            ExtremeHeader(true), ExtremeHeader(false), new Border()).Pad(18);
        var rows = new List<Control> { heading, Box(labels, Light ? "#F1F4F7" : "#191C20") };
        string heights = "50,31";
        foreach (var index in new[] { 0, 2, 1 })
        {
            foreach (var signal in Samples.Tables[index])
            {
                var m = Samples.Definitions[signal];
                var tone = signal == Signal.Heat ? Ink : Tone(m.Color);
                var name = H(10, UI.Icon(m.Icon, 17, tone), Text(m.Name, 13.5, Fg, 500));
                if (Samples.Estimated(signal))
                    name.Children.Add(Box(Text("EST", 9.5, Sub, 600), Hover, 4, Line, new(5, 1)).Tip("Estimated board reading; scaling depends on the motherboard."));
                var line = new TracePlot(data, signal, minutes, spark: true)
                { Height = 30, VerticalAlignment = VerticalAlignment.Center };
                Update(line.InvalidateVisual);
                var stat = data.StatsFor(signal, minutes);
                Update(() => stat = data.StatsFor(signal, minutes));
                var row = Col(cols, name, line,
                    Changing(() => m.Format(data.Get(signal, data.Now)), 13.5, Fg).Right(),
                    ExtremeCell(signal, () => stat, true, minutes),
                    ExtremeCell(signal, () => stat, false, minutes),
                    UI.Icon("right", 15, Quiet).Right());
                rows.Add(Rule());
                rows.Add(Tap(Box(row.Pad(18)), () => SelectMetric(signal)));
                heights += ",1,*";
            }
        }
        var footer = H(8, UI.Icon("info", 16, Sub),
            Text("Select a minimum or maximum to inspect its first occurrence. Missing samples are excluded.", 12, Sub)).Pad(18);
        rows.Add(Rule());
        rows.Add(footer);
        var box = Box(Row(heights + ",1,36", rows.ToArray()), Card, 9, Line);
        box.Margin = new(18, 6, 18, 0);
        return box;
    }
}
