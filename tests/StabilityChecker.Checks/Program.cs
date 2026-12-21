using StabilityChecker.Desktop;
using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
SQLitePCL.Batteries_V2.Init();
static void Assert(bool ok, string name) { if (!ok) throw new InvalidOperationException(name); }
static string Json(double? v) => JsonSerializer.Serialize(new { CPU_Package_C = v, CPU_Core_V = 1.25, Rail_12V_est_V = v is null ? null : v / 10 });
using var temp = new PrivateStore();
string dbpath = Path.Combine(temp.Root, "fixture.sqlite");
long start = DateTimeOffset.Parse("2025-11-18T23:59:50.123+01:00").ToUnixTimeMilliseconds();
void Insert(SqliteConnection db, long id, int second, double? value)
{
    using var q = db.CreateCommand();
    q.CommandText = "INSERT INTO samples VALUES($t,$b,$stamp,$d)";
    var when = DateTimeOffset.FromUnixTimeMilliseconds(start + second * 1000L).ToOffset(TimeSpan.FromHours(1));
    q.Parameters.AddWithValue("$t", when.ToUnixTimeMilliseconds());
    q.Parameters.AddWithValue("$b", id); q.Parameters.AddWithValue("$stamp", when.ToString("o"));
    q.Parameters.AddWithValue("$d", Json(value));
    q.ExecuteNonQuery();
}
using (var writer = SensorStore.Open(dbpath, false))
{
    using var q = writer.CreateCommand();
    q.CommandText = "CREATE TABLE samples(t INTEGER PRIMARY KEY, boot INTEGER, stamp TEXT,data TEXT); CREATE TABLE boots(which TEXT PRIMARY KEY,boot INTEGER); INSERT INTO boots VALUES('current',2),('previous',1);";
    q.ExecuteNonQuery();
    Insert(writer, 1, -6000, 51); Insert(writer, 1, -5999, 54);
    Insert(writer, 2, 0, 45); Insert(writer, 2, 1, null); Insert(writer, 2, 4, 0); Insert(writer, 2, 10, 100);
    using var source = new SensorStore(dbpath);
    var first = source.Poll(-1, 0, -1);
    Assert(first.Reset && first.PriorBoot == 1 && first.Before?.Length == 2 && first.Frames.Length == 4, "Independent pre-restart data");
    var previous = new Samples(true); previous.Replace(first.PriorBoot, first.Before!);
    var live = new Samples(false); live.Replace(first.Boot, first.Frames);
    Assert(previous.Get(Signal.Heat, previous.Now) == 54 && live.Count == 11, "Gap alignment");
    var stats = live.Window(Signal.Heat).Stats;
    Assert(stats.Count == 3 && stats.Min == 0 && stats.Max == 100 && live.MinTime(stats) == "23:59:54" && live.MaxTime(stats) == "00:00:00", "Midnight, missing samples and true zero");
    Assert(live.Events().Any(x => x.Title == "Temperature gap"), "Gap event");
    Insert(writer, 2, 11, 100);
    var next = source.Poll(first.Boot, live.LastMs, first.PriorBoot);
    Assert(!next.Reset && next.Before == null && next.Frames.Length == 1, "Incremental WAL read");
    live.Append(next.Frames);
    Assert(live.StatsFor(Signal.Heat, 5).MaxAge == 1, "First occurrence of tied peak");
    Assert(live.Export().Trim().Split('\n').Length == 6, "Raw export does not create samples");
    Assert(live.ExportExtremes(5).Contains("2025-11-19T00:00:00.123+01:00"), "Export preserves timestamp");
    Assert(double.IsNaN(live.StatsFor(Signal.Fan, 60).Min), "Missing fan never becomes zero");
    q.CommandText = "UPDATE boots SET boot=boot+1"; q.ExecuteNonQuery();
    Insert(writer, 3, 20000, 38);
    var after = source.Poll(first.Boot, live.LastMs, first.PriorBoot);
    Assert(after.Boot == 3 && after.Reset && after.Before?.Length == 5 && after.Frames.Length == 1, "Restart rollover");
    // Each session has a different tail. Bound sparse history before gap expansion.
    Insert(writer, 2, 11 - 3600, 9);
    Insert(writer, 3, 20000 - 3600, 10);
    Insert(writer, 3, 20000 - 3599, 20);
    var bounded = source.Poll(-1, 0, -1);
    var hour = new Samples(false); hour.Replace(bounded.Boot, bounded.Frames);
    var priorHour = new Samples(true); priorHour.Replace(bounded.PriorBoot, bounded.Before!);
    Assert(bounded.Before?.Length == 6 && bounded.Frames.Length == 3 &&
        hour.Window(Signal.Heat).Stats.Min == 20 && priorHour.Window(Signal.Heat).Stats.Count == 4 &&
        hour.Millisecond(hour.First) > bounded.Frames[^1].Ms - Samples.HourMs, "One anchor per boot outside stats");
    var resumed = source.Poll(3, start, 2);
    Assert(!resumed.Reset && resumed.Before == null && resumed.Frames.Length == 3, "Resume after long pause");
    q.CommandText = "DELETE FROM samples WHERE boot=3"; q.ExecuteNonQuery();
    var cleared = source.Poll(3, bounded.Frames[^1].Ms, 2);
    Assert(cleared.Reset && cleared.Frames.Length == 0 && cleared.Before?.Length == 6, "Truncated current session");
    Console.WriteLine("OK  Two sessions, timestamp offsets, gaps, real zeros, WAL refresh, ties, CSV and boot rollover");
}
// The same sparse recording must look identical live and after reopening.
using (var writer = SensorStore.Open(dbpath, false))
using (var source = new SensorStore(dbpath))
{
    var live = new Samples(false);
    const int origin = 30000;
    foreach (var second in new[] { -12000, -7000, 0, 2400, 4200 })
    {
        Insert(writer, 3, origin + second, second == 0 ? 111 : 42);
        var step = source.Poll(live.Boot, live.LastMs, 2);
        if (step.Reset) live.Replace(step.Boot, step.Frames);
        else live.Append(step.Frames);
    }
    void VerifyHour(Samples data)
    {
        Assert(data.Count == 3600 && data.Millisecond(data.First) == start + (origin + 601) * 1000L,
            "The first in-range gap starts one second after the cutoff");
        Assert(data.Events().Count(e => e.Title == "Temperature gap") == 2 &&
            data.Events().Where(e => e.Title == "Temperature gap").All(e => e.Detail == "1,799 missing samples"),
            "Keep both gaps when the first crosses the cutoff");
        Assert(data.Window(Signal.Heat).Stats is { Count: 2, Max: 42 } && data.Export().Trim().Split('\n').Length == 3,
            "Never include the anchor or gap placeholders in statistics or exports");
    }
    VerifyHour(live);
    var batch = source.Poll(-1, 0, -1);
    Assert(batch.Frames.Length == 3, "Only one out-of-window anchor is fetched");
    var reopened = new Samples(false); reopened.Replace(batch.Boot, batch.Frames);
    VerifyHour(reopened);
    Assert(reopened.Export() == live.Export(), "Consistent raw history after reopening");
    var resumed = new Samples(false);
    resumed.Append(source.Poll(3, start, 2).Frames);
    VerifyHour(resumed);
    using var q = writer.CreateCommand();
    q.CommandText = "UPDATE boots SET boot=boot+1"; q.ExecuteNonQuery();
    Insert(writer, 4, origin + 10000, 50);
    var rollover = source.Poll(3, live.LastMs, 2);
    var prior = new Samples(true); prior.Replace(rollover.PriorBoot, rollover.Before!);
    VerifyHour(prior);
    Insert(writer, 4, origin + 13600, 55);
    var one = source.Poll(-1, 0, -1);
    reopened.Replace(one.Boot, one.Frames);
    Assert(reopened.Count == 1 && reopened.Get(Signal.Heat, reopened.Now) == 55, "No synthetic hour after long downtime");
    Console.WriteLine("OK  Matching gap history live, reopened, resumed and before restart");
}
double[] spikes = [1234, 45, 100, 30, 45, 45, 31, 99, 45, 44, double.NaN, 80, double.NaN, 42, 42, 42, -1];
var segments = Samples.LineSegments(spikes, 1, spikes.Length - 2, 4).ToArray();
Assert(segments.Length == 3 && segments[0].SequenceEqual(new[] { 0, 1, 2, 5, 6, 8 }) &&
    segments[1].SequenceEqual(new[] { 10 }) && segments[2].SequenceEqual(new[] { 12, 14 }),
    "Line preserves local spikes, dips, run endpoints and isolated readings in order");
