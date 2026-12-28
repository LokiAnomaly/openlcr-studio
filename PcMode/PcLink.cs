using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;

namespace OpenLcrGui.PcMode;

public interface ISerialLine : IDisposable
{
    void Purge();
    void Write(byte[] data);
    int Read(byte[] buffer, int timeoutMs);
}

/// <summary>Function IDs of PC-link. OneWire exists from v2 on.</summary>
public enum DeviceFunction : byte { Component = 1, Zener, Continuity, LiveResistance, Potentiometer, Dht, Ir, OneWire }

/// <summary>A reply that does not follow PC-link, or an error status from the tester.</summary>
public sealed class PcLinkException(string message, byte status = 0) : IOException(message)
{
    /// <summary>The status code the tester sent, or 0 if the problem is something else.</summary>
    public byte Status => status;
}

/// <param name="Protocol">PC-link major version agreed with the tester: 1 or 2.</param>
public sealed record DeviceInfo(string Firmware, uint Capabilities, int Protocol)
{
    public bool CanTestComponents => (Capabilities & 0x001) != 0;
    public bool CanTestZener => (Capabilities & 0x002) != 0;
    public bool HasDiagnostics => (Capabilities & 0x080) != 0;
    public bool CanReadSettings => (Capabilities & 0x100) != 0;
    public bool CanWriteSettings => (Capabilities & 0x200) != 0;
    // v2 moved the calibration state into DIAG_GET; bit 10 means something else there.
    public bool CanReadCalibration => Protocol == 1 ? (Capabilities & 0x400) != 0 : HasDiagnostics;

    /// <summary>Capability bit n stands for function n + 1, except for 1-Wire.</summary>
    public bool Supports(DeviceFunction function) => function == DeviceFunction.OneWire
        ? Protocol >= 2 && (Capabilities & 0x8000) != 0
        : (Capabilities & (1u << ((int)function - 1))) != 0;
}

/// <summary>
/// Host side of PC-link v2 and v1 (docs/protocols/usb-companion.md in openlcr-p1).
/// v1 is what the v1.2.0 firmware release speaks. Calls block. The protocol allows one request at a time, so they take turns.
/// </summary>
public sealed class PcLink(ISerialLine line) : IDisposable
{
    private const byte Hello = 0x01, SessionEnd = 0x03, DiagGet = 0x04, CalGet = 0x05, SettingsGet = 0x06, SettingsSet = 0x07,
        FunctionStart = 0x10, FunctionStop = 0x11, ResultGet = 0x12,
        ManualGet = 0x20, ManualHold = 0x21, IrGet = 0x28, IrHistoryGet = 0x29, IrReset = 0x2A;
    private const int ReplyTimeoutMs = 1500;
    private const int SaveTimeoutMs = 5000; // the tester erases and rewrites a flash page
    // Component and Zener tests only answer once the measurement is finished.
    // There is no cancel, and slow parts can take much longer than usual.
    private const int TestTimeoutMs = 90_000;
    private const byte VersionUnsupported = 0x07;

    private readonly object _turn = new();
    private readonly List<byte> _received = [];
    private byte _sequence;
    private int _protocol = 2;

    /// <summary>Checks that an OpenLCR tester in PC Mode is on the other end.</summary>
    public DeviceInfo Connect()
    {
        // Each firmware generation accepts only its own version, so offer the newest first.
        try { return Handshake(2); }
        catch (PcLinkException e) when (e.Status == VersionUnsupported) { return Handshake(1); }
    }

    private DeviceInfo Handshake(byte version)
    {
        byte[] reply;
        try { reply = Request(Hello, [version], ReplyTimeoutMs); }
        catch (TimeoutException) { reply = Request(Hello, [version], ReplyTimeoutMs); }
        if (reply.Length < 18 || !reply.AsSpan(1, 4).SequenceEqual("OLCR"u8) || reply[5] != version)
            throw new PcLinkException("The device on this port is not an OpenLCR tester this app understands.");
        _protocol = version;
        return new DeviceInfo($"{reply[6]}.{reply[7]}.{reply[8]}",
            BinaryPrimitives.ReadUInt32LittleEndian(reply.AsSpan(10)), version);
    }

    public Measurement TestComponent() => Test(1);

    public Measurement TestZener() => Test(2);

    /// <summary>Tells the tester to leave PC Mode.</summary>
    public void EndSession() => Request(SessionEnd, [], ReplyTimeoutMs);

    /// <summary>Starts a live tool. The tester keeps running it until stopped.</summary>
    public void Start(DeviceFunction function) => Request(FunctionStart, [(byte)function], ReplyTimeoutMs);

    public void Stop() => Request(FunctionStop, [], ReplyTimeoutMs);

    public void Hold(bool hold) => Request(ManualHold, [hold ? (byte)1 : (byte)0], ReplyTimeoutMs);

    /// <summary>
    /// Reading of the running live tool other than IR, in the v2 layout: the status byte,
    /// then the body. v1 also repeats the function after the status, which is removed here.
    /// </summary>
    public byte[] ReadManual(DeviceFunction function)
    {
        var reply = Request(ManualGet, [], ReplyTimeoutMs);
        if (_protocol != 1) return reply;
        if (reply.Length < 2 || reply[1] != (byte)function)
            throw new PcLinkException("The tester is running a different tool.");
        return [reply[0], .. reply[2..]];
    }

