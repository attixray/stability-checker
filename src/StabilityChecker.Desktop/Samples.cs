using System.Globalization;
using System.Text;
namespace StabilityChecker.Desktop;

record Metric(string Name, string Unit, string Icon, string Color, double Low, double High, int Decimals = 0)
{
    public string Number(double n) => double.IsNaN(n) ? "—" : Unit.Length == 0 ? (n >= .5 ? "On" : "Off") :
        n.ToString(Decimals == 0 ? "#,0" : Unit == "W" && Decimals == 3 ? "0.###" : "F" + Decimals, CultureInfo.InvariantCulture);
    public string Format(double n) => Number(n) + (double.IsNaN(n) || Unit.Length == 0 ? "" : " " + Unit);
    public string Average(double n) => Unit.Length == 0 && double.IsFinite(n)
        ? (100 * n).ToString("0.##", CultureInfo.InvariantCulture) + "%" : Format(n);
}
record Incident(int Second, string Title, string Detail, string Icon, string Color, Signal Channel);
record Stat(double Min, double Mean, double Max, int Count, int MinAge, int MaxAge);
sealed record Reading(long Ms, DateTimeOffset Stamp, double[] Values, bool Placeholder = false, long BootId = -1,
    Dictionary<Signal, double>? BoardValues = null, long WakeResult = 0)
{
    internal double Value(Signal signal) => signal.Index >= 0 ? Values[signal.Index]
        : BoardValues?.GetValueOrDefault(signal, double.NaN) ?? double.NaN;
}

sealed class Samples(bool prior)
{
    public readonly bool Prior = prior;
    public static readonly string[] Keys = Signal.Fixed.Select(s => s.Key).ToArray();
    public static readonly Signal[] Cards = [Signal.Heat, Signal.Power, Signal.Load, Signal.Gpu, Signal.Fan, Signal.Clock];
    readonly int[] throttleCounts = new int[Signal.Throttles.Length];
    internal int ThrottleMask { get; private set; }
    readonly Dictionary<Signal, int> boardCounts = [];
    internal int ChannelRevision { get; private set; }
    Signal[]? cooling, batteries;
    static readonly StringComparer ChannelOrder = StringComparer.Create(CultureInfo.InvariantCulture, CompareOptions.NumericOrdering);

    internal Signal[] Table(int group) => group switch
    {
        0 => [Signal.CoreV, Signal.V12, Signal.V5, Signal.V33],
        1 => cooling ??= [.. boardCounts.Keys.Where(s => !s.IsBattery && s != Signal.GpuPower).OrderByDescending(s => s.IsFan)
            .ThenBy(s => s.Key, ChannelOrder), Signal.GpuFan],
        3 => batteries ??= boardCounts.Keys.Where(s => s.IsBattery).OrderBy(s => s.Key, ChannelOrder).ToArray(),
        _ => [Signal.Heat, Signal.Power, Signal.Load, Signal.Clock, Signal.PL1, Signal.PL2, .. Signal.Throttles, Signal.Gpu,
            .. boardCounts.Keys.Where(s => s == Signal.GpuPower)]
    };

    internal Signal FanCard => Table(1).FirstOrDefault(s => s.IsFan && Window(s).Stats.Count > 0, Signal.NoFan);

    void TrackChannels(Reading row, int delta)
    {
        int previous = ThrottleMask;
        for (int i = 0; i < throttleCounts.Length; i++)
        {
            if (!double.IsFinite(row.Value(Signal.Throttles[i]))) continue;
            throttleCounts[i] += delta;
            if (throttleCounts[i] > 0) ThrottleMask |= 1 << i;
            else ThrottleMask &= ~(1 << i);
        }
        if (previous != ThrottleMask) ChannelRevision++;
        if (row.BoardValues == null) return;
        foreach (var channel in row.BoardValues.Keys)
        {
            int before = boardCounts.GetValueOrDefault(channel);
            int after = before + delta;
            if (after > 0) boardCounts[channel] = after;
            else boardCounts.Remove(channel);
            if (before == 0 || after == 0)
            {
                cooling = batteries = null;
                ChannelRevision++;
            }
        }
    }

