using System;
using System.IO;
using System.Security.Cryptography;
using System.Windows;

// Standalone .NET Framework helper. No desktop DLLs or caller-supplied payloads.
static class Setup
{
    internal static Stream Resource(string name)
    {
        return typeof(Setup).Assembly.GetManifestResourceStream(name);
    }

    internal static string Hash(Stream stream)
    {
        using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
    }

    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            if (args.Length == 1 && args[0] == "--verify-package")
            {
                ServiceSetup.VerifyPayload();
                return 0;
            }
            if (args.Length != 2) return 2;
            switch (args[0])
            {
                case "--update-sensor-service":
                    ServiceSetup.Sensors.Install(args[1], true);
                    break;
                case "--sensor-service": ServiceSetup.Sensors.Install(args[1]); break;
                case "--power-service": ServiceSetup.Power.Install(args[1]); break;
                case "--both-services":
                    ServiceSetup.Sensors.Install(args[1]);
                    ServiceSetup.Power.Install(args[1]);
                    break;
                default: return 2;
            }
            return 0;
        }
        catch (Exception ex)
        {
            if (args.Length == 2)
                MessageBox.Show(ex.Message, "Stability Checker Services", MessageBoxButton.OK, MessageBoxImage.Error);
            return 1;
        }
    }
}
