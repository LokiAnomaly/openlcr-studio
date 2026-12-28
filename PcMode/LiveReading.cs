using System.Buffers.Binary;
using System.Globalization;

namespace OpenLcrGui.PcMode;

/// <summary>What a live tool currently shows.</summary>
public sealed record LiveReading(string Headline, string Status, IReadOnlyList<Reading> Rows)
{
    /// <summary>Potentiometer position, 0 to 100.</summary>
    public int? Position { get; init; }

    /// <summary>Continuity: the probes are connected.</summary>
    public bool Connected { get; init; }

    /// <param name="reply">A MANUAL_GET reply as returned by <see cref="PcLink.ReadManual"/>.</param>
    /// <param name="threshold">Continuity threshold in ohms, from the tester's settings.</param>
    public static LiveReading Parse(DeviceFunction function, byte[] reply, int threshold)
    {
        return function switch
        {
            DeviceFunction.Continuity or DeviceFunction.LiveResistance => Resistance(function, reply, threshold),
            DeviceFunction.Potentiometer => Potentiometer(reply),
            DeviceFunction.Dht => Dht(reply),
            DeviceFunction.OneWire => OneWire(reply),
            _ => throw new PcLinkException("This tool has no reading."),
        };
    }

    private static LiveReading Resistance(DeviceFunction function, byte[] r, int threshold)
    {
        Require(r, 12);
        var valid = (r[1] & 1) != 0;
        var held = (r[1] & 2) != 0;
        var deciOhms = BinaryPrimitives.ReadUInt64LittleEndian(r.AsSpan(4));
        var value = valid ? Measurement.Si(deciOhms / 10.0, "Ω") : "Open";
        List<Reading> rows = valid ? [new("Between", $"pin {r[2] + 1} and pin {r[3] + 1}")] : [];

        if (function == DeviceFunction.LiveResistance)
            return new(value, held ? "Held" : valid ? "Measuring" : "Nothing between the pins", rows);

        var connected = valid && deciOhms <= (ulong)threshold * 10;
        rows.Add(new("Threshold", $"{threshold} Ω"));
        return new(value, (held ? "Held. " : "") + (connected ? "Continuity" : "No continuity"), rows)
        {
            Connected = connected && !held,
        };
    }

    private static LiveReading Potentiometer(byte[] r)
    {
        Require(r, 61);
        if ((r[1] & 1) == 0)
            return new("Searching…", "Turn the knob towards the middle so the tester can find the wiper.", []);

        int wiper = r[3] + 1, endA = r[4] + 1, endB = r[5] + 1;
        string Ohms(int offset) =>
            Measurement.Si(BinaryPrimitives.ReadUInt64LittleEndian(r.AsSpan(offset)) / 10.0, "Ω");
        var track = r[2] switch { 1 => "OK", 2 => "Worn", 3 => "Open track", 4 => "Wiper lost", _ => "Checking" };
        var position = Math.Min((int)r[6], 100);
        return new($"{position} %", $"Track: {track}",
        [
            new("Wiper", $"pin {wiper}"),
            new("Total resistance", Ohms(13)),
            new($"Pin {endA} to wiper", Ohms(21)),
            new($"Pin {endB} to wiper", Ohms(29)),
            new("Travel seen", $"{r[7]} % to {r[8]} %"),
            new("Leg mismatch", $"{r[9]} %"),
            new("Faults", r[10].ToString(CultureInfo.InvariantCulture)),
        ])
        {
            Position = position,
        };
    }

