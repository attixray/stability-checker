using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Win32;

namespace StabilityChecker.Desktop;

// Only the built-in recorder connects. The service receives no requests,
// settings, paths or executable content from the desktop.
sealed class SensorConnection : IDisposable
{
    internal const string Key = @"SYSTEM\CurrentControlSet\Services\StabilityCheckerSensors";
    internal static bool Installed
    {
        get
        {
            try { using var key = Registry.LocalMachine.OpenSubKey(Key); return key != null; }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
            { return false; }
        }
    }

    sealed record Snapshot(long Time, Dictionary<string, double> Data, string Report);
    static volatile Snapshot? latest;
    static Snapshot? Fresh
    {
        get
        {
            var sample = latest;
            return sample != null && DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - sample.Time is >= 0 and <= 3000
                ? sample : null;
        }
    }

    internal static bool Active => Fresh != null;
    internal static string? Report => Fresh?.Report;
    readonly CancellationTokenSource stop = new();
    Task? reader;

    long nextProbe;
    void ConnectIfInstalled()
    {
        if (reader is { IsCompleted: false } || Advanced.Manual || Environment.TickCount64 < nextProbe) return;
        nextProbe = Environment.TickCount64 + 5000;
        if (Installed) reader = Task.Run(() => MonitorAsync(stop.Token));
    }

    static async Task MonitorAsync(CancellationToken token)
    {
        var board = BoardIdentity.Read();
        var catalog = ProfileFiles.Load();
        string expected = catalog.ExpectedChips(board);
        while (!token.IsCancellationRequested && !Advanced.Manual)
        {
            try
            {
                using var pipe = new NamedPipeClientStream(".", SensorFrame.Pipe, PipeAccessRights.Read,
                    PipeOptions.Asynchronous, TokenImpersonationLevel.Anonymous, HandleInheritability.None);
                await pipe.ConnectAsync(2000, token);
                var owner = pipe.GetAccessControl().GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
                if (owner?.IsWellKnown(WellKnownSidType.LocalSystemSid) != true) throw new UnauthorizedAccessException();
                var header = new byte[4];
                while (!token.IsCancellationRequested && !Advanced.Manual)
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(12));
                    await pipe.ReadExactlyAsync(header, timeout.Token);
                    int size = BitConverter.ToInt32(header);
                    if (size is < 2 or > SensorFrame.MaximumSize) throw new InvalidDataException();
                    var payload = new byte[size];
                    await pipe.ReadExactlyAsync(payload, timeout.Token);
                    var frame = JsonSerializer.Deserialize<SensorFrame>(payload) ?? throw new InvalidDataException();
                    Dictionary<string, double> data = [];
                    var scan = new BoardScan(board, catalog);
                    scan.Report.Note("Source: Windows sensor service");
                    if (expected.Length > 0) scan.Report.Note("Catalog controllers: " + expected);
                    scan.Apply(frame, data);
                    latest = new(frame.Time, data, scan.Report.ToString());
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or TimeoutException or
                UnauthorizedAccessException or OperationCanceledException or JsonException) { }
            await Task.Delay(1500, token);
        }
    }

    internal void Read(Dictionary<string, double> readings)
    {
        ConnectIfInstalled();
        if (reader == null || Advanced.Manual || Fresh is not { } sample) return;
        foreach (var (key, value) in sample.Data) readings.TryAdd(key, value);
    }

    public void Dispose()
    {
        stop.Cancel();
        try { reader?.GetAwaiter().GetResult(); }
        catch (OperationCanceledException) { }
        stop.Dispose();
        latest = null;
    }
}