Assert(!Samples.LineSegments([double.NaN, double.NaN], 0, 2, 1).Any(), "No line through missing data");
Console.WriteLine("OK  Line reduction across gaps and local extrema");
var test = new Samples(false);
var original = DateTimeOffset.Now.AddMinutes(-65);
test.Replace(11, Enumerable.Range(0, 3900).Select(n =>
{
    var ts = original.AddSeconds(n);
    return new Reading(ts.ToUnixTimeMilliseconds(), ts, Enumerable.Repeat((double)n, 12).ToArray());
}));
Assert(test.Count == 3600 && test.StatsFor(Signal.Heat, 60).Min == 300 && test.StatsFor(Signal.Heat, 15).Min == 3000 && test.StatsFor(Signal.Heat, 5).Min == 3600, "Window boundaries");
Console.WriteLine("OK  Exact 5, 15 and 60 minute ranges");
Assert(test.SlotAt(-1) == test.First && test.SlotAt(1.1) == test.Now, "Timeline bounds");
foreach (int range in new[] {5, 15, 60})
foreach (int slot in new[] {test.First, test.First + 1, test.SlotAt(.5), test.Now - 1, test.Now})
{
    var (index, length, last) = test.Viewport(range, slot);
    int firstSlot = last - length + 1;
    Assert(length == range * 60 && firstSlot <= slot && slot <= last, "Cursor remains in view");
    var stats = test.ChartStats(Signal.Heat, range, slot);
    Assert(stats.Min == test.Get(Signal.Heat, firstSlot) && stats.Max == test.Get(Signal.Heat, last), "Chart matches viewport");
    Assert(test.MinTime(stats) == test.Time(firstSlot) && test.MaxTime(stats) == test.Time(last), "Absolute extrema times");
    Assert(test.Window(Signal.Heat).Series[index] == stats.Min, "Viewport array offset");
}
var frozen = test.SlotAt(.5);
var value = test.Get(Signal.Heat, frozen);
var nextStamp = original.AddSeconds(3900);
test.Append([new(nextStamp.ToUnixTimeMilliseconds(), nextStamp, new double[12])]);
Assert(test.Get(Signal.Heat, frozen) == value, "Live append preserves selected second");
var empty = new Samples(true);
Assert(empty.Viewport(5, null).Count == 0 && empty.ChartStats(Signal.Power, 15, null).Count == 0, "Empty history");
Console.WriteLine("OK  Timeline bounds, scrolling, live append, zoomed ranges and timestamps");
var saved = new Samples(true);
var tracks = new RecordingTimeline(saved, test);
Assert(!tracks.Split && tracks.At(0, .05) == (test, test.First), "Current only");
saved.Replace(10, Enumerable.Range(0, 60).Select(n =>
{
    var t = original.AddHours(-2).AddSeconds(n);
    return new Reading(t.ToUnixTimeMilliseconds(), t, new double[12]);
}));
Assert(tracks.Split && tracks.At(-1, .05) == (saved, saved.First) && tracks.At(2, .05) == (test, test.Now), "Both endpoints");
Assert(tracks.At(.5, .05) == (saved, saved.Now) && tracks.At(.51, .05) == (test, test.First), "Skip downtime");
Assert(tracks.Step(test, test.First, -1) == (saved, saved.Now), "Step back across restart");
Assert(tracks.Step(saved, saved.Now, 1) == (test, test.First), "Step forward across restart");
Assert(tracks.Step(test, test.First, -60) == (saved, saved.First), "Minute step");
Assert(tracks.Step(saved, saved.First, -1) == (saved, saved.First), "Clamp earliest");
Assert(tracks.Step(test, test.Now, 1) == (test, test.Now), "Clamp latest");
var priorOnly = new RecordingTimeline(saved, empty);
Assert(!priorOnly.Split && priorOnly.At(1, .05) == (saved, saved.Now), "Waiting for first live reading");
Console.WriteLine("OK  Shared timeline, restart boundary, keyboard steps and single sessions");
var selection = new SeriesSelection();
selection.Toggle(Signal.Power);
selection.Toggle(Signal.Load);
Assert(selection.Channels.SequenceEqual(new[]{ Signal.Heat, Signal.Power, Signal.Load }), "Selected CPU signals");
selection.Toggle(Signal.Power);
Assert(selection.Channels.SequenceEqual(new[]{ Signal.Heat, Signal.Load }), "Remove one channel");
selection.Toggle(Signal.Power);
Assert(selection.Channels.SequenceEqual(new[]{ Signal.Heat, Signal.Load, Signal.Power }), "Re-enabled signal on top");
selection.Toggle(Signal.Heat);
selection.Toggle(Signal.Heat);
Assert(selection.Channels.SequenceEqual(new[]{ Signal.Load, Signal.Power, Signal.Heat }), "Preserve other layers");
selection.Single = Signal.Load;
selection.Toggle(Signal.Load);
Assert(selection.Channels.SequenceEqual(new[]{ Signal.Load }), "Last channel remains visible");
Assert(Samples.Cards.Contains(Signal.Load) && Samples.Keys[(int)Signal.Load] == "CPU_load_pct", "Total CPU card");
var cpu = new Samples(false);
cpu.Replace(1, new double[]{0, double.NaN, 100}.Select((value, i) => {
    var values = Enumerable.Repeat(double.NaN, Samples.Keys.Length).ToArray();
    values[(int)Signal.Load] = value;
    var timestamp = original.AddSeconds(i);
    return new Reading(timestamp.ToUnixTimeMilliseconds(), timestamp, values);
}));
var utilization = cpu.ChartStats(Signal.Load, 5, cpu.First);
Assert(utilization.Count == 2 && utilization.Mean == 50 && utilization.Min == 0 && utilization.Max == 100, "CPU range and missing sample");
Assert(cpu.Export().Split('\n')[0].TrimEnd().EndsWith(",CPU_load_pct") &&
    cpu.ExportExtremes(5).Contains("CPU usage,%,0,"), "CPU usage exports");
