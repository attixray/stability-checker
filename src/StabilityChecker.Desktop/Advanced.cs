using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using LibreHardwareMonitor.Hardware;
using Microsoft.Win32;

namespace StabilityChecker.Desktop;

sealed class BoardDiscovery(long start)
{
    const int MaxRetries = 3;
    int attempts;
    long next = start + 1000;

    internal bool ShouldRetry(long now)
    {
        if (attempts == MaxRetries || now < next) return false;
        attempts++;
        next = now + 1000 * (attempts + 1);
        return true;
    }

    internal string Status(bool complete) =>
        $"Super I/O readings: {(complete ? "ready" : "missing or incomplete")}. Discovery retries: {attempts}/{MaxRetries}.";
}

// Optional for the built-in recorder. No driver is installed or elevated
// reader started implicitly. An external SQLite reader never needs elevation.
static class Advanced
{
    internal const string DriverHash = "1F519A22E47187F70A1379A48CA604981C4FCF694F4E65B734AAA74A9FBA3032";
    const string DriverUrl = "https://github.com/namazso/PawnIO.Setup/releases/download/2.2.0/PawnIO_setup.exe";
    const int ReadingOffset = 16, ReadingCapacity = 65536;
    const int ReportLengthOffset = ReadingOffset + ReadingCapacity;
    const int ReportOffset = ReportLengthOffset + sizeof(int);
    const int Capacity = ReportOffset + SensorReport.MaximumBytes;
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
        using var map = MemoryMappedFile.CreateNew(Name(key), Capacity);
        using var view = map.CreateViewAccessor();
        var board = BoardIdentity.Read();
        var catalog = ProfileFiles.Load();
        var sensors = new Computer { IsCpuEnabled = true };
        try
        {
            sensors.Open();
            string? openError = null;
            void OpenBoard()
            {
                try
                {
                    sensors.IsMotherboardEnabled = false;
                    sensors.IsMotherboardEnabled = true;
                    openError = null;
                }
                catch (Exception ex) { openError = ex.GetType().Name; }
            }
            OpenBoard();
            int seq = 0;
            var discovery = new BoardDiscovery(Environment.TickCount64);
            string? lpc = null;
            while (!owner.HasExited)
            {
                Dictionary<string, double> data = [];
                var scan = new BoardScan(board, catalog);
                NativeRecorder.Collect(sensors.Hardware, data, scan);
                var report = scan.Report;
                if (openError != null) report.Note($"Board initialization error: {openError}");
                if (!scan.Complete)
                {
                    if (lpc == null)
                    {
                        try
                        {
                            var motherboard = sensors.Hardware.FirstOrDefault(h => h.HardwareType == HardwareType.Motherboard);
                            lpc = SensorReport.LpcErrors(motherboard?.GetReport());
                        }
                        catch (Exception ex) { lpc = "LPC diagnostics unavailable: " + ex.GetType().Name; }
                    }
                    report.Note(lpc);
                    if (discovery.ShouldRetry(Environment.TickCount64))
                    {
                        OpenBoard();
                        lpc = null;
                    }
                }
                report.Discovery = discovery.Status(scan.Complete);
                byte[] diagnostic = Encoding.UTF8.GetBytes(report.ToString());
                var bytes = JsonSerializer.SerializeToUtf8Bytes(data);
                if (bytes.Length > ReadingCapacity || diagnostic.Length > SensorReport.MaximumBytes) return 6;
                view.Write(0, ++seq); Thread.MemoryBarrier();
                view.Write(4, bytes.Length);
                view.Write(8, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                view.WriteArray(ReadingOffset, bytes, 0, bytes.Length);
                view.Write(ReportLengthOffset, diagnostic.Length);
                view.WriteArray(ReportOffset, diagnostic, 0, diagnostic.Length);
                Thread.MemoryBarrier(); view.Write(0, ++seq);
                if (owner.WaitForExit(970)) break;
            }
        }
        finally { sensors.Close(); }
        return 0;
    }
    internal static string? ReadReport()
    {
        var bytes = ReadPayload(ReportLengthOffset, ReportOffset, SensorReport.MaximumBytes);
        return bytes == null ? null : Encoding.UTF8.GetString(bytes);
    }

    internal static void Read(Dictionary<string, double> readings)
    {
        var bytes = ReadPayload(4, ReadingOffset, ReadingCapacity);
        if (bytes == null) return;
        try
        {
            foreach (var pair in JsonSerializer.Deserialize<Dictionary<string, double>>(bytes) ?? [])
                if (Signal.Parse(pair.Key) != null && double.IsFinite(pair.Value)) readings.TryAdd(pair.Key, pair.Value);
        }
        catch (JsonException) { }
    }

    static byte[]? ReadPayload(int lengthOffset, int offset, int limit)
    {
        if (!Active) return null;
        try
        {
            using var map = MemoryMappedFile.OpenExisting(Name(session), MemoryMappedFileRights.Read);
            using var view = map.CreateViewAccessor(0, Capacity, MemoryMappedFileAccess.Read);
            int begin = view.ReadInt32(0);
            if (begin == 0 || begin % 2 != 0) return null;
            int n = view.ReadInt32(lengthOffset);
            var age = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - view.ReadInt64(8);
            if (n < 2 || n > limit || age is < 0 or > 3000) return null;
            var bytes = new byte[n];
            view.ReadArray(offset, bytes, 0, n);
            Thread.MemoryBarrier();
            return view.ReadInt32(0) == begin ? bytes : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

}
