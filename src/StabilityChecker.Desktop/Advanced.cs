using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using LibreHardwareMonitor.Hardware;
using Microsoft.Win32;

namespace StabilityChecker.Desktop;

// Optional for the built-in recorder. No driver is installed or elevated
// reader started implicitly. An external SQLite reader never needs elevation.
static class Advanced
{
    internal const string DriverHash = "1F519A22E47187F70A1379A48CA604981C4FCF694F4E65B734AAA74A9FBA3032";
    const string DriverUrl = "https://github.com/namazso/PawnIO.Setup/releases/download/2.2.0/PawnIO_setup.exe";
    static readonly Guid session = Guid.NewGuid();
    static Process? child;
    internal static string? DriverVersion => Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO",
        "DisplayVersion", null) as string;
    public static bool Active => child is { HasExited: false };
    static string Name(Guid id) => @"Local\StabilityChecker.Readings." + id.ToString("N");
    public static async Task<string> StartAsync(bool external)
    {
        if (DriverVersion == null)
        {
            var temp = Directory.CreateTempSubdirectory("StabilityChecker-");
            string path = Path.Combine(temp.FullName, "PawnIO_setup.exe");
            try
            {
                using var client = new System.Net.Http.HttpClient { MaxResponseContentBufferSize = 8 * 1024 * 1024 };
                var setup = await client.GetByteArrayAsync(DriverUrl);
                if (Convert.ToHexString(SHA256.HashData(setup)) != DriverHash) return "Driver verification failed.";
                await File.WriteAllBytesAsync(path, setup);
                using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (Convert.ToHexString(SHA256.HashData(file)) != DriverHash) return "Driver verification failed.";
                using var installer = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, Verb = "runas" });
                if (installer == null) return "Setup did not open.";
                await installer.WaitForExitAsync();
            }
            catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException)
            { return "Could not download PawnIO. Check your connection."; }
            finally
            {
                try { File.Delete(path); temp.Delete(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            return DriverVersion == null ? "Driver not installed." : external ? "PawnIO installed. Check the background recorder." : "PawnIO installed. Select Enable sensors to continue.";
        }
        if (external) return "Sensors are provided by the external recorder.";
        if (Active) return "Sensor reader already running.";
        child = Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
        {
            Verb = "runas",
            UseShellExecute = true,
            Arguments = $"--sensor-reader {Environment.ProcessId} {session:N}",
            WorkingDirectory = AppContext.BaseDirectory
        });
        return child == null ? "Reader could not start." : "Requested hardware access for this session.";
    }
    internal static int RunReader(string pid, string token)
    {
        if (!int.TryParse(pid, out var id) || !Guid.TryParseExact(token, "N", out var key)) return 3;
        if (!new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator)) return 4;
        using var owner = Process.GetProcessById(id);
        if (owner.SessionId != Process.GetCurrentProcess().SessionId ||
            !string.Equals(owner.MainModule?.FileName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)) return 5;
        using var map = MemoryMappedFile.CreateNew(Name(key), 8192);
        using var view = map.CreateViewAccessor();
        var sensors = new Computer { IsCpuEnabled = true, IsMotherboardEnabled = true };
        try
        {
            sensors.Open(); int seq = 0;
            while (!owner.HasExited)
            {
                Dictionary<string, double> data = [];
                foreach (var hw in sensors.Hardware) NativeRecorder.Collect(hw, data);
                var bytes = JsonSerializer.SerializeToUtf8Bytes(data);
                if (bytes.Length > 8176) return 6;
                view.Write(0, ++seq); Thread.MemoryBarrier();
                view.Write(4, bytes.Length);
                view.Write(8, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                view.WriteArray(16, bytes, 0, bytes.Length);
                Thread.MemoryBarrier(); view.Write(0, ++seq);
                if (owner.WaitForExit(970)) break;
            }
        }
        finally { sensors.Close(); }
        return 0;
    }
    internal static void Read(Dictionary<string, double> d)
    {
        if (!Active) return;
        try
        {
            using var map = MemoryMappedFile.OpenExisting(Name(session), MemoryMappedFileRights.Read);
            using var view = map.CreateViewAccessor(0, 8192, MemoryMappedFileAccess.Read);
            int begin = view.ReadInt32(0);
            if (begin == 0 || begin % 2 != 0) return;
            int n = view.ReadInt32(4);
            var age = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - view.ReadInt64(8);
            if (n is < 2 or > 8176 || age is < 0 or > 3000) return;
            var bytes = new byte[n]; view.ReadArray(16, bytes, 0, n);
            Thread.MemoryBarrier(); if (view.ReadInt32(0) != begin) return;
            foreach (var pair in JsonSerializer.Deserialize<Dictionary<string, double>>(bytes) ?? [])
                if (Samples.Keys.Contains(pair.Key) && double.IsFinite(pair.Value)) d.TryAdd(pair.Key, pair.Value);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
    }
}
