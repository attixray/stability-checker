using System.Text.RegularExpressions;

namespace StabilityChecker.Desktop;

// The fixed fields use a compact array. Board channels are sparse and carry
// their hardware identity through the reader, history, chart and CSV.
sealed record Signal(string Key, Metric Metric, int Index = -1)
{
    internal static readonly Signal Heat = new("CPU_Package_C", new("CPU temperature", "°C", "cpu", "#FF983F", 20, 110), 0);
    internal static readonly Signal Power = new("CPU_Package_W", new("CPU power", "W", "bolt", "#22E6F2", 0, 300), 1);
    internal static readonly Signal Gpu = new("GPU_C", new("GPU temperature", "°C", "gpu", "#FF50D5", 20, 90), 2);
    internal static readonly Signal CoreV = new("CPU_Core_V", new("CPU core", "V", "cpu", "#FFD165", .6, 1.6, 3), 3);
    internal static readonly Signal V12 = new("Rail_12V_est_V", new("+12 V", "V", "plug", "#B18AFF", 11.4, 12.6, 3), 4);
    internal static readonly Signal V5 = new("Rail_5V_est_V", new("+5 V", "V", "plug", "#A1DA57", 4.7, 5.4, 3), 5);
    internal static readonly Signal V33 = new("Rail_3V3_est_V", new("+3.3 V", "V", "plug", "#DA91FA", 3.1, 3.55, 3), 6);
    internal static readonly Signal GpuFan = new("GPU_fan_RPM", new("GPU fan", "RPM", "fan", "#80D1FF", 1600, 2600), 7);
    internal static readonly Signal Load = new("CPU_load_pct", new("CPU usage", "%", "usage", "#BEC3CB", 0, 100), 8);
    internal static readonly Signal GpuPower = new("GPU_Power_W", new("GPU power", "W", "bolt", "#BA8CFF", 0, 150));
    internal static readonly Signal Clock = new(CpuTelemetry.Clock, new("CPU clock", "GHz", "pulse", "#55DBA0", 0, 6, 2), 9);
    internal static readonly Signal[] Throttles =
    [
        new(CpuTelemetry.Thermal, new("Thermal throttling", "", "thermo", "#FF5268", 0, 1), 10),
        new(CpuTelemetry.Power, new("Power limit", "", "bolt", "#FFC44D", 0, 1), 11),
        new(CpuTelemetry.Current, new("Current limit", "", "pulse", "#B88AFF", 0, 1), 12)
    ];
    internal static readonly Signal PL1 = new(PackageRegister.PL1, new("PL1 · Sustained", "W", "bolt", "#6BB5FF", 0, 300, 3), 13);
    internal static readonly Signal PL2 = new(PackageRegister.PL2, new("PL2 · Burst", "W", "bolt", "#F8B560", 0, 300, 3), 14);
    internal static readonly Signal[] Fixed = [Heat, Power, Gpu, CoreV, V12, V5, V33, GpuFan, Load, Clock, .. Throttles, PL1, PL2];

    static readonly string[] FanColors = ["#64AEFF", "#458CEB", "#598BD9", "#6BB9FF", "#818CFF", "#76A1D0"];
    internal bool IsFan => Index < 0 && Metric.Unit == "RPM";
    internal bool IsBattery => Key.StartsWith("Battery_", StringComparison.Ordinal);
    internal bool Estimated => this == V12 || this == V5 || this == V33;
    internal static readonly Signal NoFan = Parse("MB_legacy_0_Fan_1_RPM")!;
    internal static readonly Signal Fan = Parse("MB_it8689e_0_Fan_1_RPM")!;
    internal static readonly Signal Board = Parse("MB_it8689e_0_Temp_3_C")!;

    // Accept only structured sensor keys, including the old recorder aliases.
    internal static Signal? Parse(string? key)
    {
        if (key is not { Length: > 0 and <= 80 }) return null;
        foreach (var signal in Fixed)
            if (signal.Key == key) return signal;
        if (key == GpuPower.Key) return GpuPower;
        if (key.StartsWith("Battery_", StringComparison.Ordinal)) return BatteryMonitor.Channel(key);
        if (!key.StartsWith("MB_", StringComparison.Ordinal)) return null;
        if (key.StartsWith("MB_ITE_IT8689E_", StringComparison.Ordinal))
            key = key.Replace("MB_ITE_IT8689E_", "MB_it8689e_0_").Replace("_Temperature_", "_Temp_");
        var legacy = Regex.Match(key, @"\AMB_Fan_([1-8])_RPM\z");
        if (legacy.Success) key = $"MB_legacy_0_Fan_{legacy.Groups[1].Value}_RPM";
        var match = Regex.Match(key, @"\AMB_([a-z0-9]{1,24})_(0|[1-9][0-9]{0,3})_(Fan|Temp)_([1-9][0-9]{0,4})_(RPM|C)\z");
        if (!match.Success) return null;
        bool fan = match.Groups[3].Value == "Fan";
        if (fan != (match.Groups[5].Value == "RPM")) return null;
        string chip = match.Groups[1].Value.ToUpperInvariant();
        int instance = int.Parse(match.Groups[2].Value);
        int number = int.Parse(match.Groups[4].Value);
        if (chip == "THINKPAD") chip = "ThinkPad";
        if (instance > 0) chip += $" #{instance + 1}";
        string suffix = chip == "LEGACY" ? "" : $" · {chip}";
        return fan
            ? new(key, new($"Fan {number}{suffix}", "RPM", "fan", FanColors[(number - 1 + instance) % FanColors.Length], 600, 1800))
            : new(key, new($"Temp {number}{suffix}", "°C", "thermo", "#6BD77B", 20, 110));
    }
}
