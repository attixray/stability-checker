namespace StabilityChecker.Desktop;

static class ThrottleBands
{
    // Keep the original sample positions even when candle buckets or line thinning
    // combine several seconds. Unknown readings break a run just like an Off sample.
    internal static IEnumerable<(int Start, int End)> Runs(Samples data, Signal signal, int first, int count)
    {
        int i = 0;
        while (i < count)
        {
            if (data.Get(signal, first + i) != 1) { i++; continue; }
            int start = i++;
            while (i < count && data.Get(signal, first + i) == 1) i++;
            yield return (start, i - 1);
        }
    }

    internal static double Draw(DrawingContext dc, Samples data, int first, int count, int mask,
        double left, double right, double axis)
    {
        if (mask == 0 || count == 0 || axis < 35 || right <= left) return axis;
        double step = count > 1 ? (right - left) / (count - 1) : 0;
        double origin = count > 1 ? left : (left + right) / 2;
        double half = Math.Max(1, step / 2);
        double y = Math.Floor(axis) - 11;
        for (int i = 0; i < Signal.Throttles.Length; i++)
        {
            if ((mask & (1 << i)) == 0) continue;
            var signal = Signal.Throttles[i];
            var ink = B(Tone(signal.Metric.Color));
            foreach (var run in Runs(data, signal, first, count))
            {
                double x = Math.Max(left, origin + step * run.Start - half);
                double end = Math.Min(right, origin + step * run.End + half);
                dc.FillRectangle(ink, new Rect(x, y + i * 4, end - x, 3));
            }
        }
        return y - 5;
    }
}
