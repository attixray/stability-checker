using System.Runtime.InteropServices;
using StabilityChecker.Desktop;

// Only the power service writes package limits. Validate before opening PawnIO.
static class PowerHardware
{
    [DllImport(PackageRegister.Library, ExactSpelling = true, CharSet = CharSet.Ansi)]
    static extern int pawnio_execute(nint handle, string name, ulong[] input, nuint count, [Out] ulong[] output, nuint size, out nuint written);

    internal static LimitReply Execute(LimitRequest request, bool resume = false)
    {
        if (!request.Valid || request.Action is not (LimitAction.Read or LimitAction.Apply or LimitAction.Restore)) return new(-4);
        if (!CpuRange.Current.Supported) return new(-1);
        if (request.Action == LimitAction.Apply && !CpuRange.Current.Allows(request.PL1, request.PL2)) return new(-4);
        return PackageRegister.WithReader<LimitReply>((h, units, read) =>
        {
            if ((units & 15) != 3) return new(-1);
            ulong original = read();
            if ((original & PowerLimits.Enable) != PowerLimits.Enable) return new(-3);
            if (request.Action == LimitAction.Read) return new(PowerLimits.Pack(original), units, original);
            void WriteVerified(ulong target)
            {
                if (pawnio_execute(h, "ioctl_write_msr", [0x610, target], 2, [], 0, out _) != 0 ||
                    read() != target) throw new IOException("Package limit write failed");
                Thread.Sleep(1500);
            }
            return PowerOverride.Execute(request, units, original, read, WriteVerified, resume);
        });
    }
}
