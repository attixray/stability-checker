using System.Runtime.InteropServices;
using System.Text.Json;
using LibreHardwareMonitor.Hardware;
using Microsoft.Data.Sqlite;
using Microsoft.Win32;

namespace StabilityChecker.Desktop;

// Fallback for machines without the existing external recorder. It runs only
// while Stability Checker is open or in the tray, never installs a driver.
sealed class NativeRecorder : IDisposable
{
    readonly SqliteConnection db;
    readonly long boot;
    readonly RecordingBudget budget;
    readonly Computer computer = new() { IsCpuEnabled = true, IsGpuEnabled = true };
    readonly SystemMeters meters = new();
    readonly BatteryMonitor battery = new();
    readonly SensorConnection connection = new();
    long nextLimitProbe;
    bool hardware;
    public NativeRecorder(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        boot = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management\PrefetchParameters",
            "BootId", null) is int id ? (uint)id : throw new InvalidOperationException("Windows boot identifier unavailable.");
        db = SensorStore.Open(path, false);
        budget = new RecordingBudget(db, path);
        try
        {
            using var q = db.CreateCommand();
            q.CommandText = """
              CREATE TABLE IF NOT EXISTS samples(t INTEGER PRIMARY KEY,boot INTEGER NOT NULL,stamp TEXT NOT NULL,data TEXT NOT NULL);
              CREATE TABLE IF NOT EXISTS boots(which TEXT PRIMARY KEY,boot INTEGER NOT NULL);
              """;
            q.ExecuteNonQuery();
            try { computer.Open(); hardware = true; } catch { hardware = false; }
        }
        catch { Dispose(); throw; }
    }

    void ReadGraphics(Dictionary<string, double> readings)
    {
        var devices = new List<string>();
        foreach (var device in computer.Hardware)
        {
            if (device.HardwareType is not (HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel))
                continue;
            try
            {
                device.Update();
                CollectGpu(device.Sensors, readings);
                bool hasTemp = device.Sensors.Any(s => s.SensorType == SensorType.Temperature && s.Index == 0 &&
                    s.Value is float t && float.IsFinite(t));
                devices.Add(SensorFrame.Label(device.Name) + (hasTemp ? " (temperature available)" : " (no temperature from driver)"));
            }
            catch (Exception ex) { devices.Add("GPU read failed: " + ex.GetType().Name); }
        }
        Advanced.Graphics = devices.Count == 0 ? "No GPU detected by the library." : string.Join(", ", devices);
    }

    internal static void CollectGpu(IEnumerable<ISensor> sensors, Dictionary<string, double> readings)
    {
        double? fallbackPower = null;
        foreach (var sensor in sensors)
        {
            if (sensor.Value is not float value || !float.IsFinite(value)) continue;
            switch (sensor.SensorType)
            {
                case SensorType.Temperature when sensor.Index == 0: readings.TryAdd(Signal.Gpu.Key, value); break;
                case SensorType.Fan when sensor.Index == 0: readings.TryAdd(Signal.GpuFan.Key, value); break;
                case SensorType.Power when sensor.Name is "GPU Package" or "GPU Total":
                    readings.TryAdd(Signal.GpuPower.Key, value);
                    break;
                case SensorType.Power when sensor.Name is "GPU Power" or "GPU Board Power":
                    fallbackPower ??= value;
                    break;
            }
        }
        if (fallbackPower.HasValue) readings.TryAdd(Signal.GpuPower.Key, fallbackPower.Value);
    }

    // The power service can also be installed alone, or with an older
    // sensor service. Bound the fallback so a busy service cannot stall logging.
    void ReadLimits(Dictionary<string, double> values)
    {
        PackageRegister.AddWakeResult(values);
        if (values.ContainsKey(PackageRegister.PL1) || values.ContainsKey(PackageRegister.PL2) ||
            Environment.TickCount64 < nextLimitProbe) return;
        try
        {
            nextLimitProbe = Environment.TickCount64 + 5000;
            if (!CpuRange.Current.Supported) return;
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\StabilityCheckerPower");
            if (key == null) return;
            var reply = PowerClient.SendAsync(new(LimitAction.Read), 180).GetAwaiter().GetResult();
            if (reply.Code < 0) return;
            PackageRegister.Record(values, reply.Units, reply.Limits);
            nextLimitProbe = 0;
        }
        catch (Exception) { /* A missing read must not turn into the saved targets. */ }
    }

    public void Tick()
    {
        Dictionary<string, double> d = [];
        meters.Read(d);
        if (hardware)
        {
            try { battery.Read(computer, d); }
            catch (Exception) { /* Keep recording if the battery driver is unavailable. */ }
            ReadGraphics(d);
        }
        connection.Read(d);
        Advanced.Read(d);
        ReadLimits(d);
        var now = DateTimeOffset.Now;
        string json = JsonSerializer.Serialize(d);
        budget.Write(() => Insert(now, json));
    }

    void Insert(DateTimeOffset now, string json)
    {
        using var tx = db.BeginTransaction();
        using var q = db.CreateCommand(); q.Transaction = tx;
        q.CommandText = """
            INSERT OR REPLACE INTO boots(which,boot) SELECT 'previous',boot FROM boots
              WHERE which='current' AND boot<>$boot AND EXISTS(SELECT 1 FROM samples s WHERE s.boot=boots.boot);
            INSERT OR REPLACE INTO boots VALUES('current',$boot);
            INSERT OR REPLACE INTO samples VALUES($ms,$boot,$stamp,$data);
            """;
        q.Parameters.AddWithValue("$boot", boot);
        q.Parameters.AddWithValue("$ms", now.ToUnixTimeMilliseconds());
        q.Parameters.AddWithValue("$stamp", now.ToString("o"));
        q.Parameters.AddWithValue("$data", json);
        q.ExecuteNonQuery(); tx.Commit();
    }
    public void Dispose()
    {
        connection.Dispose();
        db.Dispose(); meters.Dispose();
        if (hardware) try { computer.Close(); } catch { }
    }
}

