using Microsoft.Win32;

namespace StabilityChecker.Desktop;

static class PowerLimits
{
    internal const ulong Fields = 0x00007FFF00007FFFUL;
    internal const ulong Enable = 0x0000800000008000UL;
    internal const ulong Lock = 1UL << 63;
    internal static bool Supported => (Registry.GetValue(
        @"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString", "") as string)?.Trim()
        == "Intel(R) Core(TM) i7-14700K";
    internal static bool Valid(int pl1, int pl2) => pl1 >= 125 && pl1 <= pl2 && pl2 <= 253;
    internal static ulong Encode(ulong original, int pl1, int pl2)
    {
        if (!Valid(pl1, pl2) || (original & (Enable | Lock)) != Enable) throw new InvalidOperationException();
        return (original & ~Fields) | ((ulong)pl1 * 8) | (((ulong)pl2 * 8) << 32);
    }

    // Return the two 15-bit readings (eighths of a watt) and lock status.
    internal static int Pack(ulong raw) => (int)((raw & 32767) | (((raw >> 32) & 32767) << 15) | ((raw >> 63) << 30));
    internal static string Describe(int code) => code switch
    {
        -1 => "Unsupported CPU or power units.",
        -2 => "PawnIO is unavailable. Check the driver and permissions.",
        -3 => "A power limit is disabled. No changes made.",
        -4 => "Choose 125–253 W with PL1 at or below PL2.",
        -5 => "Write not verified. Check the live limits before retrying.",
        -6 => "Power service unavailable. Check the Windows service.",
        -8 => "Could not disable the startup profile.",
        -9 => "No saved override for this boot. CPU limits unchanged.",
        -10 => "Limits changed outside the app. CPU limits unchanged.",
        < 0 => "Power limit check failed.",
        _ => $"PL1   {(code & 32767) / 8d:0.###} W      PL2   {((code >> 15) & 32767) / 8d:0.###} W      " +
             ((code & (1 << 30)) != 0 ? "MSR locked" : "MSR unlocked")
    };

    // Intel RAPL window = 2^Y * (1 + Z/4) * time unit. This is not a turbo countdown.
    internal static (string Tau, string Burst) Windows(ulong units, ulong limits)
    {
        int exponent = (int)((units >> 16) & 15);
        string Duration(int shift)
        {
            int bits = (int)((limits >> shift) & 127);
            double seconds = Math.ScaleB(1 + (bits >> 5) / 4d, (bits & 31) - exponent);
            return seconds < 1 ? $"{seconds * 1000:0.##} ms" : $"{seconds:0.###} s";
        }
        return (Duration(17), Duration(49));
    }
}
