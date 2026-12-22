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
    readonly Computer computer = new() { IsGpuEnabled = true };
    readonly SystemMeters meters = new();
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

    static readonly bool UseBoardProfile = string.Equals(
        Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS", "BaseBoardProduct", "") as string,
        "B760 DS3H DDR4", StringComparison.OrdinalIgnoreCase);
    // An unavailable device only leaves a gap for its own readings. Keep
    // sampling the other devices and try the failed device again next tick.
    internal static void Collect(IEnumerable<IHardware> devices, Dictionary<string, double> d)
    {
        foreach (var hw in devices)
        {
            try { CollectDevice(hw, d); } catch (Exception) { }
            try { Collect(hw.SubHardware, d); } catch (Exception) { }
        }
    }

    static void CollectDevice(IHardware hw, Dictionary<string, double> d)
    {
        hw.Update();
        bool gpu = hw.HardwareType is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel;
        foreach (var s in hw.Sensors)
        {
            if (s.Value is not float value || !float.IsFinite(value)) continue;
            string? key = (hw.HardwareType, s.SensorType) switch
            {
                (HardwareType.Cpu, SensorType.Temperature) when s.Name == "CPU Package" || s.Name.Contains("Tctl") => "CPU_Package_C",
                (HardwareType.Cpu, SensorType.Power) when s.Name == "CPU Package" => "CPU_Package_W",
                (HardwareType.Cpu, SensorType.Load) when s.Name == "CPU Total" => "CPU_load_pct",
                (HardwareType.Cpu, SensorType.Voltage) when s.Index == 0 => "CPU_Core_V",
                (_, SensorType.Temperature) when gpu && s.Index == 0 => "GPU_C",
                (_, SensorType.Fan) when gpu && s.Index == 0 => "GPU_fan_RPM",
                (HardwareType.SuperIO, SensorType.Fan) when s.Index is 0 or 4 => Samples.Keys[s.Index == 0 ? (int)Signal.Fan : (int)Signal.Fan2],
                (HardwareType.SuperIO, SensorType.Temperature) when s.Index == 2 => Samples.Keys[(int)Signal.Board],
                (HardwareType.SuperIO, SensorType.Voltage) when s.Name == "+12V" => "Rail_12V_est_V",
                (HardwareType.SuperIO, SensorType.Voltage) when s.Name == "+5V" => "Rail_5V_est_V",
                (HardwareType.SuperIO, SensorType.Voltage) when s.Name == "+3.3V" => "Rail_3V3_est_V",
                _ => null
            };
            if (key != null) d.TryAdd(key, value);
            // Only raw channels on this exact board/chip pair use the estimated
            // divider ratios. Never scale an already labelled voltage twice.
            if (UseBoardProfile && hw.HardwareType == HardwareType.SuperIO && hw.Name.Contains("IT8689E")
                && s.SensorType == SensorType.Voltage && s.Name.StartsWith("Voltage #", StringComparison.Ordinal))
            {
                switch (s.Index)
                {
                    case 1: d.TryAdd("Rail_3V3_est_V", value * 1.65); break;
                    case 2: d.TryAdd("Rail_12V_est_V", value * 6); break;
                    case 3: d.TryAdd("Rail_5V_est_V", value * 2.5); break;
                }
            }
        }
    }
    public void Tick()
    {
        Dictionary<string, double> d = [];
        meters.Read(d);
        if (hardware) Collect(computer.Hardware, d);
        Advanced.Read(d);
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