Console.WriteLine("OK  Multi-selection, total CPU usage, gaps, range and exports");
var candleSeries = new Samples(false);
double[] input = [double.NaN, 20, 80, 10, 30, double.NaN, double.NaN, double.NaN, double.NaN,
    double.NaN, 0, 100, 25, double.NaN, double.NaN, 50];
var midnight = DateTimeOffset.Parse("2026-01-02T00:00:00+01:00");
candleSeries.Replace(3, input.Select((value, i) =>
{
    var t = midnight.AddSeconds(i - 5).AddMilliseconds(120);
    return new Reading(t.ToUnixTimeMilliseconds(), t, Enumerable.Repeat(value, Samples.Keys.Length).ToArray());
}));
List<Candle> Bars(int seconds, int offset = 0) => Candle.Collect(candleSeries, Signal.Heat, candleSeries.First + offset, candleSeries.Now, seconds);
var bars = Bars(5);
Assert(bars.Count == 3 && bars[0].Valid == 4 && bars[1].First == candleSeries.First + 10, "Skip empty periods and missing samples");
Assert(bars[0].Open == 20 && bars[0].Low == 10 && bars[0].High == 80 &&
    bars[0].Body(CandleBody.Median) == new CandleBand(17.5, 42.5, 25) &&
    bars[0].Body(CandleBody.Last) == new CandleBand(20, 30, 30), "Interpolated quartiles and traditional body");