    static readonly double[] MissingValues = Enumerable.Repeat(double.NaN, Keys.Length).ToArray();
    readonly List<Reading> rows = [];
    readonly Dictionary<Signal, (double[] Series, Stat Stats)> cache = [];
    public int Now { get; private set; }
    public int First => Now - rows.Count + 1;
    public int Count => rows.Count;
    public long Boot { get; private set; } = -1;
    public long LastMs => Count == 0 ? 0 : rows[^1].Ms;
    public string DateLabel => DateAt(Now);
    public string DateAt(int slot) => slot < First || slot > Now ? "No samples" : rows[slot - First].Stamp.ToString("MMM d, yyyy", CultureInfo.InvariantCulture);
    public string Time(int slot, bool seconds = true) => slot < First || slot > Now ? "—" :
        rows[slot - First].Stamp.ToString(seconds ? "HH:mm:ss" : "HH:mm", CultureInfo.InvariantCulture);
    internal long Millisecond(int slot) => rows[slot - First].Ms;
    public double Get(Signal s, int slot) => slot < First || slot > Now ? double.NaN : rows[slot - First].Value(s);
    public int Length(int minutes)
    {
        long cutoff = LastMs - minutes * 60000L;
        int a = 0, b = Count;
        while (a < b) { int mid = (a + b) / 2; if (rows[mid].Ms <= cutoff) a = mid + 1; else b = mid; }
        return Count - a;
    }
    public int SlotAt(double fraction) => Count <= 1 ? Now :
        First + (int)Math.Round(Math.Clamp(fraction, 0, 1) * (Count - 1));

    // Keep the entire zoom interval visible even at the first and last sample.
    public (int Start, int Count, int End) Viewport(int minutes, int? cursor)
    {
        int n = Length(minutes);
        if (cursor == null || n == Count || Count < 2) return (Count - n, n, Now);
        int middle = Math.Clamp(cursor.Value, First, Now) - First;
        long width = minutes * 60000L;
        long left = Math.Clamp(rows[middle].Ms - width / 2, rows[0].Ms, LastMs - width + 1);
        int LowerBound(long time)
        {
            int a = 0, b = Count;
            while (a < b)
            {
                int i = (a + b) / 2;
                if (rows[i].Ms < time) a = i + 1; else b = i;
            }
            return a;
        }
        int first = LowerBound(left), end = LowerBound(left + width);
        return (first, end - first, First + end - 1);
    }

    public Stat ChartStats(Signal signal, int minutes, int? cursor)
    {
        var (start, count, end) = Viewport(minutes, cursor);
        var stats = Summary(Series(signal, start, count));
        int offset = Now - end;
        return stats.Count == 0 ? stats : stats with { MinAge = stats.MinAge + offset, MaxAge = stats.MaxAge + offset };
    }
    public void Replace(long boot, IEnumerable<Reading> input)
    {
        boardCounts.Clear();
        Array.Clear(throttleCounts);
        ThrottleMask = 0;
        cooling = batteries = null;
        ChannelRevision++;
        Boot = boot; rows.Clear(); cache.Clear(); Now = 0; Append(input);
    }
    public void Append(IEnumerable<Reading> input)
    {
        foreach (var frame in input)
        {
            if (frame.Ms <= LastMs) continue;
            if (Count > 0 && frame.Ms - LastMs >= 1600)
            {
                var last = rows[^1];
                // Mark long gaps at both ends without allocating hours of empty slots.
                int missing = (int)Math.Min(int.MaxValue, Math.Round((frame.Ms - last.Ms) / 1000d) - 1);
                void Mark(int offset)
                {
                    rows.Add(new(last.Ms + 1000L * offset, last.Stamp.AddSeconds(offset), MissingValues, true));
                    Now++;
                }
                if (missing > 60) { Mark(1); Mark(missing); }
                else for (int i = 1; i <= missing; i++) Mark(i);
            }
            TrackChannels(frame, 1);
            rows.Add(frame); Now++; cache.Clear();
        }
    }

    internal void TrimBefore(long earliest)
    {
        if (Count == 0 || (earliest > 0 && rows[0].Ms >= earliest)) return;
        int n = rows.FindIndex(r => earliest > 0 && !r.Placeholder && r.Ms >= earliest);
        if (n < 0) n = Count;
        for (int i = 0; i < n; i++) TrackChannels(rows[i], -1);
        rows.RemoveRange(0, n);
        cache.Clear();
    }

    // Only materialize the requested plot window, even with hours of data.
    internal double[] Series(Signal s, int start, int count)
    {
        var series = new double[count];
        for (int i = 0; i < count; i++) series[i] = rows[start + i].Value(s);
        return series;
    }

