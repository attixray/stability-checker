using Avalonia.Media;
namespace StabilityChecker.Desktop;

sealed class TracePlot : Control
{
    readonly Samples data;
    readonly Signal signal;
    readonly bool mini;
    readonly int count;
    readonly Func<int?>? focus;
    Point? hover;
    internal CandleBody? Candles { get; init; }
    public TracePlot(Samples source, Signal channel, int minutes = 60, bool spark = false, Func<int?>? focus = null, Action<int>? seek = null)
    {
        data = source; signal = channel; count = minutes * 60; mini = spark; this.focus = focus;
        IsHitTestVisible = !mini; ClipToBounds = true;
        if (!mini)
        {
            Cursor = new Cursor(StandardCursorType.Cross);
            PointerPressed += (_, e) =>
            {
                if (seek == null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
                var (_, n, end) = data.Viewport(count / 60, focus?.Invoke());
                if (n == 0) return;
                double ratio = Math.Clamp((e.GetPosition(this).X - 51) / Math.Max(1, Bounds.Width - 73), 0, 1);
                hover = null;
                seek(end - n + 1 + (int)Math.Round(ratio * (n - 1)));
                e.Handled = true;
            };
            PointerMoved += (_, e) => { hover = e.GetPosition(this); InvalidateVisual(); };
            PointerExited += (_, _) => { hover = null; InvalidateVisual(); };
        }
    }
    public override void Render(DrawingContext dc)
    {
        base.Render(dc);
        double w = Bounds.Width, h = Bounds.Height;
        if (w < 15 || h < 8) return;
        var meta = Samples.Definitions[signal];
        var color = Tone(meta.Color);
        var series = data.Window(signal).Series;
        int? pinned = focus?.Invoke();
        var (start, n, end) = data.Viewport(count / 60, pinned);
        var stats = Samples.Summary(series.AsSpan(start, n));
        if (stats.Count == 0 || n < 2)
        {
            if (!mini)
            {
                var message = Label(n < 2 ? "Waiting for readings" : "No readings for this sensor in this interval", Sub, 13);
                dc.DrawText(message, new Point((w - message.Width) / 2, (h - message.Height) / 2));
            }
            return;
        }
        var peak = stats.Max;
        int peakIdx = n - 1 - stats.MaxAge;
        int dipIdx = n - 1 - stats.MinAge;
        double low = mini ? stats.Min : Math.Min(stats.Min, meta.Low), high = mini ? peak : Math.Max(peak, meta.High);
        if (high - low < .0001) { high += .5; low -= .5; }
        double left = mini ? 5 : 51, right = w - (mini ? 5 : 22);
        double top = mini ? 5 : 12, bottom = h - (mini ? 5 : 29);
        if (bottom < top || right < left) return;
        double X(int i) => left + (right - left) * i / (n - 1);
        double Y(double v) => bottom - (bottom - top) * (v - low) / (high - low);
        int TimeAt(int i) => end - n + 1 + i;
        void DrawText(string text, double x, double y, string ink, double size = 11.5, double align = 0)
        {
            var f = Label(text, ink, size);
            dc.DrawText(f, new(x - f.Width * align, y - f.Height / 2));
        }
        if (!mini)
        {
            dc.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
            var grid = new Pen(B(Line), 1);
            double[] ticks = signal switch
            {
                Signal.Heat => [20, 40, 60, 80, 100],
                Signal.Gpu => [20, 40, 60, 80],
                Signal.Power => [0, 75, 150, 225, 300],
                Signal.Fan or Signal.Fan2 => [600, 900, 1200, 1500, 1800],
                _ => Enumerable.Range(0, 5).Select(i => low + (high - low) * i / 4).ToArray()
            };
            foreach (var value in ticks)
            {
                double y = Math.Round(Y(value)) + .5;
                DrawText(value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + (meta.Unit == "°C" ? "°" : meta.Unit == "%" ? "%" : ""), left - 10, y, Quiet, 11.5, 1);
                dc.DrawLine(grid, new(left, y), new(right, y));
            }
            for (int j = 0; j <= 6; j++)
            {
                int idx = (n - 1) * j / 6;
                double x = Math.Round(X(idx)) + .5;
                if (j > 0 && j < 6) dc.DrawLine(new Pen(B(Tint(Quiet, 28)), 1), new(x, top), new(x, bottom));
                DrawText(data.Time(TimeAt(idx)), x, bottom + 17, Sub, 11.5, .5);
            }
            if (signal == Signal.Heat)
            {
                dc.DrawLine(new Pen(B(Tint(Hot, 180)), 1.1, new DashStyle([5, 4], 0)), new(left, Y(100)), new(right, Y(100)));
            }
        }
        if (!mini && Candles is { } mode)
        {
            int cursor = pinned ?? -1;
            if (hover is { } pointer)
                cursor = TimeAt((int)Math.Round(Math.Clamp((pointer.X - left) / (right - left), 0, 1) * (n - 1)));
            if (cursor >= TimeAt(0) && cursor <= end)
            {
                double x = X(cursor - TimeAt(0));
                dc.DrawLine(new Pen(B(Quiet), 1, new DashStyle([3,3],0)), new(x,top), new(x,bottom));
            }
            var bar = CandleDrawing.Draw(dc, data, signal, TimeAt(0), end, count / 60, mode, X, Y, cursor, false,
                TimeAt(dipIdx), TimeAt(peakIdx));
            if (bar.HasValue && hover.HasValue)
                CandleDrawing.Tooltip(dc, data, signal, bar.Value, mode, hover.Value.X, w, top);
            return;
        }
        // Split at gaps and preserve both extremes in chronological order, even within a single pixel.
        var fill = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(.5, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(.5, 1, RelativeUnit.Relative),
            GradientStops = [new GradientStop(Color.Parse(Tint(color,mini?(byte)65:(byte)83)),0),
                new GradientStop(Color.Parse(Tint(color,4)),1)]
        };
        int chunk = Math.Max(1, (int)Math.Ceiling(n / (right - left) * (mini ? 2.45 : 2.1)));
        List<Point> samples = [];
        var stroke = new Pen(B(color), mini ? 1.5 : 2.05, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        void Paint()
        {
            if (samples.Count < 2) { samples.Clear(); return; }
            var area = new StreamGeometry(); var line = new StreamGeometry();
            using (var a = area.Open()) using (var b = line.Open())
            {
                a.BeginFigure(new(samples[0].X, bottom), true); a.LineTo(samples[0]); b.BeginFigure(samples[0], false);
                for (int i = 1; i < samples.Count; i++) { a.LineTo(samples[i]); b.LineTo(samples[i]); }
                b.EndFigure(false); a.LineTo(new(samples[^1].X, bottom)); a.EndFigure(true);
            }
            dc.DrawGeometry(fill, null, area); dc.DrawGeometry(null, stroke, line); samples.Clear();
        }
        int i = 0;
        while (i < n)
        {
            if (!double.IsFinite(series[start + i])) { Paint(); i++; continue; }
            int begin = i;
            double sum = 0;
            while (i < n && i - begin < chunk && double.IsFinite(series[start + i]))
                sum += series[start + i++];
            bool hasMin = dipIdx >= begin && dipIdx < i;
            bool hasMax = peakIdx >= begin && peakIdx < i;
            if (hasMin || hasMax)
            {
                foreach (int idx in new[] { dipIdx, peakIdx }.Distinct().Order())
                    if (idx >= begin && idx < i) samples.Add(new(X(idx), Y(series[start + idx])));
                if (i == n && peakIdx != n - 1 && dipIdx != n - 1)
                    samples.Add(new(X(n - 1), Y(series[start + n - 1])));
            }
            else
            {
                double v = i == n && !mini ? series[start + n - 1] : sum / (i - begin);
                samples.Add(new(X(i == n ? n - 1 : (begin + i - 1) / 2), Y(v)));
            }
        }
        Paint();
        void MarkPoint(int idx, double value, string ink, double offset = 0)
        {
            var pt = new Point(Math.Clamp(X(idx) + offset, left, right), Y(value));
            if (!mini) dc.DrawEllipse(B(Tint(ink, 50)), null, pt, 8, 8);
            dc.DrawEllipse(B(ink), new Pen(B(Card), mini ? 1 : 1.5), pt, mini ? 3.6 : 4.7, mini ? 3.6 : 4.7);
        }
        void MarkExtremes()
        {
            bool overlap = Math.Abs(X(dipIdx) - X(peakIdx)) < 10 && Math.Abs(Y(stats.Min) - Y(peak)) < 10;
            double delta = overlap ? (mini ? 8 : 11) : 0;
            bool nearRight = X(dipIdx) > (left + right) / 2;
            MarkPoint(dipIdx, stats.Min, MinColor, nearRight ? -delta : 0);
            MarkPoint(peakIdx, peak, MaxColor, nearRight ? 0 : delta);
        }
        if (mini) { MarkExtremes(); return; }
        for (int k = 0; k < n;)
        {
            if (double.IsFinite(series[start + k])) { k++; continue; }
            int gap = k++;
            while (k < n && !double.IsFinite(series[start + k])) k++;
            dc.FillRectangle(B(Tint("#EBAF52", 33)), new Rect(X(gap), top, Math.Max(2, X(Math.Min(k, n - 1)) - X(gap)), bottom - top));
        }
        MarkExtremes();
        if (!hover.HasValue && (!pinned.HasValue || pinned.Value < TimeAt(0)))
        {
            Rect Callout(int idx, double value, string ink, string caption, Rect? other)
            {
                var text = Label(caption + " " + meta.Format(value), ink, 11.5, FontWeight.SemiBold);
                double width = text.Width + 16, x = X(idx), y = Y(value);
                double tx = x + width + 10 < right ? x + 10 : x - width - 10;
                double ty = caption == "Min" && y + 26 < bottom ? y + 4 : Math.Max(0, y - 25);
                var rect = new Rect(tx, ty, width, 22);
                if (other is { } taken && rect.Intersects(taken))
                    rect = new Rect(tx, taken.Bottom + 24 <= bottom ? taken.Bottom + 2 : taken.Y - 24, width, 22);
                dc.DrawRectangle(B(Card), null, rect, 5, 5);
                dc.DrawRectangle(B(Tint(ink, 32)), null, rect, 5, 5);
                dc.DrawText(text, new(rect.X + 8, rect.Y + 2));
                return rect;
            }
            var upper = Callout(peakIdx, peak, MaxColor, "Max", null);
            Callout(dipIdx, stats.Min, MinColor, "Min", upper);
        }
        int mi = pinned.HasValue ? pinned.Value - TimeAt(0) : -1;
        if (hover.HasValue) mi = (int)Math.Round((hover.Value.X - left) * (n - 1) / (right - left));
        if (mi >= 0 && mi < n)
        {
            double x = X(mi), v = series[start + mi]; bool missing = double.IsNaN(v);
            dc.DrawLine(new Pen(B(Quiet), 1, new DashStyle([3, 3], 0)), new(x, top), new(x, bottom));
            if (!missing) dc.DrawEllipse(B(mi == dipIdx ? MinColor : mi == peakIdx ? MaxColor : color), new Pen(B(Card), 2), new Point(x, Y(v)), 5.2, 5.2);
            string tag = mi == dipIdx && mi == peakIdx ? "Min / Max " : mi == dipIdx ? "Min " : mi == peakIdx ? "Max " : "";
            var tip = Label(data.Time(TimeAt(mi)) + "    " + (missing ? "No sample" : tag + meta.Format(v)), Fg, 12, FontWeight.SemiBold);
            double tw = tip.Width + 22;
            double tx = x + tw + 13 < right ? x + 12 : x - 12 - tw;
            dc.DrawRectangle(B(Bar), new Pen(B(Line)), new Rect(tx, top + 24, tw, 32), 6, 6);
            dc.DrawText(tip, new(tx + 11, top + 30));
        }
    }
}