Assert(bars[1].Median == 25 && bars[1].Low == 0 && bars[1].High == 100 &&
    bars[2].Open == 50 && bars[2].Close == 50 && bars[2].Valid == 1, "Real zero, spike and partial candle");
Assert(bars[2].StdDev == 0 && bars[2].Body(CandleBody.Median) == new CandleBand(50, 50, 50)
    && bars[2].Body(CandleBody.Average) == new CandleBand(50, 50, 50), "Single valid reading collapses to a line");
Assert(Bars(5, 3)[0].Median == 20 && Bars(5, 3)[1] == bars[1], "Moving viewport preserves clock alignment");
Assert(Bars(15).Count == 2 && Bars(60).Count == 2, "Minute boundary at midnight");
Assert(candleSeries.Get(Signal.Heat, candleSeries.First + 2) == 80, "Candle sorting leaves raw readings intact");
Candle Minute(params double[] values)
{
    var readings = new Samples(true);
    readings.Replace(4, values.Select((v,i) =>
    {
        var t = midnight.AddSeconds(i);
        return new Reading(t.ToUnixTimeMilliseconds(), t, Enumerable.Repeat(v, Samples.Keys.Length).ToArray());
    }));
    return Candle.Collect(readings, Signal.Heat, readings.First, readings.Now, 60).Single();
}
var spike = Minute(Enumerable.Repeat(40d,55).Concat(Enumerable.Repeat(100d,5)).ToArray());
var spread = spike.Body(CandleBody.Average);
Assert(spike.Body(CandleBody.Median) == new CandleBand(40,40,40) && spike.High == 100, "Flat IQR retains high wick");
Assert(Math.Abs(spike.StdDev - Math.Sqrt(275)) < 1e-10 && Math.Abs(spread.Mark - 45) < 1e-10 &&
    spread.Clipped && spread.Lower == 40 && Math.Abs(spread.Upper - (45 + Math.Sqrt(275))) < 1e-10,
    "Population SD with lower clipping");
