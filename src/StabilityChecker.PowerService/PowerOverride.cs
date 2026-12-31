using Microsoft.Win32;
using StabilityChecker.Desktop;

// Protected, per-boot rollback data. Only the two power fields are ever restored.
// A pending transition survives a service exit between the write and verification.
internal sealed record PowerOverride(int Boot, ulong Baseline, ulong Applied, ulong Pending = 0)
{
    internal static int CurrentBoot =>
        Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management\PrefetchParameters",
            "BootId", null) is int id ? id : throw new IOException("Boot identifier unavailable.");

    const string Name = "PowerOverrideV1";
    internal byte[] Encode()
    {
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        writer.Write(Boot);
        writer.Write(Baseline);
        writer.Write(Applied);
        writer.Write(Pending);
        return buffer.ToArray();
    }
    internal static PowerOverride? Decode(object? value, int boot)
    {
        if (value is not byte[] { Length: 28 } bytes || BitConverter.ToInt32(bytes) != boot) return null;
        var state = new PowerOverride(boot, BitConverter.ToUInt64(bytes, 4), BitConverter.ToUInt64(bytes, 12),
            BitConverter.ToUInt64(bytes, 20));
        if (((state.Baseline | state.Applied | state.Pending) & ~PowerLimits.Fields) != 0 ||
            state.Baseline == 0 || state.Applied == 0) return null;
        return state;
    }

    internal static LimitReply Execute(LimitRequest request, ulong units, ulong live, Func<ulong> read,
        Action<ulong> write, bool resume = false)
    {
        int boot = CurrentBoot;
        using var parameters = Registry.LocalMachine.CreateSubKey(LimitRequest.Parameters, true);
        using var key = parameters.CreateSubKey("CurrentBoot", true, RegistryOptions.Volatile);
        void Save(PowerOverride? state)
        {
            if (state == null) key.DeleteValue(Name, false);
            else key.SetValue(Name, state.Encode(), RegistryValueKind.Binary);
            if (Decode(key.GetValue(Name), boot) != state) throw new IOException("Rollback record not saved");
        }
        return Change(request, units, live, boot, Decode(key.GetValue(Name), boot), Save, read, write, resume);
    }

    internal static LimitReply Change(LimitRequest request, ulong units, ulong live, int boot, PowerOverride? state,
        Action<PowerOverride?> save, Func<ulong> read, Action<ulong> write, bool resume = false)
    {
        if (!request.Valid || request.Action is not (LimitAction.Apply or LimitAction.Restore)) return new(-4);
        LimitReply Report(ulong raw) => new(PowerLimits.Pack(raw), units, raw);
        if ((live & PowerLimits.Lock) != 0) return Report(live);
        if ((live & PowerLimits.Enable) != PowerLimits.Enable) return new(-3);
        ulong current = live & PowerLimits.Fields;
        bool restore = request.Action == LimitAction.Restore;
        if (state?.Boot != boot) state = null;
        if (resume)
        {
            if (restore) return new(-4);
            ulong desired = PowerLimits.Encode(live, request.PL1, request.PL2) & PowerLimits.Fields;
            if (current == desired) return Report(live);
            // Only reverse a reset to the exact pair saved before our first
            // change this boot. Never adopt another controller's pair on wake.
            if (state == null || state.Pending != 0) return new(-9);
            if (current != state.Baseline || desired != state.Applied) return new(-10);
        }
        if (state != null && current != state.Applied && (state.Pending == 0 || current != state.Pending) && current != state.Baseline)
        {
            // Another controller changed the pair. Never undo that controller's settings.
            if (restore) return new(-10);
            state = null;
        }
        if (restore && state == null) return new(-9);
        ulong baseline = state?.Baseline ?? current;
        ulong target = restore ? (live & ~PowerLimits.Fields) | baseline :
            PowerLimits.Encode(live, request.PL1, request.PL2);
        if (target != live)
        {
            if (read() != live) return new(-5);
            save(new(boot, baseline, current, target & PowerLimits.Fields));
            // If the final compare fails, we have not touched the CPU. Leaving our
            // pending target here could later claim a different controller's change.
            bool unchanged;
            try { unchanged = read() == live; }
            catch { save(state); throw; }
            if (!unchanged) { save(state); return new(-5); }
            try
            {
                write(target);
                if (read() != target) return new(-5);
            }
            catch { return new(-5); }
        }
        if (restore || target != live)
            save(restore || (target & PowerLimits.Fields) == baseline ? null : new(boot, baseline, target & PowerLimits.Fields));
        return Report(target);
    }
}
