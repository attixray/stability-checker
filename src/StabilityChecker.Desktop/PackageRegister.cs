using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32;

namespace StabilityChecker.Desktop
{
    internal enum WakeStatus { Matched = 1, Reapplied = 2, Skipped = 3, Failed = 4 }

    // Shared with the .NET Framework recorder. Only PowerHardware in the
    // separate power service implements a write operation.
    internal static class PackageRegister
    {
        internal const string PL1 = "CPU_PL1_W", PL2 = "CPU_PL2_W";
        internal const string WakeKey = "CPU_ResumeCheck";
        internal const string Library = @"C:\Program Files\PawnIO\PawnIOLib.dll";
        const string Digest = "30A5A302283DE1E080DFEE99E686ECA91D7E53E911095CB91A320FB961F1CE12";
        static readonly Lazy<byte[]> Module = new Lazy<byte[]>(LoadModule);

        [DllImport(Library)] static extern int pawnio_open(out IntPtr handle);
        [DllImport(Library)] static extern int pawnio_load(IntPtr handle, byte[] module, UIntPtr length);
        [DllImport(Library, ExactSpelling = true, CharSet = CharSet.Ansi)]
        static extern int pawnio_execute(IntPtr handle, string name, ulong[] input, UIntPtr count,
            [Out] ulong[] output, UIntPtr size, out UIntPtr written);
        [DllImport(Library)] static extern int pawnio_close(IntPtr handle);

        static byte[] LoadModule()
        {
            using (var stream = typeof(PackageRegister).Assembly.GetManifestResourceStream("IntelMSR.bin"))
            using (var data = new MemoryStream())
            using (var sha = SHA256.Create())
            {
                if (stream == null) throw new InvalidDataException();
                stream.CopyTo(data);
                var module = data.ToArray();
                if (BitConverter.ToString(sha.ComputeHash(module)).Replace("-", "") != Digest)
                    throw new InvalidDataException();
                return module;
            }
        }

        internal static T WithReader<T>(Func<IntPtr, ulong, Func<ulong>, T> read)
        {
            byte[] module = Module.Value;
            IntPtr handle;
            if (pawnio_open(out handle) != 0) throw new IOException();
            try
            {
                if (pawnio_load(handle, module, (UIntPtr)module.Length) != 0) throw new IOException();
                return read(handle, Read(handle, 0x606), () => Read(handle, 0x610));
            }
            finally { pawnio_close(handle); }
        }

        static ulong Read(IntPtr handle, ulong address)
        {
            var output = new ulong[1];
            UIntPtr written;
            if (pawnio_execute(handle, "ioctl_read_msr", new[] { address }, (UIntPtr)1, output,
                (UIntPtr)1, out written) != 0 || written != (UIntPtr)1) throw new IOException();
            return output[0];
        }

        internal static void Record(Dictionary<string, double> values, ulong units, ulong limits)
        {
            if ((units & 15) != 3) return;
            if ((limits & 0x8000) != 0) values[PL1] = (limits & 32767) / 8d;
            if ((limits & (1UL << 47)) != 0) values[PL2] = ((limits >> 32) & 32767) / 8d;
        }

        internal static void Sample(Dictionary<string, double> values)
        {
            try
            {
                if (!CpuRange.Current.Supported) return;
                WithReader((handle, units, read) =>
                {
                    if ((units & 15) == 3) Record(values, units, read());
                    return true;
                });
            }
            catch (Exception) { /* Unavailable limits must not suppress the other sensors. */ }
        }

        // Repeat the timestamped result briefly so a reconnecting recorder
        // can pick it up. History collapses copies into a single incident.
        internal static void AddWakeResult(Dictionary<string, double> values)
        {
            try
            {
                var result = Registry.GetValue(
                    @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\StabilityCheckerPower\Parameters\CurrentBoot",
                    WakeKey, null);
                if (!(result is long)) return;
                long code = (long)result;
                long age = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - code / 10;
                if (age >= 0 && age < 30000) values[WakeKey] = code;
            }
            catch (Exception) { /* Optional, independent of the actual readings. */ }
        }
    }
}
