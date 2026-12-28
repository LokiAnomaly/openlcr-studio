using System.Buffers.Binary;
using System.Globalization;

namespace OpenLcrGui.PcMode;

/// <summary>The settings stored on the tester. Codes are the same in PC-link v1 and v2.</summary>
public sealed record DeviceSettings(bool Buzzer, int AutoOff, int Continuity)
{
    public static readonly IReadOnlyList<string> AutoOffNames = ["30 seconds", "1 minute", "2 minutes", "5 minutes", "Never"];
    public static readonly IReadOnlyList<string> ContinuityNames = ["5 Ω", "10 Ω", "50 Ω", "100 Ω"];

    /// <summary>The continuity threshold in ohms.</summary>
    public int ThresholdOhms => Continuity switch { 0 => 5, 1 => 10, 2 => 50, _ => 100 };

    /// <summary>The payload of SETTINGS_SET. v1 pads it to 8 bytes; the reserved ones stay zero.</summary>
    public byte[] ToBytes(int protocol)
    {
        var bytes = new byte[protocol == 1 ? 8 : 3];
        (bytes[0], bytes[1], bytes[2]) = (Buzzer ? (byte)1 : (byte)0, (byte)AutoOff, (byte)Continuity);
        return bytes;
    }

    public static DeviceSettings Parse(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 3 || bytes[0] > 1 || bytes[1] >= AutoOffNames.Count || bytes[2] >= ContinuityNames.Count)
            throw new PcLinkException("The tester sent settings this version of the app does not understand.");
        return new(bytes[0] == 1, bytes[1], bytes[2]);
    }
}

/// <summary>Read-only values from DIAG_GET, and from CAL_GET in v1.</summary>
public static class Diagnostics
{
    public static IReadOnlyList<Reading> Parse(byte[] reply)
    {
        Require(reply, 9);
        return [Battery(reply), Switch((reply[3] & 1) != 0)];
    }

    /// <summary>The calibration part of a v2 DIAG_GET reply.</summary>
    public static IReadOnlyList<Reading> ParseCalibration(byte[] reply)
    {
        Require(reply, 9);
        // Without a valid record the other calibration values mean nothing.
        if ((reply[3] & 2) == 0) return [new("Saved record", "None")];
        return
        [
            new("Saved record", "Yes"),
            Scale(reply.AsSpan(4)),
            Offsets(reply.AsSpan(6)),
        ];
    }

    public static IReadOnlyList<Reading> ParseV1(byte[] reply)
    {
        Require(reply, 10);
        return [Battery(reply), Switch((reply[9] & 8) != 0), Scale(reply.AsSpan(3)), Offsets(reply.AsSpan(5))];
    }

    public static IReadOnlyList<Reading> ParseCalibrationV1(byte[] reply)
    {
        Require(reply, 18);
        return
        [
            new("Saved record", (reply[1] & 1) != 0 ? "Yes" : "None"),
            new("Timing calibration", (reply[1] & 2) != 0 ? "Calibrated" : "Not calibrated"),
            new("Raw data", Convert.ToHexString(reply, 2, 8) + " " + Convert.ToHexString(reply, 10, 8)),
        ];
    }

    private static Reading Battery(byte[] reply) => new("Battery (estimate)",
        (BinaryPrimitives.ReadUInt16LittleEndian(reply.AsSpan(1)) / 1000.0).ToString("0.00", CultureInfo.InvariantCulture) + " V");

    private static Reading Switch(bool ir) => new("Transistor / IR switch", ir ? "IR" : "Transistor");

    private static Reading Scale(ReadOnlySpan<byte> at) => new("ADC scale",
        BinaryPrimitives.ReadUInt16LittleEndian(at).ToString(CultureInfo.InvariantCulture));

    private static Reading Offsets(ReadOnlySpan<byte> at) =>
        new("Timing offsets T10, T20, T21", $"{at[0]}, {at[1]}, {at[2]}");

    private static void Require(byte[] reply, int length)
    {
        if (reply.Length < length) throw new PcLinkException("The diagnostics reply is too short.");
    }
}
