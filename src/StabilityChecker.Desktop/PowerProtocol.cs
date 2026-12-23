using System.Buffers.Binary;
using Microsoft.Win32;

namespace StabilityChecker.Desktop;

internal enum LimitAction : byte { Read = 1, Apply = 2, EnableBoot = 3, DisableBoot = 4, Restore = 5 }

// One fixed-size request per connection. No addresses, paths, or variable payloads.
internal readonly record struct LimitRequest(LimitAction Action, int PL1 = 0, int PL2 = 0)
{
    internal const string Pipe = "StabilityChecker.Power.v1";
    internal const int Size = 8;
    internal bool Valid => Action switch
    {
        LimitAction.Read or LimitAction.DisableBoot or LimitAction.Restore => PL1 == 0 && PL2 == 0,
        LimitAction.Apply or LimitAction.EnableBoot => PowerLimits.Valid(PL1, PL2),
        _ => false
    };
    internal const string Parameters = @"SYSTEM\CurrentControlSet\Services\StabilityCheckerPower\Parameters";
    // The original boot profile was only offered on the 14700K.
    internal static string ValueName => CpuRange.Current.Model == "i7-14700K"
        ? "BootLimitsV1" : "BootLimitsV1-" + CpuRange.Current.Model;
    internal static LimitRequest? BootProfile(object? value) =>
        value is byte[] data && TryParse(data, out var saved) && saved.Action == LimitAction.EnableBoot
            ? saved : null;
    internal static LimitRequest? LoadBootProfile()
    {
        using var key = Registry.LocalMachine.OpenSubKey(Parameters);
        return BootProfile(key?.GetValue(ValueName));
    }
    internal byte[] Encode()
    {
        if (!Valid) throw new ArgumentOutOfRangeException();
        return [(byte)'S', (byte)'C', (byte)'P', 1, (byte)Action, (byte)PL1, (byte)PL2, 0];
    }
    internal static bool TryParse(ReadOnlySpan<byte> bytes, out LimitRequest request)
    {
        request = default;
        if (bytes.Length != Size || !bytes[..4].SequenceEqual("SCP\x01"u8) ||
            bytes[7] != 0) return false;
        request = new((LimitAction)bytes[4], bytes[5], bytes[6]);
        return request.Valid;
    }
}

internal readonly record struct LimitReply(int Code, ulong Units = 0, ulong Limits = 0)
{
    internal const int Size = 24;
    internal static readonly LimitReply ProfileSaved = new(-7);
    internal byte[] Encode()
    {
        byte[] bytes = new byte[Size];
        "SCP\x01"u8.CopyTo(bytes);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), Code);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(8), Units);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(16), Limits);
        return bytes;
    }
    internal static LimitReply Parse(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length != Size || !bytes[..4].SequenceEqual("SCP\x01"u8)) throw new InvalidDataException();
        var result = new LimitReply(BinaryPrimitives.ReadInt32LittleEndian(bytes[4..]),
            BinaryPrimitives.ReadUInt64LittleEndian(bytes[8..]), BinaryPrimitives.ReadUInt64LittleEndian(bytes[16..]));
        if (result.Code >= 0 && ((result.Units & 15) != 3 || PowerLimits.Pack(result.Limits) != result.Code))
            throw new InvalidDataException();
        return result;
    }
}
