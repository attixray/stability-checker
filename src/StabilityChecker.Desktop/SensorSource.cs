using System.Text.RegularExpressions;
using LibreHardwareMonitor.Hardware;

namespace StabilityChecker.Desktop;

sealed class BoardDiscovery(long start)
{
    const int MaxRetries = 3;
    int attempts;
    long next = start + 1000;

    internal bool ShouldRetry(long now)
    {
        if (attempts == MaxRetries || now < next) return false;
        attempts++;
        next = now + 1000 * (attempts + 1);
        return true;
    }

    internal string Status(bool complete) =>
        $"Super I/O readings: {(complete ? "ready" : "missing or incomplete")}. Discovery retries: {attempts}/{MaxRetries}.";
}

sealed record BoardInput(SensorType SensorType, int Index, string Name, float? Value, bool Scaled);
sealed record BoardChip(bool SuperIo, string Name, string Identifier, BoardInput[] Sensors);

// A one-way snapshot. Only the desktop process loads user profiles and writes SQLite.
sealed class SensorFrame
{
    internal const string Pipe = "StabilityChecker.Sensors.v1";
    internal const int MaximumSize = 128 * 1024;
    public long Time { get; set; }
    public Dictionary<string, double> Values { get; set; } = [];
    public List<BoardChip> Chips { get; set; } = [];
    public List<string> Notes { get; set; } = [];
    public string Discovery { get; set; } = "";
    internal bool Complete => Chips.Any(c => c.SuperIo) && Chips.Where(c => c.SuperIo).All(c =>
        c.Sensors.Any(s => s.Value.HasValue));

    internal void Collect(IEnumerable<IHardware> devices, CpuTelemetry? telemetry = null)
    {
        var limits = new CpuTelemetry.Limits();
        Collect(devices, telemetry, limits);
        limits.Export(Values);
    }

    void Collect(IEnumerable<IHardware> devices, CpuTelemetry? telemetry, CpuTelemetry.Limits limits)
    {
        foreach (var device in devices)
        {
            try
            {
                if (device.HardwareType is HardwareType.SuperIO or HardwareType.EmbeddedController)
                {
                    bool superIo = device.HardwareType == HardwareType.SuperIO;
                    string id = device.Identifier.ToString().ToLowerInvariant();
                    var chip = new BoardChip(superIo, Label(device.Name), id, []);
                    Chips.Add(chip);
                    device.Update();
                    var inputs = device.Sensors
                        .Where(s => s.SensorType is SensorType.Fan or SensorType.Temperature or SensorType.Voltage)
                        .Select(s => new BoardInput(s.SensorType, s.Index, Label(s.Name),
                            s.Value is float v && float.IsFinite(v) ? v : null,
                            s.SensorType == SensorType.Voltage && s.Parameters is { Count: > 0 } p && p[0].Value != 0))
                        .ToArray();
                    Chips[^1] = chip with { Sensors = inputs };
                }
                else if (device.HardwareType == HardwareType.Cpu)
                {
                    device.Update();
                    foreach (var sensor in device.Sensors)
                    {
                        if (sensor.Value is not float value || !float.IsFinite(value)) continue;
                        if (sensor.SensorType == SensorType.Clock) CpuTelemetry.AddClock(Values, sensor.Name, value);
                        string? key = sensor.SensorType switch
                        {
                            SensorType.Temperature when sensor.Name == "CPU Package" || sensor.Name.Contains("Tctl") => "CPU_Package_C",
                            SensorType.Power when sensor.Name == "CPU Package" => "CPU_Package_W",
                            SensorType.Load when sensor.Name == "CPU Total" => "CPU_load_pct",
                            SensorType.Voltage when sensor.Index == 0 => "CPU_Core_V",
                            _ => null
                        };
                        if (key != null) Values.TryAdd(key, value);
                    }
                    telemetry?.Sample(device, limits);
                }
            }
            catch (Exception ex) { Notes.Add($"{device.HardwareType} read error: {ex.GetType().Name}"); }
            try { Collect(device.SubHardware, telemetry, limits); }
            catch (Exception ex) { Notes.Add($"{device.HardwareType} discovery error: {ex.GetType().Name}"); }
        }
    }

    internal static string Label(string text) => new(text.Take(90)
        .Select(c => char.IsAsciiLetterOrDigit(c) || " +-._#()/".Contains(c) ? c : '_').ToArray());

    internal static string LpcErrors(string? report)
    {
        const string none = "No LPC error details from the library.";
        if (report == null) return none;
        var errors = new List<string>();
        int offset = report.LastIndexOf("\nLpcIO", StringComparison.Ordinal);
        if (offset < 0) return none;
        foreach (string line in report[offset..].Split('\n'))
        {
            string item = line.Trim();
            if (Regex.IsMatch(item, @"\A(Chip ID: (Unknown [A-Za-z0-9 ]+ with ID )?0x[0-9a-fA-F]+( at 0x[0-9a-fA-F]+/0x[0-9a-fA-F]+)?|Chip revision: 0x[0-9a-fA-F]+|Error: (Address verification failed|Invalid (GPIO address|address|vendor ID) 0x[0-9a-fA-F]+))\z"))
                errors.Add(item);
        }
        return errors.Count == 0 ? none : string.Join(Environment.NewLine, errors);
    }
}

sealed class SensorSource : IDisposable
{
    ThinkPadReader? thinkPad;
    readonly Computer sensors = new() { IsCpuEnabled = true };
    readonly CpuTelemetry telemetry = new();
    readonly BoardDiscovery discovery = new(Environment.TickCount64);
    string? openError, lpc;

    internal void Start()
    {
        sensors.Open();
        try { thinkPad = ThinkPadReader.Detect(); }
        catch (Exception ex) { openError = ex.GetType().Name; }
        if (thinkPad == null && openError == null) OpenBoard();
    }

    void OpenBoard()
    {
        try
        {
            sensors.IsMotherboardEnabled = false;
            sensors.IsMotherboardEnabled = true;
            openError = null;
        }
        catch (Exception ex) { openError = ex.GetType().Name; }
    }

    internal SensorFrame Read()
    {
        var frame = new SensorFrame();
        frame.Collect(sensors.Hardware, telemetry);
        PackageRegister.Sample(frame.Values);
        if (openError != null) frame.Notes.Add($"Board initialization error: {openError}");
        if (thinkPad != null)
            thinkPad.Sample(frame.Values, frame.Notes.Add);
        else if (!frame.Complete)
        {
            if (lpc == null)
            {
                try
                {
                    var board = sensors.Hardware.FirstOrDefault(h => h.HardwareType == HardwareType.Motherboard);
                    lpc = SensorFrame.LpcErrors(board?.GetReport());
                }
                catch (Exception ex) { lpc = "LPC diagnostics unavailable: " + ex.GetType().Name; }
            }
            frame.Notes.Add(lpc);
            if (discovery.ShouldRetry(Environment.TickCount64))
            {
                OpenBoard();
                lpc = null;
            }
        }
        frame.Discovery = thinkPad == null ? discovery.Status(frame.Complete) : "ThinkPad embedded controller";
        frame.Time = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        return frame;
    }

    public void Dispose()
    {
        thinkPad?.Dispose();
        telemetry.Dispose();
        sensors.Close();
    }
}
