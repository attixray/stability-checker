using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using LibreHardwareMonitor.Hardware;

namespace StabilityChecker.Desktop;

// The full motherboard report includes SMBIOS serials. Only allowlisted
// controller discovery messages may leave the elevated process.
sealed class SensorReport(BoardIdentity board, int version)
{
    internal const int MaximumBytes = 32768;
    readonly StringBuilder lines = new();
    int chips;
    internal string Discovery { get; set; } = "";

    internal static string Label(string text) => new(text.Take(90)
        .Select(c => char.IsAsciiLetterOrDigit(c) || " +-._#()/".Contains(c) ? c : '_').ToArray());

    internal void Chip(string name, string identifier, BoardProfile? profile, bool superIo)
    {
        if (superIo) chips++;
        string mapping = profile switch
        {
            null => "library only",
            { Sivs: "" } => "board profile",
            _ => "catalog SIV " + profile.Sivs
        };
        lines.AppendLine($"{Label(name)} {Label(identifier)} ({mapping})");
    }

    internal void Sensor(ISensor sensor, float? value, string? label, string? key)
    {
        string reading = value?.ToString("G6", CultureInfo.InvariantCulture) ?? "unavailable";
        string destination = value == null ? "missing" : key ?? "unmapped";
        string alias = label == null ? "" : $" [{Label(label)}]";
        Note($"{sensor.SensorType} [{sensor.Index}] {Label(sensor.Name)}{alias} = {reading} -> {destination}");
    }

    internal void Note(string line) => lines.AppendLine("  " + line);
    internal void Failed(HardwareType type, Exception error) => Note($"{type} read error: {error.GetType().Name}");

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

    public override string ToString()
    {
        var text = $"Stability Checker {Program.Version}{Environment.NewLine}" +
            $"LibreHardwareMonitor {typeof(Computer).Assembly.GetName().Version}{Environment.NewLine}" +
            $"Board: {Label(board.Manufacturer)} {Label(board.Model)}{Environment.NewLine}" +
            $"Profile database: {(version > 0 ? version.ToString() : "unavailable")}{Environment.NewLine}" +
            $"Super I/O chips detected: {chips}{Environment.NewLine}{Discovery}{Environment.NewLine}" + lines;
        const string truncated = "\n[truncated]";
        return text.Length <= MaximumBytes ? text : text[..(MaximumBytes - truncated.Length)] + truncated;
    }
}
