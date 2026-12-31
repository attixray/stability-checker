using StabilityChecker.Desktop;

internal sealed record WakeCheck(WakeStatus Status, string Message)
{
    internal static WakeCheck? Run(LimitRequest? profile, Func<LimitRequest, bool, LimitReply> execute)
    {
        if (profile is not { Valid: true, Action: LimitAction.EnableBoot } saved) return null;
        var before = execute(new(LimitAction.Read), false);
        int desired = saved.PL1 * 8 | (saved.PL2 * 8 << 15);
        string actual = PowerLimits.Describe(before.Code);
        if (before.Code < 0) return new(WakeStatus.Failed, actual);
        if ((before.Code & ~(1 << 30)) == desired) return new(WakeStatus.Matched, "Profile active. " + actual);
        if ((before.Code & (1 << 30)) != 0) return new(WakeStatus.Skipped, "Locked. " + actual);

        // The resume-only guard checks the protected rollback record against
        // fresh hardware inside the same verified write path as manual Apply.
        var after = execute(saved with { Action = LimitAction.Apply }, true);
        if (after.Code == desired)
            return new(WakeStatus.Reapplied, "Profile verified. " + actual + " → " + PowerLimits.Describe(after.Code));
        return new(after.Code is -9 or -10 ? WakeStatus.Skipped : WakeStatus.Failed,
            actual + " · " + PowerLimits.Describe(after.Code));
    }
}
