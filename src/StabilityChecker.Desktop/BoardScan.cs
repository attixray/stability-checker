using System.Text.RegularExpressions;
using LibreHardwareMonitor.Hardware;
using Microsoft.Win32;

namespace StabilityChecker.Desktop;

sealed record BoardIdentity(string Manufacturer, string Model)
{
    internal static BoardIdentity Read()
    {
        const string bios = @"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS";
        string Field(string name) => (Registry.GetValue(bios, name, "") as string ?? "").Trim();
        return new(Field("BaseBoardManufacturer"), Field("BaseBoardProduct"));
    }
}

sealed class BoardScan(BoardIdentity board, ProfileCatalog catalog)
{
    internal readonly SensorReport Report = new(board, catalog.Version);
    int chips, ready;
    internal bool Complete => chips > 0 && ready == chips;
    readonly List<Rail> rails = [];
    sealed record Rail(string Key, string Source, double Value, bool Estimated);

    internal static string? RailKey(string name) =>
        string.Concat(name.Where(c => !char.IsWhiteSpace(c))).ToUpperInvariant() switch
        {
            "+12V" or "12V" or "+12.0V" or "12.0V" => Signal.V12.Key,
            "+5V" or "5V" or "+5.0V" or "5.0V" => Signal.V5.Key,
            "+3.3V" or "3.3V" => Signal.V33.Key,
            _ => null
        };

    internal void Apply(SensorFrame frame, Dictionary<string, double> readings)
    {
        foreach (var (key, value) in frame.Values)
            if (Signal.Parse(key) != null && double.IsFinite(value)) readings.TryAdd(key, value);
        foreach (var chip in frame.Chips) Read(chip, readings);
        Finish(readings);
        foreach (string note in frame.Notes) Report.Note(note);
        Report.Discovery = frame.Discovery;
    }

    void Read(BoardChip device, Dictionary<string, double> readings)
    {
        bool superIo = device.SuperIo;
        if (superIo) chips++;
        string id = device.Identifier;
        var match = Regex.Match(id, @"\A/lpc/([a-z0-9]{1,24})/([0-9]{1,4})\z");
        string chip = superIo ? match.Groups[1].Value : "ec";
        string instance = superIo ? match.Groups[2].Value : "0";
        var profile = instance == "0" ? catalog.Find(board.Manufacturer, board.Model, chip) : null;
        Report.Chip(device.Name, id, profile, superIo);
        if (superIo && !match.Success)
        {
            Report.Note("Unrecognized hardware identifier.");
            return;
        }

        string source = $"MB_{chip}_{instance}";
        int validCount = 0;
        var expected = profile?.Labels.Keys.ToHashSet();
        foreach (var sensor in device.Sensors)
        {
            int index = sensor.Index;
            if (index is < 0 or >= 99999) continue;
            string input = sensor.SensorType switch
            {
                SensorType.Fan => $"fan{index + 1}",
                SensorType.Temperature => $"temp{index + 1}",
                SensorType.Voltage => $"in{index}",
                _ => ""
            };
            if (input.Length == 0) continue;
            expected?.Remove(input);
            string? label = profile?.Labels.GetValueOrDefault(input);
            float? value = sensor.Value is float v && float.IsFinite(v) ? v : null;
            string? key = null;
            if (value.HasValue)
            {
                validCount++;
                if (sensor.SensorType == SensorType.Voltage)
                {
                    key = Voltage(sensor, input, value.Value, label, profile, source);
                }
                else
                {
                    key = sensor.SensorType == SensorType.Fan
                        ? $"{source}_Fan_{index + 1}_RPM"
                        : $"{source}_Temp_{index + 1}_C";
                    readings.TryAdd(key, value.Value);
                }
            }
            Report.Sensor(sensor, value, label, key);
        }
        if (profile != null && expected != null)
            foreach (string input in expected)
                Report.Note($"{input} [{SensorReport.Label(profile.Labels[input])}] not exposed by library");
        if (validCount == 0) Report.Note("No active fan, voltage or temperature readings after update.");
        else if (superIo) ready++;
    }

    string? Voltage(BoardInput sensor, string input, double value, string? label, BoardProfile? profile, string source)
    {
        string? named = RailKey(sensor.Name);
        string? mapped = label == null ? null : RailKey(label);
        bool raw = sensor.Name.StartsWith("Voltage #", StringComparison.OrdinalIgnoreCase);
        string origin = $"{source}_{sensor.Index}";
        if (named != null)
        {
            if (label != null && named != mapped) return "conflicting rail labels";
            rails.Add(new(named, origin, value, false));
            return named;
        }
        if (!raw || mapped == null || profile == null || !profile.Dividers.TryGetValue(input, out double gain))
            return null;
        // LHM may itself attach divider parameters even to a generic input.
        if (sensor.Scaled)
            return "already scaled by library";
        rails.Add(new(mapped, origin, value * gain, true));
        return $"{mapped} (x{gain:G6})";
    }

    void Finish(Dictionary<string, double> readings)
    {
        // Prefer LHM's scaled channel across all chips, regardless of enumeration order.
        foreach (var group in rails.GroupBy(r => r.Key))
        {
            var chosen = group.OrderBy(r => r.Estimated).ThenBy(r => r.Source, StringComparer.Ordinal).First();
            readings.TryAdd(chosen.Key, chosen.Value);
            Report.Note($"{chosen.Key} = {chosen.Value:G6} V from {chosen.Source}");
        }
    }
}
