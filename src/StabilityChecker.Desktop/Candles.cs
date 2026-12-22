namespace StabilityChecker.Desktop;

enum CandleBody { Median, Average, Last }

readonly record struct CandleBand(double Lower, double Upper, double Mark, bool Clipped = false);

readonly record struct Candle(int First, int Last, int Valid, double Open, double High, double Low,
    double Close, double P25, double Median, double P75, double Average, double StdDev)
{
    internal CandleBand Body(CandleBody mode) => mode switch
    {
        CandleBody.Median => new(P25, P75, Median),
        CandleBody.Average => new(Math.Max(Low, Average - StdDev), Math.Min(High, Average + StdDev),
            Average, Average - StdDev < Low || Average + StdDev > High),
        _ => new(Math.Min(Open, Close), Math.Max(Open, Close), Close)
    };

    // Inclusive percentile (linear interpolation at (N - 1) * p).
    static double Percentile(ReadOnlySpan<double> sorted, double p)
    {
        double index = (sorted.Length - 1) * p;
        int i = (int)index;
        double fraction = index - i;
        return fraction == 0 ? sorted[i] : sorted[i] + fraction * (sorted[i + 1] - sorted[i]);
    }

    // Only the visible part of each wall-clock interval contributes. Sort a copy
    // so the time series, raw export, first reading and last reading stay intact.
    internal static List<Candle> Collect(Samples source, Signal signal, int first, int last, int seconds)
    {
        List<Candle> result = [];
        if (last < first) return result;
        long duration = seconds * 1000L;
        var values = new double[last - first + 1];
        for (int i = first; i <= last;)
        {
            long bucket = source.Millisecond(i) / duration;
            int begin = i, valid = 0;
            double mean = 0, m2 = 0;
            while (i <= last && source.Millisecond(i) / duration == bucket)
            {
                double v = source.Get(signal, i++);
                if (!double.IsFinite(v)) continue;
                values[valid++] = v;
                double delta = v - mean;
                mean += delta / valid;
                m2 += delta * (v - mean);
            }
            if (valid == 0) continue;
            double open = values[0], close = values[valid - 1];
            var sorted = values.AsSpan(0, valid);
            sorted.Sort();
            result.Add(new(begin, i - 1, valid, open, sorted[^1], sorted[0], close,
                Percentile(sorted, .25), Percentile(sorted, .5), Percentile(sorted, .75),
                mean, Math.Sqrt(Math.Max(0, m2 / valid))));
        }
        return result;
    }
}

