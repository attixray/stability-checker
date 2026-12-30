using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using LibreHardwareMonitor.Hardware;
using LibreHardwareMonitor.Hardware.Cpu;
using LibreHardwareMonitor.PawnIo;

namespace StabilityChecker.Desktop
{
    // Shared by the sensor service, the desktop helper and the .NET Framework recorder.
    internal sealed class CpuTelemetry : IDisposable
    {
        internal const string Clock = "CPU_Clock_GHz", Thermal = "CPU_Thermal_Throttle",
            Power = "CPU_Power_Throttle", Current = "CPU_Current_Throttle";
        static readonly Regex CoreName = new Regex(@"\A(?:(?:CPU |P-|E-)?Core)(?: #[0-9]+)?\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        readonly Lazy<IntelMsr> reader = new Lazy<IntelMsr>();

        internal static void AddClock(Dictionary<string, double> values, string name, double mhz)
        {
            double previous;
            if (mhz > 0 && !double.IsInfinity(mhz) && CoreName.IsMatch(name) &&
                (!values.TryGetValue(Clock, out previous) || mhz / 1000 > previous))
                values[Clock] = Math.Round(mhz / 1000, 5);
        }

        // Intel SDM vol. 4, IA32_THERM_STATUS. Use live bits only. Never clear log bits.
        internal sealed class Limits
        {
            const uint HeatBit = 1, PowerBit = 1 << 10, CurrentBit = 1 << 12;
            uint active, complete = HeatBit | PowerBit | CurrentBit;
            bool sampled;

            internal void Add(uint leaf1Edx, uint leaf6Eax, uint status)
            {
                sampled = true;
                uint supported = 0;
                // Require a valid DTS reading. A failed driver call can return all zeros.
                if ((leaf6Eax & 1) != 0 && (status & 0x80000000u) != 0)
                {
                    if ((leaf1Edx & (1 << 22)) != 0) supported |= HeatBit;
                    if ((leaf6Eax & (1 << 4)) != 0) supported |= PowerBit;
                    if ((leaf6Eax & (1 << 7)) != 0) supported |= CurrentBit;
                }
                active |= status & supported;
                complete &= supported;
            }

            internal void Export(Dictionary<string, double> values)
            {
                if (!sampled) return;
                Emit(values, Thermal, HeatBit);
                Emit(values, Power, PowerBit);
                Emit(values, Current, CurrentBit);
            }

            void Emit(Dictionary<string, double> values, string key, uint bit)
            {
                // Any positive core is enough, but Off needs a complete sample.
                if ((active & bit) != 0) values[key] = 1;
                else if ((complete & bit) != 0) values[key] = 0;
            }
        }

        internal void Sample(IHardware device, Limits limits)
        {
            var cpu = device as GenericCpu;
            if (cpu == null || !cpu.HasModelSpecificRegisters) return;
            foreach (var core in cpu.CpuId)
            {
                if (core.Length == 0) { limits.Add(0, 0, 0); continue; }
                var id = core[0];
                if (id.Vendor != Vendor.Intel) continue;
                if (id.Data.GetLength(0) <= 6 || (id.Data[6, 0] & 1) == 0)
                {
                    limits.Add(0, 0, 0);
                    continue;
                }
                uint low, high;
                try
                {
                    if (!reader.Value.ReadMsr(0x19C, out low, out high, id.Affinity)) low = 0;
                }
                catch (Exception) { low = 0; }
                limits.Add(id.Data[1, 3], id.Data[6, 0], low);
            }
        }

        public void Dispose()
        {
            if (reader.IsValueCreated) reader.Value.Close();
        }
    }
}