var dip = Minute(10, 40, 40, 40, 40).Body(CandleBody.Average);
Assert(dip.Clipped && dip.Upper == 40 && dip.Lower == 22, "Upper clipping");
var normal = Minute(40,30,20,10,0);
Assert(normal.Body(CandleBody.Median) == new CandleBand(10,30,20) &&
    normal.Body(CandleBody.Last) == new CandleBand(0,40,0) && !normal.Body(CandleBody.Average).Clipped,
    "Odd sample, descending close and unclipped spread");
Assert(Minute(0,100).Body(CandleBody.Median) == new CandleBand(25,75,50), "Two-sample interpolation");
Console.WriteLine("OK  Median with quartiles, population SD and clipping, first/last, missing samples and spikes");
string settingsPath = Path.Combine(temp.Root, "settings.json");
var fresh = Settings.Load(settingsPath);
var restored = new SeriesSelection();
Assert((fresh.Chart ?? new ChartPreferences()).Restore(restored) == ((CandleBody?)null, CandleBody.Median, 60)
    && restored.Channels.SequenceEqual(new[]{ Signal.Heat }), "Fresh install opens CPU temperature in Line mode");
File.WriteAllText(settingsPath, """{"Light":true,"Accent":"#BB9BFF","CloseToTray":false,"Database":"example.sqlite"}""");
var legacy = Settings.Load(settingsPath);
Assert(legacy.Chart == null && legacy.Light && legacy.Database == "example.sqlite" && !legacy.CloseToTray, "Read pre-chart preferences");
var chosen = new SeriesSelection { Single = Signal.Power };
chosen.Toggle(Signal.V12);
chosen.Toggle(Signal.Heat);
chosen.Toggle(Signal.V12);
chosen.Toggle(Signal.V12);
foreach (var body in Enum.GetValues<CandleBody>())
foreach (var candles in new[]{ false, true })
foreach (var duration in new[]{ 5, 15, 60 })
{
    var model = legacy with { Chart = ChartPreferences.Capture(chosen, candles, body, duration) };
    Assert(model.Save(), "Save view before closing");
    var fromDisk = Settings.Load(settingsPath);
    Assert(fromDisk.Light && fromDisk.Accent == "#BB9BFF" && !fromDisk.CloseToTray && fromDisk.Database == legacy.Database, "Existing preferences remain");
    var state = fromDisk.Chart!.Restore(restored);
    Assert(state.Mode == (candles ? body : (CandleBody?)null) && state.Preferred == body && state.Minutes == duration, "Restore chart and previous candle style");
    Assert(restored.Channels.SequenceEqual(new[]{ Signal.Power, Signal.Heat, Signal.V12 }), "Restore ordered layers");
}
Assert(!File.Exists(settingsPath + ".tmp") && !File.ReadAllText(settingsPath).Contains("FileName"), "Local settings file only");
new ChartPreferences(["old", "GPU_C", "GPU_C", "CPU_load_pct"]).Restore(restored);
Assert(restored.Channels.SequenceEqual(new[]{ Signal.Gpu, Signal.Load }), "Unknown or duplicate sensor keys");
var fallback = new ChartPreferences(["unknown"], true, "unknown", -1).Restore(restored);
Assert(fallback == (CandleBody.Median, CandleBody.Median, 60) && restored.Channels.SequenceEqual(new[]{Signal.Heat}), "Unknown settings fallback");
foreach (var badPath in new[] { "", "   ", "bad\0path", "bad?.sqlite", "bad<path.sqlite", "bad|path.sqlite",
    "NUL.sqlite", "aux.data", "COM1.sqlite", @"C:\bad*\sensors.sqlite", @"C:\folder\", @"C:\data\bad:name.db" })
{
    File.WriteAllText(settingsPath, JsonSerializer.Serialize(legacy with { Database = badPath,
        Chart = new ChartPreferences(["CPU_load_pct"], true) }));
    var safe = Settings.Load(settingsPath);
    Assert(safe.Database == null && safe.Light && !safe.CloseToTray && safe.Chart?.Candles == true,
        "Ignore malformed database path without losing other preferences");
}
var missing = Path.Combine(temp.Root, "not created yet", "sensors.sqlite");
foreach (var path in new[] { missing, @"\\server\share\more data\sensor.sqlite", "COM10.sqlite" })
{
    Assert((legacy with { Database = path }).Save() && Settings.Load(settingsPath).Database == path,
        "Keep valid locations even before the external recorder creates its database");
}
var alias = Path.Combine(temp.Root, ".", "SENSORS.SQLITE");
Assert((legacy with { Database = alias }).Save(), "Save legacy built-in file choice");
using (var restoredStore = new SensorStore(Settings.Load(settingsPath).Database, temp.Root))
using (var selected = new SensorStore(alias, temp.Root))
using (var external = new SensorStore(missing, temp.Root))
using (var diagnostic = new SensorStore(alias, temp.Root, readOnly: true))
{
    Assert(!restoredStore.External && !selected.External && selected.Database == Path.Combine(temp.Root, "sensors.sqlite"),
        "Restore the built-in writer at startup and when switching from an external file");
    Assert(external.External && diagnostic.External, "Other folders and diagnostic connections stay read-only");
}
Console.WriteLine("OK  Saved own database, explicit source switches, diagnostics and valid missing paths");
File.WriteAllText(settingsPath, "{");
Assert(Settings.Load(settingsPath).Chart == null, "Invalid JSON fallback");
Console.WriteLine("OK  First run, legacy settings, layer order, chart modes, preferred candles, ranges and invalid files");
if (args.Contains("--native"))
{
    Assert((legacy with { Database = alias }).Save(), "Restore an explicit built-in database path");
    using var capture = new SensorStore(Settings.Load(settingsPath).Database, recordingFolder: temp.Root);
    Assert(Path.GetDirectoryName(capture.Database) == temp.Root, "Use isolated recording directory");
    var initial = capture.Poll(-1, 0, -1);
    var firstMs = initial.Frames.Single().Ms;
    Thread.Sleep(1100);
    capture.RecordOnly();
    using var reader = new SensorStore(capture.Database, temp.Root, readOnly: true);
    var paused = reader.Poll(initial.Boot, firstMs, initial.PriorBoot);
    Assert(paused.Frames.Length == 1 && paused.Frames[0].Values.Any(double.IsFinite),
        "Paused view continues recording without refreshing the dashboard");
    Thread.Sleep(1100);
    var resumed = capture.Poll(initial.Boot, firstMs, initial.PriorBoot);
    Assert(resumed.Frames.Length == 2 && resumed.Frames[0].Ms == paused.Frames[0].Ms &&
        resumed.Frames[1].Ms > paused.Frames[0].Ms, "Resume catches up without skipping or duplicating samples");
    Console.WriteLine("OK  Isolated built-in recorder, pause and resume, available channels: " +
        string.Join(", ", Samples.Keys.Where((_, i) => double.IsFinite(resumed.Frames[^1].Values[i]))));
}
sealed class PrivateStore : IDisposable
{
    public readonly string Root = Directory.CreateTempSubdirectory("StabilityChecker-Tests-").FullName;
    public void Dispose()
    {
        foreach (var file in Directory.EnumerateFiles(Root)) File.Delete(file);
        Directory.Delete(Root);
    }
}
