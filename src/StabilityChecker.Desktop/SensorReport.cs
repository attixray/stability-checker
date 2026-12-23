using System.Globalization;
using System.Text;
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

    internal static string Label(string text) => SensorFrame.Label(text);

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

    internal void Sensor(BoardInput sensor, float? value, string? label, string? key)
    {
        string reading = value?.ToString("G6", CultureInfo.InvariantCulture) ?? "unavailable";
        string destination = value == null ? "missing" : key ?? "unmapped";
        string alias = label == null ? "" : $" [{Label(label)}]";
        Note($"{sensor.SensorType} [{sensor.Index}] {Label(sensor.Name)}{alias} = {reading} -> {destination}");
    }

    internal void Note(string line) => lines.AppendLine("  " + line);
    public override string ToString()
    {
        var text = $"Stability Checker {Program.Version}{Environment.NewLine}" +
            $"LibreHardwareMonitor {typeof(Computer).Assembly.GetName().Version}{Environment.NewLine}" +
            $"Board: {Label(board.Manufacturer)} {Label(board.Model)}{Environment.NewLine}" +
            $"Profile database: {(version > 0 ? version.ToString() : "unavailable")}{Environment.NewLine}" +
            (Discovery.StartsWith("ThinkPad", StringComparison.Ordinal) ? "" : $"Super I/O chips detected: {chips}{Environment.NewLine}") +
            Discovery + Environment.NewLine + lines;
        const string truncated = "\n[truncated]";
        return text.Length <= MaximumBytes ? text : text[..(MaximumBytes - truncated.Length)] + truncated;
    }
}
