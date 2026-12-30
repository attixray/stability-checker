using System.Reflection;
using System.Text.Json;
using LibreHardwareMonitor.Hardware;
using StabilityChecker.Desktop;

static class SensorChecks
{
    internal static void Run(string root)
    {
        static void Capture(IHardware[] devices, Dictionary<string, double> result, BoardScan scan)
        {
            var frame = new SensorFrame();
            frame.Collect(devices);
            byte[] wire = JsonSerializer.SerializeToUtf8Bytes(frame);
            scan.Apply(JsonSerializer.Deserialize<SensorFrame>(wire)!, result);
        }
        const string b660m = "B660M DS3H DDR4";
        const string b760 = "B760 DS3H DDR4";
        const string vendor = "Gigabyte Technology Co., Ltd.";
        const string v12 = "Rail_12V_est_V", v5 = "Rail_5V_est_V", v33 = "Rail_3V3_est_V";
        static void Assert(bool passed, string name) { if (!passed) throw new InvalidOperationException(name); }

        CheckCpuTelemetry();

        static void CheckCpuTelemetry()
        {
            var readings = new Dictionary<string, double>();
            foreach (var (name, value) in new (string, double)[] {
                ("CPU Core #1", 4100), ("P-Core #2", 5200), ("E-Core #7", 3900), ("Core #4", 4300),
                ("P-Core #3", double.PositiveInfinity), ("Bus Speed", 9999), ("Core #4 (Effective)", 9000) })
                CpuTelemetry.AddClock(readings, name, value);
            Assert(readings[CpuTelemetry.Clock] == 5.2 && Samples.Cards[^1] == Signal.Clock, "Highest core clock in GHz");
            const uint tm = 1u << 22, features = 0x91, valid = 1u << 31;
            var limits = new CpuTelemetry.Limits();
            limits.Export(readings);
            Assert(readings.Count == 1, "Unsupported CPUs have no throttle flags");
            limits.Add(tm, features, valid | 0x2802);
            limits.Export(readings);
            Assert(Signal.Throttles.All(s => readings[s.Key] == 0), "Sticky logs are not live limit flags");
            limits.Add(tm, features, valid | 1);
            limits.Add(tm, features, valid | 0x1400);
            limits.Export(readings);
            Assert(Signal.Throttles.All(s => readings[s.Key] == 1), "Simultaneous limits across cores");
            limits = new CpuTelemetry.Limits();
            readings.Clear();
            limits.Add(tm, 1, valid | 0x1401);
            limits.Export(readings);
            Assert(readings.Count == 1 && readings[CpuTelemetry.Thermal] == 1, "CPUID feature gates");
            limits = new CpuTelemetry.Limits();
            readings.Clear();
            limits.Add(tm, features, 0);
            limits.Add(tm, features, valid | 0x400);
            limits.Export(readings);
            Assert(readings.Count == 1 && readings[CpuTelemetry.Power] == 1, "Partial reads only prove active flags");
            Console.WriteLine("OK  Core clocks, per-core limit status, unsupported and invalid MSR samples");
        }

        var folder = Path.Combine(AppContext.BaseDirectory, "Profiles");
        var cache = Path.Combine(root, "catalog-test.json");
        var catalog = ProfileFiles.Load(folder, cache);
        Assert(catalog.Version >= 1 && catalog.ModelCount >= 761, $"Offline catalog ({catalog.ModelCount} models)");
        Assert(catalog.Find(vendor, b660m, "it8689e")?.Sivs == "80040607" &&
            catalog.Find(vendor, b760, "it8689e")?.Labels["fan5"] == "CPU_OPT" &&
            catalog.Find(vendor, " b550m ds3h ", "it8688e")?.Sivs == "60030507" &&
            catalog.Find(vendor, "B550M DS3H", "it8689e")?.Sivs == "61030507" &&
            catalog.Find("ASUSTeK COMPUTER INC.", "P8H77-I", "it8771e")?.Dividers["in4"] == 1978d / 1200 &&
            catalog.Find("BIOSTAR Group", "A960D+V2", "it8728f")?.Dividers["in3"] == 2.5 &&
            catalog.Find("Other", b660m, "it8689e") == null &&
            catalog.Find(vendor, b660m, "it8688e") == null, "Exact manufacturer, board and chip matches");
        var manifest = JsonSerializer.Deserialize<ProfileVersion>(File.ReadAllText(Path.Combine(folder, "version.json")))!;
        var next = new ProfileFiles(manifest with { Version = manifest.Version + 1 },
            File.ReadAllBytes(Path.Combine(folder, "gigabyte-it87-intel.conf")),
            File.ReadAllBytes(Path.Combine(folder, "gigabyte-it87-amd.conf")));
        next.Save(cache);
        try { (next with { Amd = [1] }).Save(cache); throw new Exception("Invalid update accepted"); }
        catch (InvalidDataException) { }
        Assert(ProfileFiles.Load(folder, cache).Version == next.Manifest.Version, "Failed update retains previous catalog");
        File.WriteAllText(cache, "incomplete");
        Assert(ProfileFiles.Load(folder, cache).Version == manifest.Version, "Damaged cache falls back to installed catalog");
        var ambiguous = BoardProfile.Consensus([
            new() { Labels = { ["fan1"] = "CPU", ["in1"] = "+5V" }, Dividers = { ["in1"] = 2 } },
            new() { Labels = { ["fan1"] = "CPU", ["in1"] = "+5V" }, Dividers = { ["in1"] = 3 } }]);
        Assert(ambiguous.Labels["fan1"] == "CPU" && ambiguous.Dividers.Count == 0, "Ambiguous dividers rejected");

        var first = Probe.Device(HardwareType.SuperIO, "ITE IT8689E",
            [Probe.Reading(SensorType.Fan, 0, "Fan #1", 900), Probe.Reading(SensorType.Fan, 1, "Fan #2", 0),
             Probe.Reading(SensorType.Fan, 2, "Fan #3", null), Probe.Reading(SensorType.Fan, 3, "Fan #4", 1140),
             Probe.Reading(SensorType.Fan, 11, "Fan #12", 412), Probe.Reading(SensorType.Voltage, 1, "Voltage #2", 2),
             Probe.Reading(SensorType.Voltage, 2, "Voltage #3", 2), Probe.Reading(SensorType.Voltage, 3, "Voltage #4", 2),
             Probe.Reading(SensorType.Voltage, 5, "5VSB", 5)]);
        var second = Probe.Device(HardwareType.SuperIO, "Auxiliary chip",
            [Probe.Reading(SensorType.Fan, 1, "Second tachometer", 530),
             Probe.Reading(SensorType.Temperature, 3, "Temp 4", 39), Probe.Reading(SensorType.Voltage, 1, "+ 12 v", 11.625f)],
             chip: "nct6798d");
        var twin = Probe.Device(HardwareType.SuperIO, "ITE IT8689E", [Probe.Reading(SensorType.Fan, 0, "Fan #1", 1400)], instance: "1");
        var board = Probe.Device(HardwareType.Motherboard, b660m, [], [second, first, twin]);
        var cpu = Probe.Device(HardwareType.Cpu, "Processor", [Probe.Reading(SensorType.Temperature, 0, "CPU Package", 45)]);
        foreach (string model in new[] { b660m, b760, "B650 EAGLE AX" })
        {
            var probe = new BoardScan(new(vendor, model), catalog);
            Dictionary<string, double> result = [];
            Capture([first], result, probe);
            Assert(probe.Complete && result[v12] == 12 && result[v5] == 5 && result[v33] == 3.298 &&
                probe.Report.ToString().Contains("CPU_FAN"), $"Board mapping for {model}");
        }
        var amd = new BoardScan(new(vendor, "B550M DS3H"), catalog);
        Dictionary<string, double> amdValues = [];
        var amdChip = Probe.Device(HardwareType.SuperIO, "ITE IT8688E",
            [Probe.Reading(SensorType.Voltage, 2, "+12V", 12.125f),
             Probe.Reading(SensorType.Voltage, 3, "Voltage #4", 2)], chip: "it8688e");
        Capture([amdChip], amdValues, amd);
        Assert(amdValues[v12] == 12.125 && amdValues[v5] == 5 && amd.Report.ToString().Contains("not exposed"),
            "AMD profile, already scaled reading, raw input and absent channel");
        var unknown = new BoardScan(new(vendor, "Unknown"), catalog);
        Dictionary<string, double> generic = [];
        Capture([first], generic, unknown);
        Assert(!generic.ContainsKey(v12) && !generic.ContainsKey(v5) && !generic.ContainsKey(v33) &&
            unknown.Report.ToString().Contains("Voltage #3 = 2 -> unmapped"), "Unverified voltage inputs stay in diagnostics");

        var scan = new BoardScan(new(vendor, b660m), catalog);
        Dictionary<string, double> readings = [];
        Capture([cpu, board], readings, scan);
        const string fan2 = "MB_it8689e_0_Fan_2_RPM", fan12 = "MB_it8689e_0_Fan_12_RPM";
        Assert(scan.Complete && readings[fan2] == 0 && readings[fan12] == 412 && readings["MB_it8689e_0_Fan_4_RPM"] == 1140 &&
            readings["MB_nct6798d_0_Fan_2_RPM"] == 530 && readings["MB_it8689e_1_Fan_1_RPM"] == 1400 &&
            readings["MB_nct6798d_0_Temp_4_C"] == 39 && !readings.ContainsKey("MB_it8689e_0_Fan_3_RPM"),
            "Multiple chips, same index, index above 8, zero and null");
        Assert(readings[v12] == 11.625 && readings[v5] == 5 && readings["CPU_Package_C"] == 45,
            "Named rail on another chip wins over estimate");
        var text = scan.Report.ToString();
        Assert(text.Contains("Super I/O chips detected: 3") && text.Contains("Fan #3 [SYS_FAN2] = unavailable -> missing") &&
            text.Contains("Fan #2 [SYS_FAN1] = 0 -> " + fan2), "Profile diagnostics");
        var empty = Probe.Device(HardwareType.SuperIO, "Empty", []);
        var failed = new BoardScan(new(vendor, b660m), catalog);
        Capture([first, empty], [], failed);
        Assert(!failed.Complete && failed.Report.ToString().Contains("No active"), "An empty chip must trigger a retry");
        var retry = new BoardDiscovery(0);
        Assert(!retry.ShouldRetry(999) && retry.ShouldRetry(1000) && !retry.ShouldRetry(2000) &&
            retry.ShouldRetry(3000) && retry.ShouldRetry(6000) && !retry.ShouldRetry(12000), "Bounded discovery");
        Assert(SensorFrame.LpcErrors("Serial: private\nLpcIO\nError: Invalid GPIO address 0xFE\nPrivate\n") ==
            "Error: Invalid GPIO address 0xFE", "Sanitized LPC errors");

        Assert(catalog.ModelCount >= 900 && catalog.Find("Micro-Star International Co., Ltd.",
            "MAG B550 TOMAHAWK (MS-7C91)", "nct6687d")?.Labels["fan1"] == "CPU Fan", "MSI DMI name");
        Assert(catalog.Find("ASRock", "B550 Steel Legend", "nct6798d")?.Dividers["in4"] == 6.6 &&
            !catalog.Find("ASRock", "B550 Steel Legend", "nct6798d")!.Dividers.ContainsKey("in1") &&
            catalog.Find("Intel Corporation", "DH67BL", "nct6771f")?.Dividers["in1"] == 11,
            "Only unambiguous supply inputs");
        var home = new BoardScan(new(vendor, "B360M DS3H"), catalog);
        var chip8686 = Probe.Device(HardwareType.SuperIO, "ITE IT8686E",
            [Probe.Reading(SensorType.Fan, 0, "Fan #1", 1276), Probe.Reading(SensorType.Voltage, 1, "Voltage #2", 2.076f),
             Probe.Reading(SensorType.Voltage, 2, "Voltage #3", 2.028f), Probe.Reading(SensorType.Voltage, 3, "Voltage #4", 2.028f)],
             chip: "it8686e");
        Dictionary<string, double> result360 = [];
        Capture([chip8686], result360, home);
        Assert(result360["MB_it8686e_0_Fan_1_RPM"] == 1276 && Math.Abs(result360[v12] - 12.168) < .001 &&
            Math.Abs(result360[v5] - 5.070) < .001 && Math.Abs(result360[v33] - 3.423) < .001, "B360M DS3H scaling");

        foreach (var model in new[] { "ThinkPad T450", "ThinkPad T470", "ThinkPad X390" })
        {
            var layout = ThinkPadReader.Identify(model, "");
            var order = new List<byte>();
            var sample = ThinkPadReader.Decode(layout, address =>
            {
                order.Add(address);
                return address switch { 0x84 => 0x34, 0x85 => 0x12, 0x78 => 65, 0x79 => 0x80, _ => 0 };
            });
            Assert(order.Take(2).SequenceEqual(new byte[] { 0x84, 0x85 }) && sample.Count == 2 &&
                sample["MB_thinkpad_0_Fan_1_RPM"] == 4660 && sample["MB_thinkpad_0_Temp_1_C"] == 65, model);
        }
        var selectedFan = ThinkPadReader.Decode(ThinkPadReader.Layout.SelectedFan, address => address == 0x31 ? (byte)1 : (byte)0);
        Assert(selectedFan.Single().Key == "MB_thinkpad_0_Fan_2_RPM" && selectedFan.Single().Value == 0 &&
            ThinkPadReader.Decode(ThinkPadReader.Layout.Unsupported, _ => throw new Exception("Unexpected EC access")).Count == 0,
            "Read selected tachometer, skip unknown ThinkPad");
        var alternate = ThinkPadReader.Decode(ThinkPadReader.Layout.Alternate, address => address == 0x95 ? (byte)128 : (byte)0);
        Assert(alternate["MB_thinkpad_0_Fan_1_RPM"] == 3840, "Alternate tachometer units");
        NativeRecorder.CollectGpu([Probe.Reading(SensorType.Power, 0, "GPU Power", 2)], readings);
        Assert(!readings.ContainsKey("GPU_C") && readings["GPU_Power_W"] == 2, "Missing Intel temperature stays unavailable");
        readings["Battery_AC"] = 0;
        BatteryMonitor.Collect([
            Probe.Reading(SensorType.Level, 0, "Charge Level", 70),
            Probe.Reading(SensorType.Level, 1, "Degradation Level", 12),
            Probe.Reading(SensorType.Voltage, 0, "Voltage", 11.5f),
            Probe.Reading(SensorType.Power, 0, "Discharge Rate", 17.5f),
            Probe.Reading(SensorType.Temperature, 0, "Battery Temperature", null)], 1, readings);
        BatteryMonitor.Collect([Probe.Reading(SensorType.Power, 0, "Charge Rate", 9)], 2, readings);
        Assert(readings["Battery_1_Power_W"] == -17.5 && readings["Battery_2_Power_W"] == 9 &&
            !readings.ContainsKey("Battery_1_Temp_C") && readings["Battery_1_Wear_pct"] == 12, "Signed multi-pack battery data");
        Console.WriteLine("OK  B360M, community profiles, ThinkPad EC layouts, battery direction and Intel GPU fallback");

        string path = Path.Combine(root, "board-probe.sqlite");
        using (var db = SensorStore.Open(path, false))
        {
            using var q = db.CreateCommand();
            q.CommandText = """
                CREATE TABLE samples(t INTEGER PRIMARY KEY, boot INTEGER, stamp TEXT,data TEXT);
                CREATE TABLE boots(which TEXT PRIMARY KEY,boot INTEGER);
                INSERT INTO boots VALUES('current',1);
                INSERT INTO samples VALUES(1700000000000,1,'',$new);
                INSERT INTO samples VALUES(1700000001000,1,'',$old);
                """;
            q.Parameters.AddWithValue("$new", JsonSerializer.Serialize(readings));
            q.Parameters.AddWithValue("$old", """{"MB_ITE_IT8689E_Fan_1_RPM":900,"MB_ITE_IT8689E_Fan_5_RPM":700}""");
            q.ExecuteNonQuery();
        }
        using var store = new SensorStore(path);
        var batch = store.Poll(-1, 0, -1);
        var saved = new Samples(false);
        saved.Replace(batch.Boot, batch.Frames);
        var power = Signal.Parse("Battery_1_Power_W")!;
        Assert(saved.Table(3).Length == 6 && !saved.Table(1).Contains(power) &&
            saved.Window(power).Stats.Min == -17.5 && saved.Export().Contains("Battery_2_Power_W") &&
            !Signal.Parse("Battery_1_Voltage_V")!.Estimated && saved.Table(2).Contains(Signal.GpuPower),
            "Battery table, charts and export");
        var extra = Signal.Parse(fan12)!;
        Assert(saved.Get(Signal.Parse(fan2)!, saved.First) == 0 && saved.Get(extra, saved.First) == 412 &&
            double.IsNaN(saved.Get(extra, saved.Now)) && saved.Get(Signal.Fan, saved.Now) == 900 &&
            saved.Get(Signal.Parse("MB_it8689e_0_Fan_5_RPM")!, saved.Now) == 700 &&
            saved.Export().Split('\n')[0].Contains(fan12) && saved.ExportExtremes(5).Contains("Fan 12"),
            "Reopen new and legacy fan channels, CSV and gaps");
        var selection = new SeriesSelection { Single = extra };
        var settings = ChartPreferences.Capture(selection, true, CandleBody.Median, 5);
        selection.Single = Signal.Heat;
        settings.Restore(selection);
        Assert(selection.Single == extra && saved.Table(1).Contains(extra), "Reopen dynamic channel from preferences");
        saved.TrimBefore(1700000001000);
        Assert(!saved.Table(1).Contains(extra) && saved.Table(1).Contains(Signal.Fan), "Remove expired channels");
        Console.WriteLine($"OK  {catalog.ModelCount} offline board names, Intel and AMD, retries, multi-chip channels, update fallback and history");
    }

    class Probe : DispatchProxy
    {
        readonly Dictionary<string, object?> fields = new();

        internal static IHardware Device(HardwareType type, string name, ISensor[] sensors, IHardware[]? children = null,
            string chip = "it8689e", string instance = "0")
        {
            var device = Create<IHardware, Probe>();
            var fields = ((Probe)(object)device).fields;
            fields["HardwareType"] = type;
            fields["Identifier"] = new Identifier("lpc", chip, instance);
            fields["Name"] = name;
            fields["Sensors"] = sensors;
            fields["SubHardware"] = children ?? [];
            return device;
        }

        internal static ISensor Reading(SensorType type, int index, string name, float? value)
        {
            var sensor = Create<ISensor, Probe>();
            var fields = ((Probe)(object)sensor).fields;
            fields["SensorType"] = type;
            fields["Index"] = index;
            fields["Name"] = name;
            fields["Value"] = value;
            fields["Parameters"] = Array.Empty<IParameter>();
            return sensor;
        }

        protected override object? Invoke(MethodInfo? method, object?[]? args) =>
            method?.Name.StartsWith("get_") == true ? fields[method.Name[4..]] : null;
    }
}
