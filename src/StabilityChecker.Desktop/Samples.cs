using System.Globalization;
using System.Text;
namespace StabilityChecker.Desktop;

enum Signal { Heat, Power, Gpu, Fan, CoreV, V12, V5, V33, Fan2, Board, GpuFan, Load }
record Metric(string Name, string Unit, string Icon, string Color, double Low, double High, int Decimals = 0)
{
    public string Number(double n) => double.IsNaN(n) ? "—" : n.ToString(Decimals == 0 ? "#,0" : "F" + Decimals, CultureInfo.InvariantCulture);
    public string Format(double n) => Number(n) + (double.IsNaN(n) ? "" : " " + Unit);
}
record Incident(int Second, string Title, string Detail, string Icon, string Color, Signal Channel);
record Stat(double Min, double Mean, double Max, int Count, int MinAge, int MaxAge);
sealed record Reading(long Ms, DateTimeOffset Stamp, double[] Values, bool Placeholder = false);
sealed class Samples(bool prior)
{
    public readonly bool Prior = prior;
    public const int Span = 3600;
    internal const long HourMs = Span * 1000L;
    public static readonly Dictionary<Signal, Metric> Definitions = new()
    {
        [Signal.Heat] = new("CPU temperature", "°C", "cpu", "#FF983F", 20, 110),
        [Signal.Power] = new("CPU power", "W", "bolt", "#22E6F2", 0, 300),
        [Signal.Gpu] = new("GPU temperature", "°C", "gpu", "#FF50D5", 20, 90),
        [Signal.Fan] = new("Fan 1", "RPM", "fan", "#64AEFF", 600, 1800),
        [Signal.CoreV] = new("CPU core", "V", "cpu", "#FFD165", .6, 1.6, 3),
        [Signal.V12] = new("+12 V", "V", "plug", "#B18AFF", 11.4, 12.6, 3),
        [Signal.V5] = new("+5 V", "V", "plug", "#A1DA57", 4.7, 5.4, 3),
        [Signal.V33] = new("+3.3 V", "V", "plug", "#DA91FA", 3.1, 3.55, 3),
        [Signal.Fan2] = new("Fan 5", "RPM", "fan", "#818CFF", 600, 1800),
        [Signal.Board] = new("Motherboard · sensor 3", "°C", "thermo", "#6BD77B", 20, 110),
        [Signal.GpuFan] = new("GPU fan", "RPM", "fan", "#80D1FF", 1600, 2600),
        [Signal.Load] = new("CPU usage", "%", "usage", "#BEC3CB", 0, 100)
    };
    public static readonly Signal[][] Tables = [
        [Signal.CoreV, Signal.V12, Signal.V5, Signal.V33],
        [Signal.Fan, Signal.Fan2, Signal.GpuFan, Signal.Board],
        [Signal.Heat, Signal.Power, Signal.Load, Signal.Gpu]
    ];
    public static readonly Signal[] Cards = [Signal.Heat, Signal.Power, Signal.Load, Signal.Gpu, Signal.Fan];
    public static bool Estimated(Signal s) => s is Signal.V12 or Signal.V5 or Signal.V33;

    public static readonly string[] Keys = [
        "CPU_Package_C","CPU_Package_W","GPU_C","MB_ITE_IT8689E_Fan_1_RPM","CPU_Core_V",
        "Rail_12V_est_V","Rail_5V_est_V","Rail_3V3_est_V","MB_ITE_IT8689E_Fan_5_RPM",
        "MB_ITE_IT8689E_Temperature_3_C","GPU_fan_RPM","CPU_load_pct"];
    static readonly double[] MissingValues = Enumerable.Repeat(double.NaN, Keys.Length).ToArray();
    readonly List<Reading> rows = new(Span);
    readonly Dictionary<Signal, (double[] Series, Stat Stats)> cache = [];
    public int Now { get; private set; } = Span;
    public int First => Now - rows.Count + 1;
    public int Count => rows.Count;
    public long Boot { get; private set; } = -1;
    public long LastMs => Count == 0 ? 0 : rows[^1].Ms;
    public string DateLabel => DateAt(Now);
    public string DateAt(int slot) => slot < First || slot > Now ? "No samples" : rows[slot - First].Stamp.ToString("MMM d, yyyy", CultureInfo.InvariantCulture);
    public string Time(int slot, bool seconds = true) => slot < First || slot > Now ? "—" :
        rows[slot - First].Stamp.ToString(seconds ? "HH:mm:ss" : "HH:mm", CultureInfo.InvariantCulture);
    internal long Millisecond(int slot) => rows[slot - First].Ms;
    public double Get(Signal s, int slot) => slot < First || slot > Now ? double.NaN : rows[slot - First].Values[(int)s];
    public int Length(int minutes)
    {
        if (minutes == 60) return Count;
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
        if (cursor == null || n == Count || Count < 2) return (Span - n, n, Now);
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
        return (Span - Count + first, end - first, First + end - 1);
    }

