using Microsoft.Data.Sqlite;
using Microsoft.Win32;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace StabilityChecker.Desktop;

// Serialize stable recorder keys in paint order. Unknown or removed sensors
// can be skipped without discarding other preferences from a previous version.
sealed record ChartPreferences(string[]? Channels = null, bool Candles = false,
    string Body = nameof(CandleBody.Median), int Minutes = 60)
{
    // Painter's order. CPU temperature is drawn last and listed first.
    internal static ChartPreferences FirstRun => new(
        ["CPU_Package_W", "CPU_load_pct", "CPU_Package_C"], Minutes: 5);

    internal static ChartPreferences Capture(SeriesSelection selection, bool candles, CandleBody body, int minutes) =>
        new(selection.Channels.Select(signal => signal.Key).ToArray(), candles, body.ToString(), minutes);

    internal (CandleBody? Mode, CandleBody Preferred, int Minutes) Restore(SeriesSelection selection)
    {
        var signals = new List<Signal>();
        foreach (var key in Channels ?? [])
        {
            if (Signal.Parse(key) is { } signal && !signals.Contains(signal)) signals.Add(signal);
        }
        selection.Single = signals.FirstOrDefault(Signal.Heat);
        foreach (var signal in signals.Skip(1)) selection.Toggle(signal);
        var body = Body switch
        {
            nameof(CandleBody.Average) => CandleBody.Average,
            nameof(CandleBody.Last) => CandleBody.Last,
            _ => CandleBody.Median
        };
        return (Candles ? body : null, body, Minutes is 5 or 15 or 60 ? Minutes : 60);
    }
}

sealed record Settings(bool Light = false, string Accent = "#FF983F", bool CloseToTray = true,
    string? Database = null, ChartPreferences? Chart = null, LimitPlan? SavedLimits = null)
{
    public bool SensorOfferSeen { get; init; }
    public int HiddenThrottleMask { get; init; }
    // 1.0.13 stored the pair as a startup action. Import only the target values.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LimitPlan? StartupLimits { get; init; }

    internal static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StabilityChecker.Data");
    static readonly string DefaultFile = Path.Combine(Folder, "settings.json");
    internal string FileName { get; init; } = DefaultFile;

    public static Settings Load(string? file = null)
    {
        file ??= DefaultFile;
        try
        {
            var s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(file));
            if (s != null && s.Accent is "#FF983F" or "#70B7FF" or "#53DBB0" or "#BB9BFF" or "#FB869A")
            {
                var limits = s.SavedLimits ?? s.StartupLimits;
                return s with
                {
                    FileName = file, Database = ValidDatabase(s.Database),
                    SavedLimits = limits is { Valid: true } ? limits : null, StartupLimits = null
                };
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return new() { FileName = file };
    }

    // A malformed path must not prevent startup or reset unrelated preferences.
    // Keep valid paths even if the recorder has not created its file yet.
    static string? ValidDatabase(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            var full = Path.GetFullPath(path);
            if (Path.EndsInDirectorySeparator(full) || full.Length <= Path.GetPathRoot(full)!.Length) return null;
            // GetFullPath normalizes relative segments but accepts wildcards and
            // reserved Windows devices, even with a file extension.
            var parts = full.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) ? full[8..]
                : full.StartsWith(@"\\", StringComparison.Ordinal) && !full.StartsWith(@"\\?\", StringComparison.Ordinal)
                ? full[2..] : full[Path.GetPathRoot(full)!.Length..];
            var invalid = Path.GetInvalidFileNameChars();
            foreach (var name in parts.Split(Path.DirectorySeparatorChar))
            {
                if (name.Length is 0 or > 255 || name.IndexOfAny(invalid) >= 0 ||
                    name.EndsWith('.') || name.EndsWith(' ')) return null;
                string stem = name.Split('.', 2)[0].TrimEnd().ToUpperInvariant();
                if (stem is "CON" or "NUL" or "PRN" or "AUX" or "CONIN$" or "CONOUT$" ||
                    (stem.Length == 4 && (stem[..3] is "COM" or "LPT") && "123456789¹²³".Contains(stem[3])))
                    return null;
            }
            return path;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }

    public bool Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FileName)!);
            string tmp = FileName + ".tmp";
            // Replace the previous file only after the new JSON is flushed.
            using (var stream = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, this);
                stream.Flush(flushToDisk: true);
            }
            File.Move(tmp, FileName, true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    public static string? Discover()
    {
        // Inspect only the path of the known user shortcut. Do not execute it.
        string startup = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
        foreach (var name in new[] { "Stability Checker.lnk", "Szenzornaplo-60perc.lnk" })
        {
            string link = Path.Combine(startup, name);
            if (!File.Exists(link)) continue;
            try
            {
                dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true)!)!;
                dynamic shortcut = shell.CreateShortcut(link);
                string folder = shortcut.WorkingDirectory;
                string args = shortcut.Arguments;
                if (!Path.IsPathFullyQualified(folder) || !args.Contains("naplo.py", StringComparison.OrdinalIgnoreCase)) continue;
                var found = ValidDatabase(Path.Combine(folder, "meres.sqlite"));
                if (found != null) return found;
            }
            catch (System.Runtime.InteropServices.COMException) { continue; }
        }
        return null;
    }
}
sealed record Batch(long Boot, Reading[] Frames, bool Reset, long PriorBoot, Reading[]? Before,
    long Earliest, Reading[][]? Older);
