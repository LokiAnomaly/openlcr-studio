using System.Buffers.Binary;
using System.Globalization;

namespace OpenLcrGui.PcMode;

public sealed record Reading(string Name, string Value);

public sealed record Pin(int Number, string Role);

/// <summary>One decoded RESULT_GET reply.</summary>
public sealed record Measurement(string Component, IReadOnlyList<Reading> Readings,
                                 IReadOnlyList<Pin> Pins, string? Note = null)
{
    // Minimum reply length per result kind; longer replies may carry newer fields.
    private static readonly int[] Lengths = [6, 17, 13, 28, 14, 15, 21, 21, 25, 25, 19, 19, 17, 17, 11, 11, 16, 9];

    public static Measurement Parse(byte[] reply)
    {
        if (reply.Length < 6) throw new PcLinkException("The result is too short.");
        var kind = reply[5];
        if (kind >= Lengths.Length)
            return new($"Result type 0x{kind:X2}", [], [], "This version of the app does not know this result type.");
        if (reply.Length < Lengths[kind]) throw new PcLinkException("The result is too short.");

        var f = new Fields(reply, 6);
        switch (kind)
        {
            case 0x01: // inductor
            {
                var value = f.U32();
                var inductance = f.U32() * 1e-7;
                var flag = f.U8();
                return new("Inductor", [new("Inductance", Si(inductance, "H")), new("Resistance", Ohms(value, flag))],
                    Terminals(f.U8(), f.U8()));
            }
            case 0x02:
            {
                var value = f.U32();
                var flag = f.U8();
                return new("Resistor", [new("Resistance", Ohms(value, flag))], Terminals(f.U8(), f.U8()));
            }
            case 0x03:
                return DualResistor(f);
            case 0x04:
            {
                var anodeAndCathode = DiodePins(f.U8(), f.U8());
                return new("Diode",
                    [new("Forward voltage", MilliVolts(f.U16())),
                     new("Reverse current", Si(f.U16() * 0.1e-9, "A")),
                     new("Capacitance", Si(f.U16() * 0.01e-12, "F"))],
                    anodeAndCathode);
            }
            case 0x05:
                return DualDiode(f);
            case 0x06 or 0x07:
            {
                var pins = ThreePins(f, "Base", "Collector", "Emitter");
                var gain = f.U32() / 100.0;
                var current = f.U32();
                var ube = f.U32();
                return new(kind == 0x06 ? "NPN transistor" : "PNP transistor",
                    [new("hFE", gain.ToString("0.##", CultureInfo.InvariantCulture)),
                     new("Emitter current", Si(current * 1e-6, "A")),
                     new("Base-emitter voltage", MilliVolts(ube))],
                    pins);
            }
            case 0x08 or 0x09:
            {
                var pins = ThreePins(f, "Gate", "Drain", "Source");
                var id = f.U32();
                var vg = f.U32();
                var vg2 = f.U32();
                var idss = f.U32();
                return new(kind == 0x08 ? "N-channel JFET" : "P-channel JFET",
                    [new("Drain current", Si(id * 1e-6, "A")), new("Gate voltage", MilliVolts(vg)),
                     new("Second gate voltage", MilliVolts(vg2)), new("Idss", Si(idss * 1e-6, "A"))],
                    pins);
            }
            case 0x0A or 0x0B:
            {
                var pins = ThreePins(f, "Gate", "Drain", "Source");
                var vt = f.U32();
                var cg = f.U16();
                var rds = f.U16();
                var uf = f.U16();
                return new(kind == 0x0A ? "N-channel MOSFET" : "P-channel MOSFET",
                    [new("Threshold voltage", MilliVolts(vt)), new("Gate capacitance", Si(cg * 1e-12, "F")),
                     new("Rds(on)", Si(rds / 10.0, "Ω")), new("Body diode voltage", MilliVolts(uf))],
                    pins);
            }
            case 0x0C or 0x0D:
            {
                var pins = ThreePins(f, "Gate", "Emitter", "Collector");
                var vt = f.U32();
                var cg = f.U16();
                var uf = f.U16();
                return new(kind == 0x0C ? "N-channel IGBT" : "P-channel IGBT",
                    [new("Threshold voltage", MilliVolts(vt)), new("Gate capacitance", Si(cg * 1e-12, "F")),
                     new("Forward voltage", MilliVolts(uf))],
                    pins);
            }
            case 0x0E or 0x0F:
            {
                var pins = kind == 0x0E ? ThreePins(f, "Gate", "Anode", "Cathode") : ThreePins(f, "Gate", "T2", "T1");
                return new(kind == 0x0E ? "Thyristor (SCR)" : "Triac", [new("Forward voltage", MilliVolts(f.U16()))], pins);
            }
            case 0x10:
            {
                var pins = Terminals(f.U8(), f.U8());
                var mantissa = f.U32();
                var exponent = (sbyte)f.U8();
                var esr = f.U16();
                var loss = f.U8();
                List<Reading> readings = [new("Capacitance", Si(mantissa * Math.Pow(10, exponent), "F"))];
                if (esr != 0) readings.Add(new("ESR", Si(esr / 100.0, "Ω")));
                if (loss != 0) readings.Add(new("Voltage loss", (loss / 10.0).ToString("0.0", CultureInfo.InvariantCulture) + " %"));
                return new("Capacitor", readings, pins);
            }
            case 0x11:
            {
                var milliVolts = f.U16();
                var flags = f.U8();
                var note = milliVolts > 33_000 ? "Above the tester's 33 V range, so the value is not valid."
                    : (flags & 2) == 0 ? "The part may be inserted the wrong way round."
                    : milliVolts <= 100 ? "Almost no voltage. Check that a part is inserted."
                    : null;
                return new("Zener diode", [new("Zener voltage", MilliVolts(milliVolts))], [], note);
            }
            default:
                return new("Nothing identified", [], [], "Check the part and its contacts, then test again.");
        }
    }

    private static Measurement DualResistor(Fields f)
    {
        var count = f.U8();
        if (count < 3) throw new PcLinkException("The dual resistor result is incomplete.");
        var slots = new (byte A, byte B, byte Flag, uint Value)[3];
        for (var i = 0; i < 3; i++) slots[i] = (f.U8(), f.U8(), f.U8(), f.U32());
        // Show the same two of the three pin pairs as the tester's own screen does.
        var (first, second) = slots[0].Value > slots[1].Value
            ? (1, slots[0].Value > slots[2].Value ? 2 : 0)
            : (0, slots[1].Value > slots[2].Value ? 2 : 1);
        Reading Row(int i) => new($"Pins {Number(slots[i].A)} and {Number(slots[i].B)}",
                                  Ohms(slots[i].Value, slots[i].Flag));
        return new("Two resistors", [Row(first), Row(second)], []);
    }

    private static Measurement DualDiode(Fields f)
    {
        var count = Math.Min((int)f.U8(), 2);
        List<Reading> readings = [];
        for (var i = 0; i < count; i++)
        {
            var cathode = f.U8();
            var anode = f.U8();
            var name = $"Diode {i + 1}";
            readings.Add(new($"{name} forward voltage", MilliVolts(f.U16())));
            readings.Add(new($"{name} direction",
                $"anode pin {Number(anode)}, cathode pin {Number(cathode)}"));
        }
        return count == 0
            ? new("Nothing identified", [], [], "Check the part and its contacts, then test again.")
            : new("Two diodes", readings, []);
    }

    // The first role byte is the bar side of the tester's diagram, the second the triangle side.
    private static List<Pin> DiodePins(byte cathode, byte anode) =>
        Sorted(new Pin(Number(anode), "Anode"), new Pin(Number(cathode), "Cathode"));

    private static List<Pin> Terminals(byte a, byte b) =>
        Sorted(new Pin(Number(a), "Terminal"), new Pin(Number(b), "Terminal"));

    private static List<Pin> ThreePins(Fields f, string first, string second, string third) =>
        Sorted(new Pin(Number(f.U8()), first), new Pin(Number(f.U8()), second), new Pin(Number(f.U8()), third));

    private static List<Pin> Sorted(params Pin[] pins) => pins.OrderBy(p => p.Number).ToList();

    // Roles are zero-based; the socket is numbered from 1.
    private static int Number(byte role) => role + 1;

    private static string Ohms(uint value, byte flag) => flag <= 2
        ? Si(value * Math.Pow(1000, flag) / 10.0, "Ω")
        : "invalid";

    private static string MilliVolts(uint value) => Si(value / 1000.0, "V");

    /// <summary>Four significant digits with an SI prefix, for example 4.7 kΩ.</summary>
    public static string Si(double value, string unit)
    {
        // The tester shows an unmeasurably small capacitance as 0 pF.
        if (value == 0 || !double.IsFinite(value)) return unit == "F" ? "0 pF" : $"0 {unit}";
        string[] prefixes = ["p", "n", "µ", "m", "", "k", "M", "G"];
        var group = Math.Clamp((int)Math.Floor(Math.Log10(Math.Abs(value)) / 3), -4, 3);
        var scaled = value / Math.Pow(1000, group);
        if (Math.Abs(scaled) >= 999.95 && group < 3) scaled = value / Math.Pow(1000, ++group);
        var decimals = Math.Clamp(3 - (int)Math.Floor(Math.Log10(Math.Abs(scaled))), 0, 6);
        var digits = Math.Round(scaled, decimals).ToString("0.######", CultureInfo.InvariantCulture);
        return $"{digits} {prefixes[group + 4]}{unit}";
    }

    private sealed class Fields(byte[] data, int offset)
    {
        private int _at = offset;

        public byte U8() => data[_at++];

        public ushort U16()
        {
            var value = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(_at));
            _at += 2;
            return value;
        }

        public uint U32()
        {
            var value = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(_at));
            _at += 4;
            return value;
        }
    }
}
