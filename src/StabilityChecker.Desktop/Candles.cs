namespace StabilityChecker.Desktop;

enum CandleBody { Median, Average, Last }

readonly record struct Candle(int First, int Last, int Valid, double Open, double High, double Low,
    double Close, double Median, double Average)
{
    internal double Body(CandleBody mode) => mode switch
    {
        CandleBody.Median => Median,
        CandleBody.Average => Average,
        _ => Close
    };

    // Align to wall-clock boundaries so a new reading does not regroup older candles.
    // First and Last refer to visible slots. Invalid readings never enter the statistics.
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
            double sum = 0;
            while (i <= last && source.Millisecond(i) / duration == bucket)
            {
                double v = source.Get(signal, i++);
                if (!double.IsFinite(v)) continue;
                values[valid++] = v;
                sum += v;
            }
            if (valid == 0) continue;
            double open = values[0], close = values[valid - 1];
            Array.Sort(values, 0, valid);
            double median = (values[(valid - 1) / 2] + values[valid / 2]) / 2;
            result.Add(new(begin, i - 1, valid, open, values[valid - 1], values[0], close, median, sum / valid));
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
        double spacing = Math.Abs(x(1) - x(0));
        Candle? highlighted = null;
        foreach (var bar in Candle.Collect(data, signal, first, last, seconds))
        {
            double left = x(bar.First - first), right = x(bar.Last - first);
            double center = (left + right) / 2;
            double width = Math.Clamp((right - left + spacing) * .67, 2, 22);
            double a = y(bar.Open), b = y(bar.Body(mode));
            double top = Math.Min(a, b), bottom = Math.Max(a, b);
            dc.DrawLine(wick, new(center, y(bar.High)), new(center, top));
            dc.DrawLine(wick, new(center, bottom), new(center, y(bar.Low)));
            if (bottom - top < 1)
                dc.DrawLine(outline, new(center - width / 2, top), new(center + width / 2, top));
            else
                dc.DrawRectangle(b <= a ? hollow : filled, outline, new Rect(center - width / 2, top, width, bottom - top));
            if (minSlot >= bar.First && minSlot <= bar.Last)
                dc.DrawEllipse(B(MinColor), new Pen(B(Card), 1.3), new Point(center, y(bar.Low)), 3.6, 3.6);
            if (maxSlot >= bar.First && maxSlot <= bar.Last)
                dc.DrawEllipse(B(MaxColor), new Pen(B(Card), 1.3), new Point(center, y(bar.High)), 3.6, 3.6);
            if (cursor >= bar.First && cursor <= bar.Last)
            {
                highlighted = bar;
                dc.DrawEllipse(B(color), new Pen(B(Card), 1.2), new Point(center, b), 3.6, 3.6);
            }
        }
        return highlighted;
    }

    internal static void Tooltip(DrawingContext dc, Samples data, Signal signal, Candle bar, CandleBody mode,
        double x, double limit, double top)
    {
        var m = Samples.Definitions[signal];
        var header = Label($"{m.Name}   {data.Time(bar.First)} – {data.Time(bar.Last)}   ·   {bar.Valid} samples",
            Tone(m.Color), 12, FontWeight.SemiBold);
        var body = Label($"First  {m.Format(bar.Open)}      {mode}  {m.Format(bar.Body(mode))}", Fg, 12);
        var bounds = Label($"Min  {m.Format(bar.Low)}      Max  {m.Format(bar.High)}", Fg, 12);
        double width = Math.Max(header.Width, Math.Max(body.Width, bounds.Width)) + 24;
        double left = Math.Clamp(x + width + 12 <= limit ? x + 12 : x - width - 12, 0, Math.Max(0, limit - width));
        dc.DrawRectangle(B(Bar), new Pen(B(Line)), new Rect(left, top, width, 69), 7, 7);
        dc.DrawText(header, new(left + 12, top + 6));
        dc.DrawText(body, new(left + 12, top + 26));
        dc.DrawText(bounds, new(left + 12, top + 45));
    }
}