    public (double[] Series, Stat Stats) Window(Signal s)
    {
        if (cache.TryGetValue(s, out var w)) return w;
        int length = Length(60);
        var a = Series(s, Count - length, length);
        return cache[s] = (a, Summary(a));
    }
    // Return viewport-relative indices. Keep each continuous run separate, with
    // both endpoints and the low and high of every bucket in sampling order.
    internal static IEnumerable<List<int>> LineSegments(double[] values, int start, int count, int chunk)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(chunk, 1);
        int i = 0;
        bool Valid(int index) => index < count && double.IsFinite(values[start + index]);
        while (i < count)
        {
            if (!Valid(i)) { i++; continue; }
            var segment = new List<int> { i };
            while (Valid(i))
            {
                int min = i, max = i, stop = Math.Min(count, i + chunk);
                while (i < stop && Valid(i))
                {
                    if (values[start + i] < values[start + min]) min = i;
                    if (values[start + i] > values[start + max]) max = i;
                    i++;
                }
                int first = Math.Min(min, max);
                if (segment[^1] != first) segment.Add(first);
                if (min != max) segment.Add(Math.Max(min, max));
            }
            if (segment[^1] != i - 1) segment.Add(i - 1);
            yield return segment;
        }
    }

    // Keep the first occurrence of either tied extreme. Gaps still occupy time slots.
    public static Stat Summary(ReadOnlySpan<double> vals)
    {
        double lo = double.PositiveInfinity, hi = double.NegativeInfinity, total = 0;
        int count = 0, minAge = -1, maxAge = -1;
        for (int i = 0; i < vals.Length; i++)
        {
            double n = vals[i];
            if (!double.IsFinite(n)) continue;
            if (n < lo) { lo = n; minAge = vals.Length - i - 1; }
            if (n > hi) { hi = n; maxAge = vals.Length - i - 1; }
            total += n;
            count++;
        }
        return count > 0 ? new(lo, total / count, hi, count, minAge, maxAge) : new(double.NaN, double.NaN, double.NaN, 0, -1, -1);
    }
    public Stat StatsFor(Signal signal, int minutes)
    {
        var (values, hour) = Window(signal);
        return minutes == 60 ? hour : Summary(values.AsSpan(values.Length - Length(minutes)));
    }
    public string MinTime(Stat stats) => stats.Count == 0 ? "—" : Time(Now - stats.MinAge);
    public string MaxTime(Stat stats) => stats.Count == 0 ? "—" : Time(Now - stats.MaxAge);


    public string CsvName => Prior ? $"boot-{Boot}" : "current";
    string ExactStamp(int age) => age < 0 || age >= Count ? "" : rows[Count - 1 - age].Stamp.ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", CultureInfo.InvariantCulture);
    static string CsvValue(double v) => double.IsFinite(v) ? v.ToString("R", CultureInfo.InvariantCulture) : "";
    public string ExportExtremes(int minutes)
    {
        var b = new StringBuilder("Sensor,Unit,Minimum,TimeOfMinimum,Maximum,TimeOfMaximum,WindowStart,WindowEnd,ValidSamples,Estimated,Session,BootId");
        b.AppendLine();
        foreach (var s in ExportChannels())
        {
            var m = s.Metric;
            var st = StatsFor(s, minutes);
            string label = m.Name.StartsWith('+') ? "Rail " + m.Name : m.Name;
            b.AppendLine(string.Join(",", label, m.Unit, CsvValue(st.Min), ExactStamp(st.MinAge), CsvValue(st.Max),
                ExactStamp(st.MaxAge), ExactStamp(Length(minutes) - 1), ExactStamp(0), st.Count, s.Estimated ? "yes" : "no", CsvName, Boot));
        }
        return b.ToString();
    }
    Signal[] ExportChannels() => [.. Signal.Fixed, .. boardCounts.Keys.OrderBy(s => s.Key, ChannelOrder)];

    public string Export()
    {
        var columns = ExportChannels();
        var b = new StringBuilder("LocalTime,Session,BootId," + string.Join(',', columns.Select(s => s.Key))).AppendLine();
        for (int k = 0; k < Count; k++)
        {
            if (rows[k].Placeholder) continue;
            b.Append(ExactStamp(Count - 1 - k)).Append(',').Append(CsvName).Append(',').Append(Boot);
            foreach (var channel in columns) b.Append(',').Append(CsvValue(rows[k].Value(channel)));
            b.AppendLine();
        }
        return b.ToString();
    }
    public Incident[] Events()
    {
        var events = new List<Incident>();
        if (Count == 0) return [];
        if (Prior) events.Add(new(Now, "Before restart", "Last saved reading", "off", Quiet, Signal.Heat));
        int gapStart = -1, hotStart = -1, powerStart = -1;
        long lastWake = 0;
        double lastPL1 = double.NaN, lastPL2 = double.NaN;
        double hot = 0, power = 0;
        for (int i = First; i <= Now + 1; i++)
        {
            double t = Get(Signal.Heat, i), watts = Get(Signal.Power, i);
            if (i <= Now)
            {
                long wake = rows[i - First].WakeResult;
                var a = Get(Signal.PL1, i);
                var b = Get(Signal.PL2, i);
                bool changed = (double.IsFinite(a) && double.IsFinite(lastPL1) && a != lastPL1) ||
                    (double.IsFinite(b) && double.IsFinite(lastPL2) && b != lastPL2);
                if (wake > lastWake)
                {
                    lastWake = wake;
                    var status = (WakeStatus)(wake % 10);
                    var detail = status switch
                    {
                        WakeStatus.Matched => "Saved profile already active",
                        WakeStatus.Reapplied => "Saved profile reapplied and verified",
                        WakeStatus.Skipped => "Limits left unchanged. Check Windows events.",
                        _ => "Verification failed. Check Windows events."
                    };
                    bool ok = status is WakeStatus.Matched or WakeStatus.Reapplied;
                    events.Add(new(i, "CPU limits after wake", detail, ok ? "bolt" : "warning",
                        ok ? Signal.PL1.Metric.Color : "#FBB657", Signal.PL1));
                }
                if (changed)
                {
                    var channel = a != lastPL1 && double.IsFinite(a) ? Signal.PL1 : Signal.PL2;
                    events.Add(new(i, "CPU limits changed",
                        $"PL1 {Signal.PL1.Metric.Format(a)}  ·  PL2 {Signal.PL2.Metric.Format(b)}",
                        "bolt", channel.Metric.Color, channel));
                }
                if (double.IsFinite(a)) lastPL1 = a;
                if (double.IsFinite(b)) lastPL2 = b;
            }
            bool gap = i <= Now && !double.IsFinite(t);
            if (gap && gapStart < 0) gapStart = i;
            if (!gap && gapStart >= 0)
            {
                long n = i - gapStart;
                if (n > 1) n = Math.Max(n, (long)Math.Round((Millisecond(i - 1) - Millisecond(gapStart)) / 1000d) + 1);
                if (n >= 2) events.Add(new(gapStart, "Temperature gap", $"{n:N0} missing samples", "warning", "#FBB657", Signal.Heat));
                gapStart = -1;
            }
            if (t >= 100)
            {
                if (hotStart < 0 || t > hot) { hotStart = i; hot = t; }
            }
            else if (hotStart >= 0)
            {
                events.Add(new(hotStart, "High CPU temperature", $"Package reached {hot:0.#} °C", "thermo", Signal.Heat.Metric.Color, Signal.Heat));
                hotStart = -1; hot = 0;
            }
            if (watts >= 253)
            {
                if (powerStart < 0 || watts > power) { powerStart = i; power = watts; }
            }
            else if (powerStart >= 0)
            {
                events.Add(new(powerStart, "High CPU power", $"Package reached {power:0.#} W", "bolt", Signal.Power.Metric.Color, Signal.Power));
                powerStart = -1; power = 0;
            }
        }
        var rail = Window(Signal.V12).Stats;
        if (rail.Count > 0) events.Add(new(Now - rail.MinAge, "Lowest +12 V reading", $"{rail.Min:0.000} V · Estimated", "plug", Signal.V12.Metric.Color, Signal.V12));
        var peak = Window(Signal.Heat).Stats;
        if (peak.Count > 0 && peak.Max < 100) events.Add(new(Now - peak.MaxAge, "Peak CPU temperature", $"{peak.Max:0.#} °C", "thermo", Signal.Heat.Metric.Color, Signal.Heat));
        var max = Window(Signal.Power).Stats;
        if (max.Count > 0 && max.Max < 253) events.Add(new(Now - max.MaxAge, "Peak CPU power", $"{max.Max:0.#} W", "bolt", Signal.Power.Metric.Color, Signal.Power));
        return events.OrderByDescending(e => e.Second).ToArray();
    }
}
