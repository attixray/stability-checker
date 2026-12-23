using LibreHardwareMonitor.PawnIo;
using Microsoft.Win32;

namespace StabilityChecker.Desktop;

// ThinkPad EC telemetry only. The standard ACPI read transaction sends a
// command and an address. Never change a RAM byte, fan selector or fan mode.
sealed class ThinkPadReader : IDisposable
{
    internal enum Layout { Standard, SelectedFan, Counter, Alternate, Unsupported }

    readonly string model;
    readonly Layout layout;
    readonly bool alternateThermals;
    readonly Mutex access = new(false, @"Global\Access_EC");
    LpcAcpiEc? ec;
    long retryAt;

    internal static ThinkPadReader? Detect()
    {
        const string bios = @"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS";
        string Field(string name) => (Registry.GetValue(bios, name, "") as string ?? "").Trim();
        if (!Field("SystemManufacturer").Equals("LENOVO", StringComparison.OrdinalIgnoreCase)) return null;
        var model = new[] { Field("SystemFamily"), Field("SystemVersion"), Field("SystemProductName") }
            .FirstOrDefault(name => name.StartsWith("ThinkPad ", StringComparison.OrdinalIgnoreCase));
        return model == null ? null : new ThinkPadReader(model, Field("BIOSVersion"));
    }

    ThinkPadReader(string model, string firmware)
    {
        this.model = model;
        layout = Identify(model, firmware);
        alternateThermals = AlternateThermals(firmware);
    }

    static bool AlternateThermals(string firmware) =>
        firmware.Length >= 3 && firmware[..3].ToUpperInvariant() is
            "R1F" or "N2U" or "R0R" or "R15" or "R10" or "N2L" or "R0T" or "R1D" or "R0V";

    // Some Lenovo firmware families use different tachometer units or addresses.
    // Keep unknown layouts out of direct hardware access.
    internal static Layout Identify(string model, string firmware)
    {
        if (!model.StartsWith("ThinkPad ", StringComparison.OrdinalIgnoreCase)) return Layout.Unsupported;
        string name = model[9..].Trim().ToUpperInvariant();
        if (AlternateThermals(firmware) ||
            name is "L380" or "L380 YOGA" or "L390" or "L440" or "L540" or "EDGE E330")
            return Layout.Alternate;
        if (name == "X120E") return Layout.Counter;
        if (name.StartsWith("X1 EXTREME") || name.StartsWith("P1 GEN ") ||
            name is "P50" or "P51" or "P52" or "P53" or "P70" or "P71" or "P72" or "P73" or
                "P15 GEN 1" or "P15V GEN 1" or "T15G GEN 2" or "Z16 GEN 1" or "Z16 GEN 2")
            return Layout.SelectedFan;
        if (name is "T450" or "T470" or "X390" or "T430S" or "T440S" or "T480" or "T480S" or "T490" or "T490S" or "T540P" or "T580" or
            "X220I" or "X230" or "X230T" or "X260" or "X13 GEN 3" or "L530" or "X1 CARBON" ||
            name.StartsWith("X1 CARBON GEN ") || name.StartsWith("T14 GEN ") || name.StartsWith("T14S GEN ") ||
            name.StartsWith("T16 GEN ") || name.StartsWith("Z13 GEN "))
            return Layout.Standard;
        return Layout.Unsupported;
    }

    internal void Sample(Dictionary<string, double> data, Action<string> note)
    {
        note($"{SensorFrame.Label(model)} EC layout: {layout}");
        if (layout == Layout.Unsupported) return;
        if (Environment.TickCount64 < retryAt) { note("EC retry pending."); return; }
        bool held = false;
        try
        {
            try { held = access.WaitOne(10); }
            catch (AbandonedMutexException) { held = true; }
            if (!held) { note("EC busy."); return; }
            ec ??= new LpcAcpiEc();
            var sample = Decode(layout, ReadByte, alternateThermals);
            foreach (var (key, value) in sample)
            {
                data.TryAdd(key, value);
                note($"{key} = {value:G6}");
            }
            if (sample.Count == 0) note("No valid ThinkPad EC readings.");
        }
        catch (Exception ex)
        {
            note($"EC read failed: {ex.GetType().Name}");
            retryAt = Environment.TickCount64 + 10000;
            ec?.Close();
            ec = null;
        }
        finally { if (held) access.ReleaseMutex(); }
    }

    byte ReadByte(byte address)
    {
        const byte status = 0x66, data = 0x62, read = 0x80;
        void WaitFor(int bits)
        {
            long until = Environment.TickCount64 + 5;
            for (int i = 0; i < 256 && Environment.TickCount64 <= until; i++)
            {
                if ((ec!.ReadPort(status) & 3) == bits) return;
                Thread.SpinWait(32);
            }
            throw new TimeoutException();
        }
        WaitFor(0);
        ec!.WritePort(status, read);
        WaitFor(0);
        ec.WritePort(data, address);
        WaitFor(1);
        return ec.ReadPort(data);
    }

    internal static Dictionary<string, double> Decode(Layout layout, Func<byte, byte> read, bool alternateThermals = false)
    {
        Dictionary<string, double> values = [];
        if (layout == Layout.Unsupported) return values;
        int fan = 1, rpm;
        if (layout == Layout.Alternate)
        {
            int period = read(0x95);
            rpm = period == 0 ? 0 : 491520 / period;
        }
        else
        {
            if (layout == Layout.SelectedFan) fan += read(0x31) & 1;
            // Firmware latches the high byte when the low byte is read.
            rpm = read(0x84) | (read(0x85) << 8);
            if (rpm == 65535) rpm = -1;
            else if (layout == Layout.Counter && rpm > 0) rpm = 1350000 / rpm;
            if (layout == Layout.SelectedFan && fan != 1 + (read(0x31) & 1)) rpm = -1;
        }
        if (rpm is >= 0 and <= 15000) values[$"MB_thinkpad_0_Fan_{fan}_RPM"] = rpm;
        // The non-standard fan and thermal layouts only partially overlap.
        if (layout == Layout.Alternate && !alternateThermals) return values;
        for (int n = 0; n < 8; n++)
        {
            byte temp = read((byte)((layout == Layout.Alternate ? 0xA8 : 0x78) + n));
            if (temp is > 0 and <= 125) values[$"MB_thinkpad_0_Temp_{n + 1}_C"] = temp;
        }
        return values;
    }

    public void Dispose()
    {
        ec?.Close();
        access.Dispose();
    }
}
