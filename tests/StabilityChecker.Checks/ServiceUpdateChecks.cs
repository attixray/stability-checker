using System.Security.Cryptography;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using StabilityChecker.Desktop;

static class ServiceUpdateChecks
{
    internal static void Run(string root)
    {
        static void Assert(bool ok, string description)
        {
            if (!ok) throw new Exception(description);
        }
        const string sid = "S-1-5-21-1-2-3-1001";
        string exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "StabilityChecker.SensorService", "StabilityChecker.PowerService.exe");
        string image = $"\"{exe}\" {sid} --sensors";
        bool NeedsUpdate(string? command, string? version) =>
            SensorServiceUpdate.NeedsUpdate(command, sid, version, new Version(1, 0, 25, 0));
        Assert(NeedsUpdate(image, null) && NeedsUpdate(image, "1.0.24.0"), "Update legacy and older sensors");
        Assert(!NeedsUpdate(null, null) && !NeedsUpdate(image.Replace(sid, sid + "2"), null) &&
            !NeedsUpdate(image.Replace(" --sensors", ""), null) && !NeedsUpdate(image, "1.0.25.0") &&
            !NeedsUpdate(image, "1.0.26.0") && !NeedsUpdate(image, "invalid"), "Ignore absent, foreign and current services");

        string file = Path.Combine(root, "dummy.bin");
        byte[] bytes = [1, 2, 3];
        File.WriteAllBytes(file, bytes);
        var digest = Convert.ToHexString(SHA256.HashData(bytes));
        int launches = 0;
        string? staged = null;
        int Simulate(string path)
        {
            launches++;
            staged = path;
            Assert(File.ReadAllBytes(path).SequenceEqual(bytes), "Exact staged installer");
            try { using var write = File.OpenWrite(path); throw new Exception("Staged installer is writable"); }
            catch (IOException) { }
            return 7;
        }
        Assert(SensorServiceUpdate.RunVerified(file, digest, Simulate) == 7 &&
            launches == 1 && !File.Exists(staged), "Propagate exit result and clean up");
        File.AppendAllText(file, "changed");
        try
        {
            SensorServiceUpdate.RunVerified(file, digest, Simulate);
            throw new Exception("Accepted mismatched installer");
        }
        catch (InvalidDataException) { }
        Assert(launches == 1, "Reject damaged files before approval");
        Console.WriteLine("OK  Sensor package integrity and version checks");

        // The real dashboard, with an isolated recorder and no Windows changes.
        bool pending = false;
        int calls = 0;
        var result = new TaskCompletionSource<string>();
        using var store = new SensorStore(Path.Combine(root, "empty.sqlite"), readOnly: true);
        var dashboard = new Dashboard(store, new Settings(CloseToTray: false) { SensorOfferSeen = true })
        {
            SensorUpdatePending = () => pending,
            ApplySensorUpdate = () => { calls++; return result.Task; },
            SendPowerRequest = _ => throw new Exception("Unexpected power request")
        };
        bool Has(string text) => dashboard.GetVisualDescendants().OfType<TextBlock>().Any(x => x.Text == text);
        dashboard.FinishSensorUpdate().GetAwaiter().GetResult();
        Assert(!dashboard.IsVisible && calls == 0, "No service means no approval");
        pending = true;
        dashboard.Show();
        Dispatcher.UIThread.RunJobs();
        Assert(calls == 0, "Normal startup is inert");
        var update = dashboard.FinishSensorUpdate();
        dashboard.FinishSensorUpdate().GetAwaiter().GetResult();
        Assert(calls == 1, "One approval per update");
        result.SetResult("Cancelled");
        Dispatcher.UIThread.RunJobs();
        Assert(update.IsCompletedSuccessfully && Has("Update service") && Has("Cancelled"), "Retry after cancellation");
        result = new();
        update = dashboard.FinishSensorUpdate();
        pending = false;
        result.SetResult("Updated");
        Dispatcher.UIThread.RunJobs();
        Assert(update.IsCompletedSuccessfully && calls == 2 && !Has("Update service") && Has("Updated"),
            "Retry succeeds and removes the service action");
        dashboard.Close();
        Console.WriteLine("OK  Sensor upgrade eligibility, installer digest, cancellation, retry and ordinary launch");
    }
}