    public byte[] ReadIr() => Request(IrGet, [], ReplyTimeoutMs);

    public byte[] ReadIrHistory() => Request(IrHistoryGet, [], ReplyTimeoutMs);

    public void ResetIr() => Request(IrReset, [], ReplyTimeoutMs);

    public IReadOnlyList<Reading> ReadDiagnostics()
    {
        var reply = Request(DiagGet, [], ReplyTimeoutMs);
        return _protocol == 1 ? Diagnostics.ParseV1(reply) : Diagnostics.Parse(reply);
    }

    public IReadOnlyList<Reading> ReadCalibration() => _protocol == 1
        ? Diagnostics.ParseCalibrationV1(Request(CalGet, [], ReplyTimeoutMs))
        : Diagnostics.ParseCalibration(Request(DiagGet, [], ReplyTimeoutMs));

    public DeviceSettings ReadSettings() => DeviceSettings.Parse(Request(SettingsGet, [], ReplyTimeoutMs).AsSpan(1));

    /// <summary>
    /// Applies settings. Stored is false when the tester could not write them to flash,
    /// which is always the case before it has been calibrated.
    /// </summary>
    public (bool Stored, DeviceSettings Settings) WriteSettings(DeviceSettings settings)
    {
        var reply = Request(SettingsSet, settings.ToBytes(_protocol), SaveTimeoutMs);
        if (reply.Length < (_protocol == 1 ? 10 : 2)) throw new PcLinkException("The settings reply is too short.");
        // v1 sends the settings back; v2 has to be asked for them.
        return (reply[1] == 1, _protocol == 1 ? DeviceSettings.Parse(reply.AsSpan(2)) : ReadSettings());
    }

    public void Dispose()
    {
        lock (_turn) line.Dispose();
    }

    private Measurement Test(byte function)
    {
        Request(FunctionStart, [function], TestTimeoutMs);
        return Measurement.Parse(Request(ResultGet, [], ReplyTimeoutMs));
    }

    private byte[] Request(byte command, byte[] payload, int timeoutMs)
    {
        lock (_turn) return Exchange(command, payload, timeoutMs);
    }

    private byte[] Exchange(byte command, byte[] payload, int timeoutMs)
    {
        var sequence = _sequence++;
        var frame = new byte[6 + payload.Length];
        frame[0] = 0xA5;
        frame[1] = 0x5A;
        frame[2] = (byte)payload.Length;
        frame[3] = sequence;
        frame[4] = command;
        payload.CopyTo(frame, 5);
        frame[^1] = Crc8(frame.AsSpan(2, frame.Length - 3));

        _received.Clear();
        line.Purge();
        line.Write(frame);

        var clock = Stopwatch.StartNew();
        var chunk = new byte[128];
        while (true)
        {
            while (NextFrame() is var (seq, cmd, reply))
            {
                if (seq != sequence || cmd != (0x80 | command)) continue; // stale reply
                if (reply.Length == 0) throw new PcLinkException("The tester sent an empty reply.");
                if (reply[0] != 0)
                    throw new PcLinkException($"The tester refused the request ({Status(reply[0])}).", reply[0]);
                return reply;
            }
            var left = timeoutMs - (int)clock.ElapsedMilliseconds;
            if (left <= 0) throw new TimeoutException("The tester did not reply.");
            var count = line.Read(chunk, Math.Min(left, 100));
            _received.AddRange(chunk.AsSpan(0, count));
        }
    }

    /// <summary>Takes the next frame with a good CRC out of the receive buffer.</summary>
    private (byte Sequence, byte Command, byte[] Payload)? NextFrame()
    {
        while (_received.Count >= 3)
        {
            var length = _received[2];
            if (_received[0] != 0xA5 || _received[1] != 0x5A || length > 64)
            {
                _received.RemoveAt(0);
                continue;
            }
            if (_received.Count < 6 + length) break;
            var frame = _received.GetRange(0, 6 + length).ToArray();
            if (Crc8(frame.AsSpan(2, 3 + length)) != frame[^1])
            {
                _received.RemoveAt(0);
                continue;
            }
            _received.RemoveRange(0, frame.Length);
            return (frame[3], frame[4], frame[5..^1]);
        }
        return null;
    }

    private static byte Crc8(ReadOnlySpan<byte> data)
    {
        byte crc = 0;
        foreach (var value in data)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
                crc = (byte)((crc & 0x80) != 0 ? (crc << 1) ^ 0x07 : crc << 1);
        }
        return crc;
    }

    private static string Status(byte status) => status switch
    {
        0x01 => "bad payload",
        0x02 => "unsupported command",
        0x03 => "bad argument",
        0x04 => "not allowed now",
        0x05 => "busy",
        0x06 => "no data",
        0x07 => "protocol version not supported",
        0x08 => "I/O error",
        _ => $"status 0x{status:X2}",
    };
}
