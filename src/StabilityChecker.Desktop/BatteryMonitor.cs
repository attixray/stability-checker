using System.Runtime.InteropServices;
using LibreHardwareMonitor.Hardware;

namespace StabilityChecker.Desktop;

// Power status is available without the elevated reader. Windows numbers
// the system packs in enumeration order, including removable second packs.
sealed class BatteryMonitor
{
    [StructLayout(LayoutKind.Sequential)]
    struct PowerStatus
    {
        public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
        public uint BatteryLifeTime, BatteryFullLifeTime;
    }
    [DllImport("kernel32.dll")]
    static extern bool GetSystemPowerStatus(out PowerStatus status);

    long nextDiscovery;

    internal void Read(Computer computer, Dictionary<string, double> data)
    {
        if (!GetSystemPowerStatus(out var status)) return;
        bool absent = status.BatteryFlag != 255 && (status.BatteryFlag & 128) != 0;
        if (absent)
        {
            if (computer.IsBatteryEnabled) computer.IsBatteryEnabled = false;
            nextDiscovery = 0;
            return;
        }
        if (status.ACLineStatus <= 1 && (status.BatteryFlag != 255 || status.BatteryLifePercent <= 100))
            data["Battery_AC"] = status.ACLineStatus;
        if (status.BatteryLifePercent <= 100) data["Battery_Level_pct"] = status.BatteryLifePercent;
        if (Environment.TickCount64 >= nextDiscovery)
        {
            nextDiscovery = Environment.TickCount64 + 30000;
            computer.IsBatteryEnabled = false;
            computer.IsBatteryEnabled = true;
        }
        int pack = 0;
        foreach (var device in computer.Hardware.Where(h => h.HardwareType == HardwareType.Battery))
        {
            pack++;
            try
            {
                device.Update();
                Collect(device.Sensors, pack, data);
            }
            catch (Exception) { nextDiscovery = 0; }
        }
    }

    internal static void Collect(IEnumerable<ISensor> sensors, int pack, Dictionary<string, double> readings)
    {
        foreach (var sensor in sensors)
        {
            if (sensor.Value is not float value || !float.IsFinite(value)) continue;
            string? suffix = (sensor.SensorType, sensor.Index) switch
            {
                (SensorType.Level, 0) when value >= 0 => "Charge_pct",
                (SensorType.Level, 1) when value <= 100 => "Wear_pct",
                (SensorType.Voltage, 0) when value is > 0 and < 100 => "Voltage_V",
                (SensorType.Power, 0) when sensor.Name is "Charge Rate" or "Discharge Rate" || value == 0 => "Power_W",
                (SensorType.Temperature, 0) when value is >= -50 and <= 120 => "Temp_C",
                _ => null
            };
            if (suffix == null) continue;
            double n = sensor.SensorType switch
            {
                SensorType.Level => Math.Clamp(value, 0, 100),
                SensorType.Power when sensor.Name == "Discharge Rate" => -Math.Abs(value),
                _ => value
            };
            readings[$"Battery_{pack}_{suffix}"] = n;
        }
    }

    internal static Signal? Channel(string key)
    {
        if (key == "Battery_AC") return new(key, new("AC power", "", "plug", "#64AEFF", 0, 1));
        if (key == "Battery_Level_pct") return new(key, new("Total charge", "%", "bolt", "#50DAB0", 0, 100));
        string[] fields = key.Split('_', 3);
        if (fields.Length != 3 || !int.TryParse(fields[1], out int pack) || pack < 1 || pack > 99 || pack.ToString() != fields[1])
            return null;
        string label = $"Battery {pack}";
        Metric? metric = fields[2] switch
        {
            "Charge_pct" => new(label + " charge", "%", "bolt", "#50DAB0", 0, 100, 1),
            "Wear_pct" => new(label + " wear", "%", "usage", "#EB9B62", 0, 100, 1),
            "Power_W" => new(label + " power", "W", "bolt", "#22E6F2", -30, 30, 2),
            "Voltage_V" => new(label + " voltage", "V", "plug", "#B18AFF", 0, 20, 3),
            "Temp_C" => new(label + " temp", "°C", "thermo", "#FF983F", 10, 70, 1),
            _ => null
        };
        return metric == null ? null : new(key, metric);
    }
}
