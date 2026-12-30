using Microsoft.Win32;
using System;
using System.IO;
using System.ServiceProcess;

sealed partial class ServiceSetup
{
    internal static readonly ServiceSetup Power = new ServiceSetup(false);
    internal static readonly ServiceSetup Sensors = new ServiceSetup(true);
    const string Payload = "StabilityChecker.PowerService";
    const string Exe = Payload + ".exe";
    readonly bool sensors;
    readonly string Name, Folder, Key;

    ServiceSetup(bool sensorService)
    {
        sensors = sensorService;
        Name = sensors ? "StabilityCheckerSensors" : "StabilityCheckerPower";
        Folder = sensors ? "StabilityChecker.SensorService" : Payload;
        Key = @"SYSTEM\CurrentControlSet\Services\" + Name;
    }

    internal static bool Supported()
    {
        return StabilityChecker.Desktop.CpuRange.Current.Supported;
    }

    internal static bool HasDriver()
    {
        if (!File.Exists(@"C:\Program Files\PawnIO\PawnIOLib.dll")) return false;
        try { using (var driver = new ServiceController("PawnIO")) return driver.Status == ServiceControllerStatus.Running; }
        catch (InvalidOperationException) { return false; }
    }

    internal bool Installed()
    {
        using (var key = Registry.LocalMachine.OpenSubKey(Key)) return key != null;
    }
}
