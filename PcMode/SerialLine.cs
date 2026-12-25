using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace OpenLcrGui.PcMode;

/// <summary>A COM port at 115200 8N1 with DTR and RTS off, like the upstream tools use it.</summary>
public sealed class SerialLine : ISerialLine
{
    private readonly SafeFileHandle _handle;

    public SerialLine(string port)
    {
        // Share mode 0 gives exclusive access; \\.\ is needed for COM10 and up.
        _handle = CreateFileW(@"\\.\" + port, GenericRead | GenericWrite, 0, 0, OpenExisting, 0, 0);
        if (_handle.IsInvalid) Fail();
        try
        {
            var dcb = new Dcb { Length = (uint)Marshal.SizeOf<Dcb>() };
            if (!GetCommState(_handle, ref dcb)) Fail();
            dcb.BaudRate = 115200;
            dcb.ByteSize = 8;
            dcb.Parity = 0;
            dcb.StopBits = 0; // one stop bit
            dcb.Flags = 1;    // binary mode only, no flow control
            if (!SetCommState(_handle, ref dcb)) Fail();
        }
        catch
        {
            _handle.Dispose();
            throw;
        }
    }

    /// <summary>Discards anything received but not yet read.</summary>
    public void Purge()
    {
        if (!PurgeComm(_handle, PurgeAll)) Fail();
    }

    public void Write(byte[] data)
    {
        SetTimeouts(0, 1000);
        if (!WriteFile(_handle, data, data.Length, out var written, 0)) Fail();
        if (written != data.Length) throw new IOException("The serial port did not accept the request.");
    }

    /// <summary>Returns as soon as some bytes arrive, or 0 after the timeout.</summary>
    public int Read(byte[] buffer, int timeoutMs)
    {
        SetTimeouts(timeoutMs, 0);
        if (!ReadFile(_handle, buffer, buffer.Length, out var count, 0)) Fail();
        return count;
    }

    public void Dispose() => _handle.Dispose();

    private void SetTimeouts(int readMs, int writeMs)
    {
        var timeouts = new CommTimeouts
        {
            ReadInterval = uint.MaxValue,
            ReadMultiplier = readMs > 0 ? uint.MaxValue : 0,
            ReadConstant = (uint)readMs,
            WriteConstant = (uint)writeMs,
        };
        if (!SetCommTimeouts(_handle, ref timeouts)) Fail();
    }

    private static void Fail()
    {
        var error = new Win32Exception(Marshal.GetLastWin32Error());
        throw new IOException(error.Message, error);
    }

    /// <summary>Present ports that belong to a CH340/CH341 bridge (1a86:7523).</summary>
    public static IReadOnlyList<SerialPortChoice> FindBridgePorts()
    {
        using var map = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DEVICEMAP\SERIALCOMM");
        if (map == null) return [];
        var present = map.GetValueNames().Select(n => map.GetValue(n) as string)
            .OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);

        var found = new List<SerialPortChoice>();
        using var bridge = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\USB\VID_1A86&PID_7523");
        foreach (var id in bridge?.GetSubKeyNames() ?? [])
        {
            using var device = bridge!.OpenSubKey(id);
            using var parameters = device?.OpenSubKey("Device Parameters");
            if (parameters?.GetValue("PortName") is string name && present.Contains(name))
                found.Add(new SerialPortChoice(name, device!.GetValue("FriendlyName") as string ?? name));
        }
        return found.DistinctBy(p => p.Name).OrderBy(p => p.Name.Length).ThenBy(p => p.Name).ToList();
    }

    private const uint GenericRead = 0x80000000, GenericWrite = 0x40000000, OpenExisting = 3, PurgeAll = 0x0F;

    [StructLayout(LayoutKind.Sequential)]
    private struct Dcb
    {
        public uint Length, BaudRate, Flags;
        public ushort Reserved, XonLimit, XoffLimit;
        public byte ByteSize, Parity, StopBits, XonChar, XoffChar, ErrorChar, EofChar, EventChar;
        public ushort Reserved1;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CommTimeouts
    {
        public uint ReadInterval, ReadMultiplier, ReadConstant, WriteMultiplier, WriteConstant;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, nint security,
        uint disposition, uint flags, nint template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetCommState(SafeFileHandle handle, ref Dcb dcb);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetCommState(SafeFileHandle handle, ref Dcb dcb);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetCommTimeouts(SafeFileHandle handle, ref CommTimeouts timeouts);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool PurgeComm(SafeFileHandle handle, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadFile(SafeFileHandle handle, [Out] byte[] buffer, int size, out int count, nint overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool WriteFile(SafeFileHandle handle, byte[] buffer, int size, out int count, nint overlapped);
}