    public Stat ChartStats(Signal signal, int minutes, int? cursor)
    {
        var (start, count, end) = Viewport(minutes, cursor);
        var stats = Summary(Window(signal).Series.AsSpan(start, count));
        int offset = Now - end;
        return stats.Count == 0 ? stats : stats with { MinAge = stats.MinAge + offset, MaxAge = stats.MaxAge + offset };
    }
    public void Replace(long boot, IEnumerable<Reading> input)
    {
        Boot = boot; rows.Clear(); cache.Clear(); Now = Span; Append(input);
    }
    public void Append(IEnumerable<Reading> input)
    {
        // Store batches are chronological. A leading row before the window
        // anchors the missing seconds, but does not belong in stats or exports.
        long cutoff = input is IReadOnlyList<Reading> { Count: > 0 } batch ? batch[^1].Ms - HourMs : 0;
        foreach (var frame in input)
        {
            if (frame.Ms <= LastMs) continue;
            if (Count > 0)
            {
                long gap = frame.Ms - LastMs;
                if (gap >= HourMs) { rows.Clear(); Now += Span; }
                else if (gap >= 1600)
                {
                    var last = rows[^1];
                    int seconds = (int)Math.Round(gap / 1000d);
                    int first = last.Ms > cutoff ? 1 : (int)((cutoff - last.Ms) / 1000L + 1);
                    for (int i = first; i < seconds; i++)
                    {
                        rows.Add(new(last.Ms + 1000L * i, last.Stamp.AddSeconds(i), MissingValues, true));
                        Now++;
                    }
                }
            }
            rows.Add(frame); Now++; cache.Clear();
        }
        int expired = Math.Max(0, Count - Span);
        while (expired < Count && rows[expired].Ms <= LastMs - HourMs) expired++;
        if (expired > 0) rows.RemoveRange(0, expired);
    }
    public (double[] Series, Stat Stats) Window(Signal s)
    {
        if (cache.TryGetValue(s, out var w)) return w;
        var a = new double[Span];
        Array.Fill(a, double.NaN, 0, Span - Count);
        for (int i = 0; i < Count; i++) a[Span - Count + i] = rows[i].Values[(int)s];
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
        return minutes == 60 ? hour : Summary(values.AsSpan(Span - Length(minutes)));
    }
    public string MinTime(Stat stats) => stats.Count == 0 ? "—" : Time(Now - stats.MinAge);
    public string MaxTime(Stat stats) => stats.Count == 0 ? "—" : Time(Now - stats.MaxAge);


    public string CsvName => Prior ? "previous" : "current";
    string ExactStamp(int age) => age < 0 || age >= Count ? "" : rows[Count - 1 - age].Stamp.ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", CultureInfo.InvariantCulture);
    static string CsvValue(double v) => double.IsFinite(v) ? v.ToString("R", CultureInfo.InvariantCulture) : "";
    public string ExportExtremes(int minutes)
    {
        var b = new StringBuilder("Sensor,Unit,Minimum,TimeOfMinimum,Maximum,TimeOfMaximum,WindowStart,WindowEnd,ValidSamples,Estimated,Session,BootId");
        b.AppendLine();
        foreach (var (s, m) in Definitions)
        {
            var st = StatsFor(s, minutes);
            string label = m.Name.StartsWith('+') ? "Rail " + m.Name : m.Name;
            b.AppendLine(string.Join(",", label, m.Unit, CsvValue(st.Min), ExactStamp(st.MinAge), CsvValue(st.Max),
                ExactStamp(st.MaxAge), ExactStamp(Length(minutes) - 1), ExactStamp(0), st.Count, Estimated(s) ? "yes" : "no", CsvName, Boot));
        }
        return b.ToString();
    }
    public string Export()
    {
        var b = new StringBuilder("LocalTime,Session,BootId," + string.Join(',', Keys)).AppendLine();
        for (int k = 0; k < Count; k++)
        {
            if (rows[k].Placeholder) continue;
            b.Append(ExactStamp(Count - 1 - k)).Append(',').Append(CsvName).Append(',').Append(Boot);
            foreach (var n in rows[k].Values) b.Append(',').Append(CsvValue(n));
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
        double hot = 0, power = 0;
        for (int i = First; i <= Now + 1; i++)
        {
            double t = Get(Signal.Heat, i), watts = Get(Signal.Power, i);
            bool gap = i <= Now && !double.IsFinite(t);
            if (gap && gapStart < 0) gapStart = i;
            if (!gap && gapStart >= 0)
            {
                int n = i - gapStart;
                if (n >= 2) events.Add(new(gapStart, "Temperature gap", $"{n:N0} missing samples", "warning", "#FBB657", Signal.Heat));
                gapStart = -1;
            }
            if (t >= 100)
            {
                if (hotStart < 0 || t > hot) { hotStart = i; hot = t; }
            }
            else if (hotStart >= 0)
            {
                events.Add(new(hotStart, "High CPU temperature", $"Package reached {hot:0.#} °C", "thermo", Definitions[Signal.Heat].Color, Signal.Heat));
                hotStart = -1; hot = 0;
            }
            if (watts >= 253)
            {
                if (powerStart < 0 || watts > power) { powerStart = i; power = watts; }
            }
            else if (powerStart >= 0)
            {
                events.Add(new(powerStart, "High CPU power", $"Package reached {power:0.#} W", "bolt", Definitions[Signal.Power].Color, Signal.Power));
                powerStart = -1; power = 0;
            }
        }
        var rail = Window(Signal.V12).Stats;
        if (rail.Count > 0) events.Add(new(Now - rail.MinAge, "Lowest +12 V reading", $"{rail.Min:0.000} V · Estimated", "plug", Definitions[Signal.V12].Color, Signal.V12));
        var peak = Window(Signal.Heat).Stats;
        if (peak.Count > 0 && peak.Max < 100) events.Add(new(Now - peak.MaxAge, "Peak CPU temperature", $"{peak.Max:0.#} °C", "thermo", Definitions[Signal.Heat].Color, Signal.Heat));
        var max = Window(Signal.Power).Stats;
        if (max.Count > 0 && max.Max < 253) events.Add(new(Now - max.MaxAge, "Peak CPU power", $"{max.Max:0.#} W", "bolt", Definitions[Signal.Power].Color, Signal.Power));
        return events.OrderByDescending(e => e.Second).ToArray();
    }
}
