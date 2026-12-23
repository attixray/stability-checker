using System;
using System.Text.RegularExpressions;
using Microsoft.Win32;

// Shared with the .NET Framework setup wizard. Bounds are Intel desktop
// processor base power and maximum turbo power, in whole watts.
namespace StabilityChecker.Desktop
{
    internal sealed class CpuRange
    {
        internal readonly string Model;
        internal readonly int Minimum;
        internal readonly int Maximum;
        internal bool Supported { get { return Maximum > 0; } }

        internal static readonly CpuRange Unknown = new CpuRange("", 0, 0);
        internal static readonly CpuRange Current = Detect();

        private CpuRange(string model, int minimum, int maximum)
        {
            Model = model;
            Minimum = minimum;
            Maximum = maximum;
        }

        internal bool Allows(int pl1, int pl2)
        {
            return Supported && pl1 >= Minimum && pl1 <= pl2 && pl2 <= Maximum;
        }

        private static CpuRange Detect()
        {
            const string cpu = @"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0";
            if (!string.Equals(Registry.GetValue(cpu, "VendorIdentifier", "") as string, "GenuineIntel", StringComparison.Ordinal))
                return Unknown;
            return Match(Registry.GetValue(cpu, "ProcessorNameString", "") as string ?? "");
        }

        internal static CpuRange Match(string brand)
        {
            var match = Regex.Match(brand.Trim(),
                @"\A(?:(12|13|14)th Gen )?Intel\(R\) Core\(TM\) (i[579]-(12|13|14)[45679]00K?F?)\z",
                RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
            if (!match.Success || (match.Groups[1].Success && match.Groups[1].Value != match.Groups[3].Value))
                return Unknown;
            string model = match.Groups[2].Value;
            string sku = model.ToUpperInvariant().TrimEnd('F');
            if (model.EndsWith("F", StringComparison.OrdinalIgnoreCase) && (sku.EndsWith("500") || sku.EndsWith("600")))
                return Unknown;
            switch (sku)
            {
                case "I5-12600K": return new CpuRange(model, 125, 150);
                case "I7-12700K": return new CpuRange(model, 125, 190);
                case "I9-12900K": return new CpuRange(model, 125, 241);
                case "I5-13600K": case "I5-14600K": return new CpuRange(model, 125, 181);
                case "I7-13700K": case "I7-14700K":
                case "I9-13900K": case "I9-14900K": return new CpuRange(model, 125, 253);
                case "I5-12400": case "I5-12500": case "I5-12600": return new CpuRange(model, 65, 117);
                case "I7-12700": return new CpuRange(model, 65, 180);
                case "I9-12900": return new CpuRange(model, 65, 202);
                case "I5-13400": case "I5-14400": return new CpuRange(model, 65, 148);
                case "I5-13500": case "I5-13600":
                case "I5-14500": case "I5-14600": return new CpuRange(model, 65, 154);
                case "I7-13700": case "I7-14700":
                case "I9-13900": case "I9-14900": return new CpuRange(model, 65, 219);
                default: return Unknown;
            }
        }
    }
}