// Both Poll and RecordOnly run under the store lock. Extra UI refreshes
// must not consume extra recording space. Allow small timer jitter
// without drifting or trying to backfill a pause.
sealed class RecordingCadence
{
    long next;
    internal void RecordIfDue(long now, Action write)
    {
        if (now < next) return;
        write();
        next = Math.Max(next + 1000, now + 960);
    }
}

sealed class SensorStore : IDisposable
{
    internal string Database { get; }
    internal bool External { get; }
    internal string SourceName => External ? "Background recorder" : "Built-in recorder";
    readonly object gate = new();
    readonly RecordingCadence cadence = new();
    NativeRecorder? recorder;
    bool closed;
    public SensorStore(string? database, string? recordingFolder = null, bool readOnly = false)
    {
        var local = Path.GetFullPath(Path.Combine(recordingFolder ?? Settings.Folder, "sensors.sqlite"));
        var selected = database == null ? local : Path.GetFullPath(database);
        // A saved selection can point back to our own file. Only that exact
        // location may start a writer. Diagnostics always stay read-only.
        External = readOnly || !string.Equals(selected, local, StringComparison.OrdinalIgnoreCase);
        Database = External ? selected : local;
    }

    internal static SqliteConnection Open(string db, bool readOnly)
    {
        var b = new SqliteConnectionStringBuilder { DataSource = db, Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate, DefaultTimeout = 1, Pooling = false };
        var c = new SqliteConnection(b.ToString());
        try
        {
            c.Open();
            using var q = c.CreateCommand();
            q.CommandText = readOnly ? "PRAGMA query_only=ON; PRAGMA trusted_schema=OFF;" : "PRAGMA trusted_schema=OFF; PRAGMA journal_mode=WAL; PRAGMA synchronous=FULL; PRAGMA wal_autocheckpoint=128;";
            q.ExecuteNonQuery(); return c;
        }
        catch { c.Dispose(); throw; }
    }
    // Pausing the dashboard stops reads, not collection.
    internal void RecordOnly()
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(closed, this);
            if (!External) Record();
        }
    }

    void Record()
    {
        recorder ??= new NativeRecorder(Database);
        cadence.RecordIfDue(Environment.TickCount64, recorder.Tick);
    }

    // The global oldest timestamp also invalidates cached history after eviction.
    public Batch Poll(long boot, long last, long prior)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(closed, this);
            if (!External) Record();
            if (!File.Exists(Database)) throw new FileNotFoundException("Waiting for the recorder database.");
            using var db = Open(Database, true);
            using var tx = db.BeginTransaction(deferred: true);
            using var cmd = db.CreateCommand(); cmd.Transaction = tx;
            cmd.CommandText = "SELECT which,boot FROM boots WHERE which IN ('current','previous') LIMIT 2";
            long b = -1, p = -1;
            using (var rows = cmd.ExecuteReader())
            {
                while (rows.Read())
                {
                    if (rows.GetString(0) == "current") b = rows.GetInt64(1);
                    else p = rows.GetInt64(1);
                }
            }
            if (b < 0) throw new InvalidDataException("No current boot recorded.");
            bool reset = b != boot;
            var tail = Latest(db, tx, b);
            if (last > tail) reset = true;
            cmd.CommandText = "SELECT MIN(t) FROM samples";
            long earliest = cmd.ExecuteScalar() is long t ? t : 0;
            var frames = tail <= last && !reset ? [] : Read(db, tx, b, reset ? 0 : last);
            Reading[]? before = p == prior && !reset ? null : p < 0 ? [] : Read(db, tx, p, 0);
            Reading[][]? older = null;
            if (reset || p != prior)
            {
                older = Read(db, tx, b, 0, p).GroupBy(row => row.BootId)
                    .Select(group => group.ToArray()).OrderBy(group => group[^1].Ms).ToArray();
            }
            tx.Commit();
            return new(b, frames, reset, p, before, earliest, older);
        }
    }
    static long Latest(SqliteConnection db, SqliteTransaction tx, long boot)
    {
        using var q = db.CreateCommand(); q.Transaction = tx;
        q.CommandText = "SELECT MAX(t) FROM samples WHERE boot=$boot";
        q.Parameters.AddWithValue("$boot", boot);
        return q.ExecuteScalar() is long t ? t : 0;
    }

    static Reading[] Read(SqliteConnection db, SqliteTransaction tx, long boot, long after, long? excludePrior = null)
    {
        using var q = db.CreateCommand(); q.Transaction = tx;
        string scope = excludePrior.HasValue ? "boot NOT IN ($id,$prior)" : "boot=$id";
        q.CommandText = $"SELECT t,stamp,data,boot FROM samples WHERE {scope} AND t>$t ORDER BY t";
        if (excludePrior.HasValue) q.Parameters.AddWithValue("$prior", excludePrior.Value);
        q.Parameters.AddWithValue("$id", boot); q.Parameters.AddWithValue("$t", after);
        var readings = new List<Reading>();
        var channels = new Dictionary<string, Signal?>(StringComparer.Ordinal);
        using var cursor = q.ExecuteReader();
        while (cursor.Read())
        {
            long ms = cursor.GetInt64(0);
            if (!DateTimeOffset.TryParse(cursor.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var stamp))
                stamp = DateTimeOffset.FromUnixTimeMilliseconds(ms).ToLocalTime();
            var values = Enumerable.Repeat(double.NaN, Samples.Keys.Length).ToArray();
            Dictionary<Signal, double>? board = null;
            long wakeResult = 0;
            try
            {
                using var json = JsonDocument.Parse(cursor.GetString(2));
                if (json.RootElement.ValueKind == JsonValueKind.Object)
                    foreach (var field in json.RootElement.EnumerateObject())
                    {
                        if (field.Value.ValueKind != JsonValueKind.Number || !field.Value.TryGetDouble(out double n) || !double.IsFinite(n))
                            continue;
                        string key = field.Name;
                        if (key == PackageRegister.WakeKey)
                        {
                            if (n > 0 && n < 100_000_000_000_000 && n == Math.Truncate(n) &&
                                n % 10 is >= 1 and <= 4 && ms - (long)n / 10 is >= -1000 and < 35000)
                                wakeResult = (long)n;
                            continue;
                        }
                        if (!channels.TryGetValue(key, out var signal))
                        {
                            signal = Signal.Parse(key);
                            if (channels.Count < 4096) channels.Add(key, signal);
                        }
                        if (signal == null) continue;
                        if (signal.Metric.Unit.Length == 0 && n is not (0 or 1)) continue;
                        if (signal.Index >= 0) values[signal.Index] = n;
                        else (board ??= [])[signal] = n;
                    }
            }
            catch (JsonException) { /* keep a visible gap at this timestamp */ }
            readings.Add(new(ms, stamp, values, BootId: cursor.GetInt64(3), BoardValues: board, WakeResult: wakeResult));
        }
        return readings.ToArray();
    }
    public void Dispose()
    {
        lock (gate) { closed = true; recorder?.Dispose(); }
    }
}
