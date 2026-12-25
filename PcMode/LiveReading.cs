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

    public static LiveReading Parse(DeviceFunction function, byte[] reply)
    {
        if (reply.Length < 2 || reply[1] != (byte)function)
            throw new PcLinkException("The tester is running a different tool.");
        return function switch
        {
            DeviceFunction.Continuity or DeviceFunction.LiveResistance => Resistance(function, reply),
            DeviceFunction.Potentiometer => Potentiometer(reply),
            DeviceFunction.Dht => Dht(reply),
            _ => throw new PcLinkException("This tool has no reading."),
        };
    }

    private static LiveReading Resistance(DeviceFunction function, byte[] r)
    {
        Require(r, 14);
        var valid = (r[2] & 1) != 0;
        var held = (r[2] & 2) != 0;
        var deciOhms = BinaryPrimitives.ReadUInt64LittleEndian(r.AsSpan(5));
        var threshold = r[13];
        var value = valid ? Measurement.Si(deciOhms / 10.0, "Ω") : "Open";
        List<Reading> rows = valid ? [new("Between", $"pin {r[3] + 1} and pin {r[4] + 1}")] : [];

        if (function == DeviceFunction.LiveResistance)
            return new(value, held ? "Held" : valid ? "Measuring" : "Nothing between the pins", rows);

        var connected = valid && deciOhms <= threshold * 10UL;
        rows.Add(new("Threshold", $"{threshold} Ω"));
        return new(value, (held ? "Held. " : "") + (connected ? "Continuity" : "No continuity"), rows)
        {
            Connected = connected && !held,
        };
    }

    private static LiveReading Potentiometer(byte[] r)
    {
        Require(r, 62);
        if ((r[2] & 1) == 0)
            return new("Searching…", "Turn the knob towards the middle so the tester can find the wiper.", []);

        int wiper = r[4] + 1, endA = r[5] + 1, endB = r[6] + 1;
        string Ohms(int offset) =>
            Measurement.Si(BinaryPrimitives.ReadUInt64LittleEndian(r.AsSpan(offset)) / 10.0, "Ω");
        var track = r[3] switch { 1 => "OK", 2 => "Worn", 3 => "Open track", 4 => "Wiper lost", _ => "Checking" };
        var position = Math.Min((int)r[7], 100);
        return new($"{position} %", $"Track: {track}",
        [
            new("Wiper", $"pin {wiper}"),
            new("Total resistance", Ohms(14)),
            new($"Pin {endA} to wiper", Ohms(22)),
            new($"Pin {endB} to wiper", Ohms(30)),
            new("Travel seen", $"{r[8]} % to {r[9]} %"),
            new("Leg mismatch", $"{r[10]} %"),
            new("Faults", r[11].ToString(CultureInfo.InvariantCulture)),
        ])
        {
            Position = position,
        };
    }

    private static LiveReading Dht(byte[] r)
    {
        Require(r, 25);
        var flags = r[2];
        bool detecting = (flags & 0x01) != 0, detected = (flags & 0x02) != 0, held = (flags & 0x10) != 0;
        var frames = BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(17));
        var errors = BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(21));

        var headline = "No reading yet";
        if (frames > 0)
        {
            var humidity = BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(8)) / 10.0;
            var temperature = BinaryPrimitives.ReadInt16LittleEndian(r.AsSpan(10)) / 10.0;
            headline = string.Create(CultureInfo.InvariantCulture, $"{temperature:0.0} °C    {humidity:0.0} % RH");
        }

        var status = held ? "Held"
            : detecting ? "Looking for the sensor…"
            : !detected && frames == 0 ? "No sensor found. Check it, then press Start again."
            : r[4] switch
            {
                1 => "The sensor did not reply. Showing the last good reading.",
                2 => "Checksum error. Showing the last good reading.",
                3 => "Bad data. Showing the last good reading.",
                _ => "Reading",
            };

        List<Reading> rows = [];
        if (r[3] is 1 or 2) rows.Add(new("Sensor", r[3] == 1 ? "DHT11" : "DHT22"));
        if (detected) rows.Add(new("Socket pins", $"VCC {r[5] + 1}, DATA {r[6] + 1}, GND {r[7] + 1}"));
        rows.Add(new("Good readings", frames.ToString(CultureInfo.InvariantCulture)));
        rows.Add(new("Errors", errors.ToString(CultureInfo.InvariantCulture)));
        return new(headline, status, rows);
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