    private static LiveReading Dht(byte[] r)
    {
        Require(r, 24);
        var frames = BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(16));
        var errors = BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(20));

        var headline = "No reading yet";
        if (frames > 0)
        {
            var humidity = BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(7)) / 10.0;
            var temperature = BinaryPrimitives.ReadInt16LittleEndian(r.AsSpan(9)) / 10.0;
            headline = string.Create(CultureInfo.InvariantCulture, $"{temperature:0.0} °C    {humidity:0.0} % RH");
        }

        List<Reading> rows = [];
        if (r[2] is 1 or 2) rows.Add(new("Sensor", r[2] == 1 ? "DHT11" : "DHT22"));
        AddSensorRows(rows, r[1], r.AsSpan(4), frames, errors);
        return new(headline, SensorStatus(r[1], r[3], frames), rows);
    }

    private static LiveReading OneWire(byte[] r)
    {
        Require(r, 32);
        var family = r[2];
        var frames = BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(16));
        var errors = BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(20));

        var headline = "No reading yet";
        if (frames > 0)
        {
            // The first two scratchpad bytes: 1/16 °C, but 1/2 °C on the DS18S20.
            var raw = BinaryPrimitives.ReadInt16LittleEndian(r.AsSpan(7));
            var sixteenths = family == 0x10 ? (short)(raw << 3) : raw;
            // Round to a tenth as the tester's screen does.
            var temperature = Math.Round(sixteenths / 16.0, 1, MidpointRounding.AwayFromZero);
            headline = string.Create(CultureInfo.InvariantCulture, $"{temperature:0.0} °C");
        }

        List<Reading> rows = [];
        var model = family switch { 0x10 => "DS18S20 / DS1820", 0x22 => "DS1822", 0x28 => "DS18B20", 0x3B => "DS1825", _ => null };
        if (model != null) rows.Add(new("Sensor", model));
        // The ROM is the family, six serial bytes and a CRC.
        if (r[24] != 0) rows.Add(new("Serial number", Convert.ToHexString(r, 25, 6)));
        AddSensorRows(rows, r[1], r.AsSpan(4), frames, errors);
        return new(headline, SensorStatus(r[1], r[3], frames), rows);
    }

    private static string SensorStatus(byte flags, byte lastStatus, uint frames)
    {
        bool detecting = (flags & 0x01) != 0, detected = (flags & 0x02) != 0, held = (flags & 0x10) != 0;
        return held ? "Held"
            : detecting ? "Looking for the sensor…"
            : !detected && frames == 0 ? "No sensor found. Check it, then press Start again."
            : lastStatus switch
            {
                1 => "The sensor did not reply. Showing the last good reading.",
                2 => "Checksum error. Showing the last good reading.",
                3 => "Bad data. Showing the last good reading.",
                _ => "Reading",
            };
    }

    private static void AddSensorRows(List<Reading> rows, byte flags, ReadOnlySpan<byte> pins, uint frames, uint errors)
    {
        if ((flags & 0x02) != 0) rows.Add(new("Socket pins", $"VCC {pins[0] + 1}, DATA {pins[1] + 1}, GND {pins[2] + 1}"));
        rows.Add(new("Good readings", frames.ToString(CultureInfo.InvariantCulture)));
        rows.Add(new("Errors", errors.ToString(CultureInfo.InvariantCulture)));
    }

    /// <summary>Combines an IR_GET and an IR_HISTORY_GET reply.</summary>
    public static LiveReading Ir(byte[] info, byte[] history)
    {
        Require(info, 30);
        Require(history, 27);
        var frames = BinaryPrimitives.ReadUInt32LittleEndian(info.AsSpan(22));
        var errors = BinaryPrimitives.ReadUInt32LittleEndian(info.AsSpan(26));

        var codes = new List<string>();
        for (var i = 0; i < Math.Min((int)history[1], 5); i++)
        {
            var at = 2 + i * 5; // protocol, address, command
            var address = BinaryPrimitives.ReadUInt16LittleEndian(history.AsSpan(at + 1));
            var command = BinaryPrimitives.ReadUInt16LittleEndian(history.AsSpan(at + 3));
            codes.Add($"{Protocol(history[at])}   address 0x{address:X4}   command 0x{command:X4}");
        }

        // A NEC repeat frame carries no code of its own: the button is being held.
        var status = frames == 0
            ? errors == 0 ? "Point a remote at the tester and press a button." : "Signal seen, but not understood."
            : info[4] != 0 ? "Button held" : "Received";

        List<Reading> rows = codes.Skip(1).Select((code, i) => new Reading(i == 0 ? "Earlier" : "", code)).ToList();
        rows.Add(new("Frames decoded", frames.ToString(CultureInfo.InvariantCulture)));
        rows.Add(new("Frames rejected", errors.ToString(CultureInfo.InvariantCulture)));
        return new(codes.Count > 0 ? codes[0] : "Waiting…", status, rows);
    }

    private static string Protocol(byte id) => id switch
    {
        1 => "NEC", 2 => "NEC repeat", 3 => "Samsung", 4 => "Sony 12", 5 => "Sony 15",
        6 => "Sony 20", 7 => "RC5", 8 => "RC6", _ => $"Protocol {id}",
    };

    private static void Require(byte[] reply, int length)
    {
        if (reply.Length < length) throw new PcLinkException("The reading is too short.");
    }
}
