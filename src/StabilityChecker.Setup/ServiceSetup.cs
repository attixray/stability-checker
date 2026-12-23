using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ServiceProcess;

sealed class ServiceSetup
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

    // The only input to an elevated installation is the original account SID.
    // Always install our embedded files in the fixed machine directory.
    internal void Install(string sid)
    {
        var user = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator) ||
            user.User.Value != sid || !user.User.IsAccountSid())
            throw new UnauthorizedAccessException("Approve setup as the same Windows administrator account.");
        if ((!sensors && !Supported()) || !HasDriver()) throw new InvalidOperationException("Check service compatibility and the PawnIO driver.");
        VerifyArchive();
        var root = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string dest = Path.Combine(root, Folder);
        string image = "\"" + Path.Combine(dest, Exe) + "\" " + sid + (sensors ? " --sensors" : "");
        bool existing = Installed();
        if (existing != Directory.Exists(dest) || (existing && IsLink(dest)))
            throw new InvalidOperationException("Unexpected service installation directory. No files replaced.");
        if (existing)
        {
            Validate(image);
            string path = Path.Combine(dest, Exe);
            if (IsLink(path) || new Version(FileVersionInfo.GetVersionInfo(path).FileVersion) > new Version(Build.FileVersion))
                throw new InvalidOperationException("Cannot replace a newer or unrecognized service.");
        }

        string stage = Path.Combine(root, Folder + ".new-" + Guid.NewGuid().ToString("N"));
        string backup = Path.Combine(root, Folder + ".previous-" + Guid.NewGuid().ToString("N"));
        var acl = new DirectorySecurity();
        acl.SetAccessRuleProtection(true, false);
        var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        acl.SetOwner(admins);
        foreach (var principal in new[] { admins, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null) })
            acl.AddAccessRule(new FileSystemAccessRule(principal, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        if (Directory.Exists(stage)) throw new IOException("Service staging path already in use.");
        Directory.CreateDirectory(stage, acl);
        if (IsLink(stage)) throw new IOException("Unexpected staging directory.");
        bool moved = false, created = false, replaced = false, restart = false;
        try
        {
            Extract(stage);
            if (existing)
            {
                using (var current = new ServiceController(Name))
                    restart = current.Status != ServiceControllerStatus.Stopped && current.Status != ServiceControllerStatus.StopPending;
                Stop();
                MoveStopped(dest, backup);
                moved = true;
            }
            Directory.Move(stage, dest);
            replaced = true;
            if (!existing)
            {
                string display = sensors ? "Stability Checker Sensors" : "Stability Checker Power";
                string description = sensors ? "Read-only hardware telemetry for the installing account while Stability Checker is open."
                    : "Local CPU power limits for the installing account. Startup limits are opt-in.";
                Sc("create " + Name + " binPath= \"" + image.Replace("\"", "\\\"") +
                    "\" start= demand depend= PawnIO DisplayName= \"" + display + "\"");
                created = true;
                Sc("privs " + Name + " SeChangeNotifyPrivilege");
                Sc("description " + Name + " \"" + description + "\"");
            }
            Validate(image);
            if (!existing || restart) Start();
            if (created) Sc("config " + Name + " start= auto");
        }
        catch (Exception original)
        {
            try
            {
                if (replaced && (created || existing)) Stop();
                if (created) Sc("delete " + Name);
                if (replaced) MoveStopped(dest, stage);
                if (moved) Directory.Move(backup, dest);
                if (restart) Start();
            }
            catch (Exception recovery)
            {
                throw new IOException(original.Message + "\nRecovery failed: " + recovery.Message +
                    "\nService folder: " + dest + (moved ? "\nPrevious files: " + backup : ""), recovery);
            }
            throw;
        }
        finally
        {
            // Remove only recognized payload files. Never recursively delete an
            // existing installation or unrelated files left by an earlier release.
            Cleanup(stage);
        }
        if (moved) Cleanup(backup);
    }

    static bool IsLink(string path) { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }

    void Validate(string image)
    {
        using (var key = Registry.LocalMachine.OpenSubKey(Key))
        {
            var privileges = key.GetValue("RequiredPrivileges") as string[];
            var dependencies = key.GetValue("DependOnService") as string[];
            if (!string.Equals(key.GetValue("ImagePath") as string, image, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(key.GetValue("ObjectName") as string, "LocalSystem", StringComparison.OrdinalIgnoreCase) ||
                privileges == null || privileges.Length != 1 || privileges[0] != "SeChangeNotifyPrivilege" ||
                dependencies == null || dependencies.Length != 1 || dependencies[0] != "PawnIO")
                throw new InvalidOperationException("This service belongs to another account or has an unexpected configuration.");
        }
    }

    static void Sc(string args)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "sc.exe"), args)
            { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Environment.SystemDirectory };
        using (var sc = Process.Start(start))
        {
            sc.WaitForExit();
            if (sc.ExitCode != 0) throw new IOException("Windows service configuration failed (" + sc.ExitCode + ").");
        }
    }

    static void MoveStopped(string source, string destination)
    {
        // SCM can report Stopped while the old process still holds a DLL.
        for (int attempt = 0; ; attempt++)
        {
            try { Directory.Move(source, destination); return; }
            catch (IOException) { if (attempt >= 30) throw; }
            catch (UnauthorizedAccessException) { if (attempt >= 30) throw; }
            System.Threading.Thread.Sleep(100);
        }
    }

    static void WaitForStable(ServiceController service)
    {
        for (int i = 0; i < 200; i++)
        {
            service.Refresh();
            if (service.Status != ServiceControllerStatus.StopPending &&
                service.Status != ServiceControllerStatus.StartPending) return;
            System.Threading.Thread.Sleep(100);
        }
        throw new IOException("Windows has not finished starting or stopping the service.");
    }

    void Stop()
    {
        using (var svc = new ServiceController(Name))
        {
            WaitForStable(svc);
            if (svc.Status == ServiceControllerStatus.Stopped) return;
            svc.Stop();
            svc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(20));
        }
    }
    void Start()
    {
        using (var svc = new ServiceController(Name))
        {
            WaitForStable(svc);
            if (svc.Status == ServiceControllerStatus.Running) return;
            svc.Start();
            svc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(20));
        }
    }

    static void VerifyArchive()
    {
        using (var payload = Setup.Resource("Service.zip"))
            if (Setup.Hash(payload) != Build.ServiceHash) throw new InvalidDataException("Invalid service payload.");
    }
    internal static void VerifyPayload() { VerifyArchive(); Extract(null); }
    static void Extract(string stage)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var zip = new ZipArchive(Setup.Resource("Service.zip")))
        {
            foreach (var entry in zip.Entries)
            {
                var name = entry.FullName;
                if (name != Path.GetFileName(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                    name.EndsWith(".") || name.EndsWith(" ") || !names.Add(name))
                    throw new InvalidDataException("Invalid service package.");
                using (var input = entry.Open())
                using (var output = stage == null ? Stream.Null : new FileStream(Path.Combine(stage, name), FileMode.CreateNew, FileAccess.Write))
                    input.CopyTo(output);
            }
        }
        foreach (var name in new[] { Exe, Payload + ".dll", Payload + ".runtimeconfig.json", Payload + ".deps.json", "LibreHardwareMonitorLib.dll",
            "hostfxr.dll", "coreclr.dll", "System.ServiceProcess.ServiceController.dll", "PawnIO.Modules.LICENSE" })
            if (!names.Contains(name)) throw new InvalidDataException("Incomplete service package.");
    }

    static void Cleanup(string folder)
    {
        try
        {
            if (!Directory.Exists(folder) || IsLink(folder)) return;
            using (var zip = new ZipArchive(Setup.Resource("Service.zip")))
                foreach (var entry in zip.Entries)
                {
                    if (entry.FullName != Path.GetFileName(entry.FullName)) continue;
                    string path = Path.Combine(folder, entry.FullName);
                    if (File.Exists(path) && !IsLink(path)) File.Delete(path);
                }
            Directory.Delete(folder, false);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
