using System.IO.Pipes;
using System.Text.Json;
using Microsoft.Win32;
using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ServiceProcess;
using StabilityChecker.Desktop;

sealed class PowerService : ServiceBase
{
    readonly CancellationTokenSource stop = new();
    readonly SecurityIdentifier account;
    NamedPipeServerStream? listener;
    Task? loop;
    readonly bool sensors;
    readonly object powerGate = new();
    int wakeGeneration;

    static void Main(string[] args)
    {
        if (!WindowsIdentity.GetCurrent().IsSystem || args is not ([_] or [_, "--sensors"])) return;
        var sid = new SecurityIdentifier(args[0]);
        if (!sid.IsAccountSid()) return;
        using var service = new PowerService(sid, args.Length == 2);
        Run(service);
    }

    PowerService(SecurityIdentifier sid, bool sensors)
    {
        this.sensors = sensors;
        CanHandlePowerEvent = !sensors;
        ServiceName = sensors ? "StabilityCheckerSensors" : "StabilityCheckerPower";
        account = sid;
    }

    protected override void OnStart(string[] args)
    {
        // Only this Windows account and SYSTEM, never a network logon.
        // ReadWrite excludes CreateNewInstance. Keep one server handle for the service lifetime.
        var security = new PipeSecurity();
        security.SetAccessRuleProtection(true, false);
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        security.SetOwner(system);
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
            PipeAccessRights.FullControl, AccessControlType.Deny));
        security.AddAccessRule(new PipeAccessRule(system, PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(account, sensors ? PipeAccessRights.Read : PipeAccessRights.ReadWrite, AccessControlType.Allow));
        if (sensors)
        {
            listener = NamedPipeServerStreamAcl.Create(SensorFrame.Pipe, PipeDirection.Out, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance, 0, SensorFrame.MaximumSize, security);
            loop = StreamSensors(listener, stop.Token);
            return;
        }
        listener = NamedPipeServerStreamAcl.Create(LimitRequest.Pipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance, 512, 512, security);
        // Apply exactly once per service start, before accepting requests.
        // Installation starts with an empty profile. A saved change takes effect next start.
        try
        {
            if (LimitRequest.LoadBootProfile() is { } saved)
            {
                var result = PowerHardware.Execute(saved with { Action = LimitAction.Apply });
                bool verified = result.Code == ((saved.PL1 * 8) | (saved.PL2 * 8 << 15));
                LogStart(verified ? "Boot profile verified. " + PowerLimits.Describe(result.Code)
                    : "Could not apply boot profile. " + PowerLimits.Describe(result.Code), verified);
            }
        }
        catch { LogStart("Boot profile could not be verified.", false); }
        loop = ServeAsync(listener, stop.Token);
    }

    static async Task StreamSensors(NamedPipeServerStream pipe, CancellationToken stopping)
    {
        while (!stopping.IsCancellationRequested)
        {
            await pipe.WaitForConnectionAsync(stopping);
            try
            {
                using var source = new SensorSource();
                source.Start();
                while (!stopping.IsCancellationRequested)
                {
                    long start = Environment.TickCount64;
                    byte[] data = JsonSerializer.SerializeToUtf8Bytes(source.Read());
                    if (data.Length > SensorFrame.MaximumSize) throw new InvalidDataException();
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopping);
                    timeout.CancelAfter(TimeSpan.FromSeconds(4));
                    await pipe.WriteAsync(BitConverter.GetBytes(data.Length), timeout.Token);
                    await pipe.WriteAsync(data, timeout.Token);
                    await Task.Delay((int)Math.Max(100, 1000 - (Environment.TickCount64 - start)), stopping);
                }
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException) { }
            catch (Exception ex) { LogStart("Sensor reader failed: " + ex.GetType().Name, false); }
            finally
            {
                try { pipe.Disconnect(); } catch (IOException) { }
            }
        }
    }

    static void LogStart(string message, bool ok)
    {
        try
        {
            System.Diagnostics.EventLog.WriteEntry("StabilityCheckerPower", message,
                ok ? EventLogEntryType.Information : EventLogEntryType.Warning, ok ? 101 : 102);
        }
        catch { /* Logging must not interrupt manual operation. */ }
    }

    static LimitReply Handle(LimitRequest request)
    {
        if (!request.Valid) return new(-4);
        if (request.Action == LimitAction.EnableBoot && !CpuRange.Current.Allows(request.PL1, request.PL2)) return new(-4);
        if (request.Action is LimitAction.Read or LimitAction.Apply) return PowerHardware.Execute(request);
        if (request.Action == LimitAction.Restore)
        {
            // Stop reapplying the override, even if firmware prevents a live restore.
            if (Handle(new LimitRequest(LimitAction.DisableBoot)) != LimitReply.ProfileSaved) return new(-8);
            return PowerHardware.Execute(request);
        }
        using var key = Registry.LocalMachine.CreateSubKey(LimitRequest.Parameters, true);
        if (request.Action == LimitAction.EnableBoot)
            key.SetValue(LimitRequest.ValueName, request.Encode(), RegistryValueKind.Binary);
        else if (request.Action == LimitAction.DisableBoot) key.DeleteValue(LimitRequest.ValueName, false);
        else return new(-4);
        key.Flush();
        LimitRequest? expected = request.Action == LimitAction.EnableBoot ? request : null;
        return LimitRequest.LoadBootProfile() == expected ? LimitReply.ProfileSaved : new(-8);
    }

    // ResumeAutomatic also arrives on unattended wakes. The later
    // ResumeSuspend notification after user input is for the same wake.
    protected override bool OnPowerEvent(PowerBroadcastStatus status)
    {
        if (!sensors && status is PowerBroadcastStatus.Suspend or PowerBroadcastStatus.ResumeAutomatic or PowerBroadcastStatus.ResumeCritical)
        {
            int generation = Interlocked.Increment(ref wakeGeneration);
            if (status != PowerBroadcastStatus.Suspend)
                _ = CheckAfterWake(generation, stop.Token);
        }
        return true;
    }

    async Task CheckAfterWake(int generation, CancellationToken token)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(3), token).ConfigureAwait(false);
            lock (powerGate)
            {
                if (token.IsCancellationRequested || generation != Volatile.Read(ref wakeGeneration)) return;
                var result = WakeCheck.Run(LimitRequest.LoadBootProfile(), PowerHardware.Execute);
                if (result != null) ReportWake(result);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { ReportWake(new(WakeStatus.Failed, "Check failed: " + ex.GetType().Name)); }
    }

    static void ReportWake(WakeCheck result)
    {
        LogStart("Resume: " + result.Message, result.Status is WakeStatus.Matched or WakeStatus.Reapplied);
        try
        {
            using var parameters = Registry.LocalMachine.CreateSubKey(LimitRequest.Parameters, true);
            using var key = parameters.CreateSubKey("CurrentBoot", true, RegistryOptions.Volatile);
            key.SetValue(PackageRegister.WakeKey, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 10 +
                (int)result.Status, RegistryValueKind.QWord);
        }
        catch (Exception) { LogStart("Cannot publish resume result to the recorder.", false); }
    }

    async Task ServeAsync(NamedPipeServerStream pipe, CancellationToken stopping)
    {
        while (!stopping.IsCancellationRequested)
        {
            await pipe.WaitForConnectionAsync(stopping);
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopping);
                timeout.CancelAfter(TimeSpan.FromSeconds(3));
                var bytes = new byte[LimitRequest.Size];
                await pipe.ReadExactlyAsync(bytes, timeout.Token);
                timeout.Token.ThrowIfCancellationRequested();
                LimitReply result;
                if (!LimitRequest.TryParse(bytes, out var request)) result = new(-4);
                else
                {
                    try { lock (powerGate) { stopping.ThrowIfCancellationRequested(); result = Handle(request); } }
                    catch (Exception) { result = new(-2); }
                }
                timeout.CancelAfter(TimeSpan.FromSeconds(2));
                await pipe.WriteAsync(result.Encode(), timeout.Token);
                // Wait for consumption before disconnecting. Never block on an unbounded drain.
                _ = await pipe.ReadAsync(bytes.AsMemory(0, 1), timeout.Token);
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException) { }
            finally
            {
                try { pipe.Disconnect(); } catch (IOException) { }
            }
        }
    }

    protected override void OnStop()
    {
        stop.Cancel();
        lock (powerGate) { } // Let an in-flight write finish verification before shutdown.
        try { loop?.GetAwaiter().GetResult(); }
        catch (OperationCanceledException) { }
        listener?.Dispose();
    }
}
