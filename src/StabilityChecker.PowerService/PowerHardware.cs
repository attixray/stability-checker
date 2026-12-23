using System.Runtime.InteropServices;
using System.Security.Cryptography;
using StabilityChecker.Desktop;

// Only the power service writes package limits. Validate before opening PawnIO.
static class PowerHardware
{
    const string Library = @"C:\Program Files\PawnIO\PawnIOLib.dll";
    const string Digest = "30A5A302283DE1E080DFEE99E686ECA91D7E53E911095CB91A320FB961F1CE12";
    [DllImport(Library)] static extern int pawnio_open(out nint handle);
    [DllImport(Library)] static extern int pawnio_load(nint handle, byte[] module, nuint length);
    [DllImport(Library, ExactSpelling = true, CharSet = CharSet.Ansi)]
    static extern int pawnio_execute(nint handle, string name, ulong[] input, nuint count, [Out] ulong[] output, nuint size, out nuint written);
    [DllImport(Library)] static extern int pawnio_close(nint handle);

    internal static LimitReply Execute(LimitRequest request)
    {
        if (!request.Valid || request.Action is not (LimitAction.Read or LimitAction.Apply or LimitAction.Restore)) return new(-4);
        if (!CpuRange.Current.Supported) return new(-1);
        if (request.Action == LimitAction.Apply && !CpuRange.Current.Allows(request.PL1, request.PL2)) return new(-4);
        using var stream = typeof(PowerHardware).Assembly.GetManifestResourceStream("IntelMSR.bin")!;
        var module = new byte[stream.Length];
        stream.ReadExactly(module);
        if (Convert.ToHexString(SHA256.HashData(module)) != Digest || pawnio_open(out var h) != 0) return new(-2);
        try
        {
            if (pawnio_load(h, module, (nuint)module.Length) != 0) return new(-2);
            ulong Read(ulong reg)
            {
                var output = new ulong[1];
                if (pawnio_execute(h, "ioctl_read_msr", [reg], 1, output, 1, out var n) != 0 || n != 1)
                    throw new IOException();
                return output[0];
            }
            var units = Read(0x606);
            if ((units & 15) != 3) return new(-1);
            ulong original = Read(0x610);
            if ((original & PowerLimits.Enable) != PowerLimits.Enable) return new(-3);
            if (request.Action == LimitAction.Read) return new(PowerLimits.Pack(original), units, original);
            void WriteVerified(ulong target)
            {
                if (pawnio_execute(h, "ioctl_write_msr", [0x610, target], 2, [], 0, out _) != 0 ||
                    Read(0x610) != target) throw new IOException("Package limit write failed");
                Thread.Sleep(1500);
            }
            return PowerOverride.Execute(request, units, original, () => Read(0x610), WriteVerified);
        }
        finally { pawnio_close(h); }
    }
}