// System PDH reads work without admin rights, even on many machines where
// CPU temperature and board voltages require additional driver permissions.
sealed class SystemMeters : IDisposable
{
    [StructLayout(LayoutKind.Sequential)] struct Reading { public uint Status; public double Value; }
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern uint PdhOpenQueryW(string? path, nint context, out nint query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern uint PdhAddEnglishCounterW(nint query, string path, nint userdata, out nint counter);
    [DllImport("pdh.dll")] static extern uint PdhCollectQueryData(nint query);
    [DllImport("pdh.dll")] static extern uint PdhGetFormattedCounterValue(nint counter, uint format, nint type, out Reading reading);
    [DllImport("pdh.dll")] static extern uint PdhCloseQuery(nint query);
    readonly nint query, load, power;
    public SystemMeters()
    {
        if (PdhOpenQueryW(null, 0, out query) != 0) return;
        PdhAddEnglishCounterW(query, @"\Processor Information(_Total)\% Processor Time", 0, out load);
        PdhAddEnglishCounterW(query, @"\Energy Meter(RAPL_Package0_PKG)\Power", 0, out power);
        PdhCollectQueryData(query);
    }
    public void Read(Dictionary<string, double> d)
    {
        if (query == 0 || PdhCollectQueryData(query) != 0) return;
        if (load != 0 && PdhGetFormattedCounterValue(load, 0x8200, 0, out var a) == 0 && a.Status <= 1 && double.IsFinite(a.Value) && a.Value >= 0)
            d["CPU_load_pct"] = Math.Min(100, a.Value);
        if (power != 0 && PdhGetFormattedCounterValue(power, 0x8200, 0, out var b) == 0 && b.Status <= 1 && b.Value >= 0 && b.Value < 1000000)
            d["CPU_Package_W"] = b.Value / 1000;
    }
    public void Dispose() { if (query != 0) PdhCloseQuery(query); }
}
