using System.Globalization;
using System.Text.RegularExpressions;

namespace StabilityChecker.Desktop;

// Parse only sensor labels and constant voltage dividers. No expressions,
// commands or fan controls from sensors.d are executed.
sealed record BoardProfile
{
    internal readonly Dictionary<string, string> Labels = [];
    internal readonly Dictionary<string, double> Dividers = [];
    internal string Sivs { get; init; } = "";

    internal static BoardProfile Consensus(List<BoardProfile> choices)
    {
        var result = new BoardProfile { Sivs = string.Join(", ", choices.Select(c => c.Sivs).Distinct()) };
        foreach (var (input, label) in choices[0].Labels)
        {
            if (choices.Any(c => c.Labels.GetValueOrDefault(input) != label)) continue;
            result.Labels[input] = label;
            if (choices[0].Dividers.TryGetValue(input, out var gain) &&
                choices.All(c => c.Dividers.GetValueOrDefault(input) == gain))
                result.Dividers[input] = gain;
        }
        return result;
    }
}

sealed record AdditionalProfile(string Vendor, string Model, string Chip,
    Dictionary<string, string> Labels, Dictionary<string, double> Dividers);

sealed class ProfileCatalog
{
    readonly Dictionary<(string Vendor, string Model, string Chip), BoardProfile> profiles = [];
    internal int Version { get; }
    internal int ModelCount => profiles.Keys.Select(k => k.Model).Distinct().Count();

    internal ProfileCatalog(int version, AdditionalProfile[]? additional = null, params string[] files)
    {
        Version = version;
        var entries = new Dictionary<(string Model, string Chip), List<BoardProfile>>();
        foreach (string file in files)
        {
            foreach (var block in file.Replace("\r\n", "\n").Split("\n\n", StringSplitOptions.RemoveEmptyEntries))
            {
                var names = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
                List<string>? models = null;
                string? chips = null;
                var profile = new BoardProfile();
                foreach (string line in block.Split('\n'))
                {
                    if (line.StartsWith("# SIV 0x", StringComparison.Ordinal))
                        names[line[8..].Trim()] = models = [];
                    else if (line.StartsWith("#   ", StringComparison.Ordinal) && models != null && !line.Contains("Names not currently known"))
                        models.Add(line[4..].Trim().ToUpperInvariant());
                    else if (line.StartsWith("chip ", StringComparison.Ordinal))
                        chips = line;
                    else if (line.StartsWith("    label ", StringComparison.Ordinal))
                    {
                        var parts = line.Split('"');
                        if (parts.Length != 3 || parts[1].Length > 64) continue;
                        string input = parts[0][10..].Trim();
                        if (!input.StartsWith("pwm", StringComparison.Ordinal)) profile.Labels[input] = parts[1];
                    }
                    else if (line.StartsWith("    compute ", StringComparison.Ordinal))
                    {
                        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                        if (parts is ["compute", var input, "@", "*", var factor, "@", "/", var inverse] &&
                            factor == inverse + "," && double.TryParse(inverse, NumberStyles.AllowDecimalPoint,
                                CultureInfo.InvariantCulture, out double gain) && gain is > 0 and <= 20)
                            profile.Dividers[input] = gain;
                    }
                }
                if (chips == null) continue;
                foreach (Match match in Regex.Matches(chips, @"(it[0-9]+)_([0-9a-f]{8})-\*"))
                {
                    string siv = match.Groups[2].Value;
                    if (!names.TryGetValue(siv, out var boards)) continue;
                    var mapping = profile with { Sivs = siv };
                    foreach (string model in boards)
                    {
                        var key = (model, match.Groups[1].Value + "e");
                        if (!entries.TryGetValue(key, out var list)) entries[key] = list = [];
                        list.Add(mapping);
                    }
                }
            }
        }
        foreach (var (key, choices) in entries)
            profiles[("GIGABYTE", key.Model, key.Chip)] = BoardProfile.Consensus(choices);
        foreach (var item in additional ?? [])
        {
            if (item is not { Vendor: "ASUS" or "BIOSTAR", Model.Length: > 0, Chip.Length: > 0, Labels: not null, Dividers: not null })
                throw new InvalidDataException("Invalid board profile.");
            var profile = new BoardProfile();
            foreach (var (input, label) in item.Labels)
            {
                if (string.IsNullOrEmpty(label) || label.Length > 64) throw new InvalidDataException("Invalid label.");
                profile.Labels[input] = label;
            }
            foreach (var (input, gain) in item.Dividers)
            {
                if (gain is <= 0 or > 20 || !profile.Labels.ContainsKey(input))
                    throw new InvalidDataException("Invalid voltage divider.");
                profile.Dividers[input] = gain;
            }
            if (!profiles.TryAdd((item.Vendor, item.Model, item.Chip), profile))
                throw new InvalidDataException("Duplicate board profile.");
        }
    }

    internal BoardProfile? Find(string manufacturer, string model, string chip)
    {
        string vendor = manufacturer.Trim().ToUpperInvariant() switch
        {
            "GIGABYTE TECHNOLOGY CO., LTD." => "GIGABYTE",
            "ASUSTEK COMPUTER INC." => "ASUS",
            "BIOSTAR GROUP" => "BIOSTAR",
            var name => name
        };
        return profiles.GetValueOrDefault((vendor, model.Trim().ToUpperInvariant(), chip.ToLowerInvariant()));
    }
}