static class CandleDrawing
{
    internal static Candle? Draw(DrawingContext dc, Samples data, Signal signal, int first, int last,
        int seconds, CandleBody mode, Func<int, double> x, Func<double, double> y,
        int cursor, bool overlay, int minSlot = -1, int maxSlot = -1)
    {
        var color = Tone(Samples.Definitions[signal].Color);
        var wick = new Pen(B(Tint(color, overlay ? (byte)192 : (byte)235)), 1.15);
        var outline = new Pen(B(Tint(color, 230)), 1.15);
        var filled = B(Tint(color, overlay ? (byte)128 : (byte)204));
        var hollow = B(Tint(color, 20));
        var bandFill = B(Tint(color, overlay ? (byte)65 : (byte)95));
        var mark = new Pen(B(color), 1.8);
        var contrast = new Pen(B(Tint(Card, 205)), 3.2);
        double spacing = Math.Abs(x(1) - x(0));
        Candle? highlighted = null;
        Point? low = null, high = null;
        foreach (var bar in Candle.Collect(data, signal, first, last, seconds))
        {
            double left = x(bar.First - first), right = x(bar.Last - first);
            double center = (left + right) / 2;
            double width = Math.Clamp((right - left + spacing) * .67, 2, 22);
            var band = bar.Body(mode);
            double top = y(band.Upper), bottom = y(band.Lower), middle = y(band.Mark);
            dc.DrawLine(wick, new(center, y(bar.High)), new(center, top));
            dc.DrawLine(wick, new(center, bottom), new(center, y(bar.Low)));
            if (bottom - top >= 1)
            {
                var fill = mode != CandleBody.Last ? bandFill : bar.Close >= bar.Open ? hollow : filled;
                dc.DrawRectangle(fill, outline, new Rect(center - width / 2, top, width, bottom - top));
            }
            if (mode != CandleBody.Last || bottom - top < 1)
            {
                var a = new Point(center - width / 2, middle);
                var b = new Point(center + width / 2, middle);
                if (bottom - top >= 3) dc.DrawLine(contrast, a, b);
                dc.DrawLine(mark, a, b);
            }
            if (minSlot >= bar.First && minSlot <= bar.Last) low = new Point(center, y(bar.Low));
            if (maxSlot >= bar.First && maxSlot <= bar.Last) high = new Point(center, y(bar.High));
            if (cursor >= bar.First && cursor <= bar.Last)
            {
                highlighted = bar;
                dc.DrawEllipse(B(color), new Pen(B(Card), 1.2), new Point(center, middle), 3.6, 3.6);
            }
        }
        // Draw extrema over the hover marker, separating coincident values
        // horizontally so both colors remain visible on a constant voltage.
        if (low is { } aMin && high is { } aMax &&
            Math.Abs(aMin.X - aMax.X) < 9 && Math.Abs(aMin.Y - aMax.Y) < 9)
        {
            if (aMin.X > (x(0) + x(last - first)) / 2) low = new Point(aMax.X - 9, aMin.Y);
            else high = new Point(aMin.X + 9, aMax.Y);
        }
        if (low.HasValue) dc.DrawEllipse(B(MinColor), new Pen(B(Card), 1.3), low.Value, 3.6, 3.6);
        if (high.HasValue) dc.DrawEllipse(B(MaxColor), new Pen(B(Card), 1.3), high.Value, 3.6, 3.6);
        return highlighted;
    }

    internal static void Tooltip(DrawingContext dc, Samples data, Signal signal, Candle bar, CandleBody mode,
        double x, double limit, double top)
    {
        var m = Samples.Definitions[signal];
        var band = bar.Body(mode);
        string Value(double v) => v.ToString(m.Unit == "V" ? "0.####" : "0.##",
            System.Globalization.CultureInfo.InvariantCulture) + " " + m.Unit;
        var header = Label($"{m.Name}   {data.Time(bar.First)} – {data.Time(bar.Last)}   ·   {bar.Valid} samples",
            Tone(m.Color), 12, FontWeight.SemiBold);
        var body = Label(mode switch
        {
            CandleBody.Median => $"P25  {Value(bar.P25)}    Median  {Value(bar.Median)}    P75  {Value(bar.P75)}",
            CandleBody.Average => $"Average  {Value(bar.Average)}    SD  {Value(bar.StdDev)}",
            _ => $"First  {Value(bar.Open)}      Last  {Value(bar.Close)}"
        }, Fg, 12);
        var bounds = Label($"Min  {Value(bar.Low)}      Max  {Value(bar.High)}", Fg, 12);
        var range = mode == CandleBody.Average ? Label($"Body  {Value(band.Lower)} – {Value(band.Upper)}" +
            (band.Clipped ? "  (clipped to min/max)" : ""), Sub, 11.5) : null;
        double width = Math.Max(Math.Max(header.Width, range?.Width ?? 0), Math.Max(body.Width, bounds.Width)) + 24;
        double left = Math.Clamp(x + width + 12 <= limit ? x + 12 : x - width - 12, 0, Math.Max(0, limit - width));
        dc.DrawRectangle(B(Bar), new Pen(B(Line)), new Rect(left, top, width, range == null ? 68 : 86), 7, 7);
        dc.DrawText(header, new(left + 12, top + 5));
        dc.DrawText(body, new(left + 12, top + 25));
        dc.DrawText(bounds, new(left + 12, top + 44));
        if (range != null) dc.DrawText(range, new(left + 12, top + 62));
    }
}
