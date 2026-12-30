using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Principal;
using Microsoft.Win32;

namespace StabilityChecker.Desktop;

// The release package contains a standalone .NET Framework installer. Its
// digest is compiled into the app. A development build has no installer.
static class SensorServiceUpdate
{
    const string Helper = "StabilityChecker.ServiceSetup.exe";
    static readonly string? Digest = typeof(Program).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .SingleOrDefault(a => a.Key == "ServiceInstallerSHA256")?.Value;
    static readonly Version Target = typeof(Program).Assembly.GetName().Version!;

    internal static bool NeedsUpdate(string? image, string sid, string? installed, Version target)
    {
        string exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "StabilityChecker.SensorService", "StabilityChecker.PowerService.exe");
        if (!string.Equals(image, $"\"{exe}\" {sid} --sensors", StringComparison.OrdinalIgnoreCase)) return false;
        // Through 1.0.24 the installer did not publish the version in HKLM.
        // The elevated helper checks the actual file version again before replacing it.
        return installed == null || (Version.TryParse(installed, out var current) && current < target);
    }

    internal static bool Pending()
    {
        if (Digest is not { Length: 64 }) return false;
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(SensorConnection.Key);
            using var user = WindowsIdentity.GetCurrent();
            return key != null && user.User is { } sid && NeedsUpdate(key.GetValue("ImagePath") as string,
                sid.Value, key.GetValue("StabilityCheckerVersion") as string, Target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        { return false; }
    }

    internal static int RunVerified(string source, string digest, Func<string, int> run)
    {
        var temp = Directory.CreateTempSubdirectory("StabilityChecker-");
        string path = Path.Combine(temp.FullName, Helper);
        try
        {
            // Copy only the pinned executable to a fresh directory. Hold the
            // verified copy open until Windows has finished running it.
            using (var input = File.OpenRead(source))
            using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                input.CopyTo(output);
            using var locked = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (Convert.ToHexString(SHA256.HashData(locked)) != digest)
                throw new InvalidDataException("Service installer verification failed.");
            return run(path);
        }
        finally
        {
            try { File.Delete(path); temp.Delete(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    static int RunElevated(string path)
    {
        using var user = WindowsIdentity.GetCurrent();
        using var process = Process.Start(new ProcessStartInfo(path, "--update-sensor-service " + user.User!.Value)
        {
            WorkingDirectory = Path.GetDirectoryName(path)!, UseShellExecute = true, Verb = "runas"
        }) ?? throw new IOException("Windows could not start service setup.");
        process.WaitForExit();
        return process.ExitCode;
    }

    internal static async Task<string> ApplyAsync()
    {
        if (!Pending()) return "No sensor service update is needed.";
        try
        {
            int exit = await Task.Run(() => RunVerified(Path.Combine(AppContext.BaseDirectory, Helper),
                Digest!, RunElevated));
            if (exit == 0)
            {
                using var key = Registry.LocalMachine.OpenSubKey(SensorConnection.Key);
                if (key?.GetValue("StabilityCheckerVersion") as string == Target.ToString())
                    return $"Sensor service updated to {Program.Version}.";
            }
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        { return "Service update cancelled. Retry in Settings."; }
        catch (InvalidDataException) { return "Invalid service package. Run the full installer."; }
        catch (Exception ex) when (ex is IOException or Win32Exception or UnauthorizedAccessException or
            System.Security.SecurityException or CryptographicException) { }
        return "Service update failed. Retry or run the full installer.";
    }
}
