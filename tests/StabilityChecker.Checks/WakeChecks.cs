using StabilityChecker.Desktop;

static class WakeChecks
{
    internal static void Run()
    {
        static void Assert(bool ok, string description)
        {
            if (!ok) throw new Exception(description);
        }
        var readings = new Dictionary<string, double>();
        ulong raw = PowerLimits.Enable | (150 * 8 + 1) | (200UL * 8 << 32);
        PackageRegister.Record(readings, 2, raw);
        Assert(readings.Count == 0, "Unknown units do not produce guessed readings");
        PackageRegister.Record(readings, 3, raw & ~(1UL << 47));
        Assert(readings.Count == 1 && readings[PackageRegister.PL1] == 150.125, "Only enabled limits are reported");
        PackageRegister.Record(readings, 3, raw | PowerLimits.Lock);
        Assert(readings[PackageRegister.PL2] == 200, "Locked limits are readable");

        const int boot = 27;
        var profile = new LimitRequest(LimitAction.EnableBoot, 150, 200);
        ulong baseline = PowerLimits.Encode(raw, 218, 241);
        ulong applied = PowerLimits.Encode(baseline, 150, 200);
        var originalState = new PowerOverride(boot, baseline & PowerLimits.Fields, applied & PowerLimits.Fields);
        PowerOverride? state = originalState;
        int writes = 0, calls = 0;
        ulong hardware = baseline ^ (1UL << 18);
        bool ignoreWrite = false;
        LimitReply Execute(LimitRequest request, bool resume)
        {
            calls++;
            if (request.Action == LimitAction.Read) return new(PowerLimits.Pack(hardware), 3, hardware);
            Assert(resume && request.Action == LimitAction.Apply, "Guard every resume write");
            return PowerOverride.Change(request, 3, hardware, boot, state, value => state = value, () => hardware,
                value => { writes++; if (!ignoreWrite) hardware = value; }, resume);
        }
        Assert(WakeCheck.Run(null, Execute) == null && WakeCheck.Run(new(LimitAction.DisableBoot), Execute) == null &&
            calls == 0, "No wake activity with startup disabled");
        Assert(WakeCheck.Run(profile, Execute)?.Status == WakeStatus.Reapplied && writes == 1 &&
            hardware == (applied ^ (1UL << 18)) && state == originalState, "Reapply after a verified reset, preserve Tau");
        Assert(WakeCheck.Run(profile, Execute)?.Status == WakeStatus.Matched && writes == 1, "Duplicate wake is inert");
        hardware = PowerLimits.Encode(hardware, 150, 213);
        Assert(WakeCheck.Run(profile, Execute)?.Status == WakeStatus.Skipped && writes == 1 && state == originalState,
            "Never override another controller");
        hardware = baseline | PowerLimits.Lock;
        Assert(WakeCheck.Run(profile, Execute)?.Status == WakeStatus.Skipped && writes == 1, "No writes on lock");
        hardware = baseline;
        foreach (var missing in new PowerOverride?[] { null, originalState with { Boot = boot - 1 },
            originalState with { Pending = 123 }, originalState with { Applied = 42 } })
        {
            state = missing;
            Assert(WakeCheck.Run(profile, Execute)?.Status == WakeStatus.Skipped && writes == 1 && state == missing,
                "Missing, incomplete, stale or unrelated rollback data");
        }
        state = originalState;
        ignoreWrite = true;
        Assert(WakeCheck.Run(profile, Execute)?.Status == WakeStatus.Failed && writes == 2,
            "A failed readback cannot be reported as a successful wake");
        Console.WriteLine("OK  PL1/PL2 telemetry, verified wake recovery, locked, disabled, stale and external limits");
    }
}
