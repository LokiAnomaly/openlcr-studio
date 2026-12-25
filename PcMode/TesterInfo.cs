using System.Buffers.Binary;
using System.Globalization;

namespace OpenLcrGui.PcMode;

/// <summary>The settings stored on the tester. Codes are those of PC-link v1.</summary>
public sealed record DeviceSettings(bool Buzzer, int AutoOff, int Continuity)
{
    public static readonly IReadOnlyList<string> AutoOffNames = ["30 seconds", "1 minute", "2 minutes", "5 minutes", "Never"];
    public static readonly IReadOnlyList<string> ContinuityNames = ["5 Ω", "10 Ω", "50 Ω", "100 Ω"];

    /// <summary>The 8 bytes of SETTINGS_SET; the reserved ones stay zero.</summary>
    public byte[] ToBytes() => [Buzzer ? (byte)1 : (byte)0, (byte)AutoOff, (byte)Continuity, 0, 0, 0, 0, 0];

    public static DeviceSettings Parse(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 8 || bytes[0] > 1 || bytes[1] >= AutoOffNames.Count || bytes[2] >= ContinuityNames.Count)
            throw new PcLinkException("The tester sent settings this version of the app does not understand.");
        return new(bytes[0] == 1, bytes[1], bytes[2]);
    }
}

/// <summary>Read-only values from DIAG_GET and CAL_GET.</summary>
public static class Diagnostics
{
    public static IReadOnlyList<Reading> Parse(byte[] reply)
    {
        if (reply.Length < 10) throw new PcLinkException("The diagnostics reply is too short.");
        var milliVolts = BinaryPrimitives.ReadUInt16LittleEndian(reply.AsSpan(1));
        var scale = BinaryPrimitives.ReadUInt16LittleEndian(reply.AsSpan(3));
        return
        [
            new("Battery (estimate)", (milliVolts / 1000.0).ToString("0.00", CultureInfo.InvariantCulture) + " V"),
            new("Transistor / IR switch", (reply[9] & 8) != 0 ? "IR" : "Transistor"),
            new("ADC scale", scale.ToString(CultureInfo.InvariantCulture)),
            new("Timing offsets T10, T20, T21", $"{reply[5]}, {reply[6]}, {reply[7]}"),
        ];
    }

    public static IReadOnlyList<Reading> ParseCalibration(byte[] reply)
    {
        if (reply.Length < 18) throw new PcLinkException("The calibration reply is too short.");
        return
        [
            new("Saved record", (reply[1] & 1) != 0 ? "Yes" : "None"),
            new("Timing calibration", (reply[1] & 2) != 0 ? "Calibrated" : "Not calibrated"),
            new("Raw data", Convert.ToHexString(reply, 2, 8) + " " + Convert.ToHexString(reply, 10, 8)),
        ];
    }
}
