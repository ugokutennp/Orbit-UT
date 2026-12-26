using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace Orbit.Core;

// Use the exact Windows HID collection saved by the HTC service, never a generic
// device path or the first HID found. Pairing requires exactly one matching dongle.
internal sealed class WirelessDongle : IDisposable
{
    private readonly SafeFileHandle _file;
    internal int Size { get; }
    private WirelessDongle(SafeFileHandle file, int size) { _file = file; Size = size; }

    internal static bool IsVivePath(string? path) =>
        path != null && path.Length <= 256 && Regex.IsMatch(path,
            @"\A\\\\\?\\HID#VID_0BB4&PID_0350#[A-F0-9&]+#\{4D1E55B2-F16F-11CF-88CB-001111000030\}\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static string? SinglePath()
    {
        var hid = new Guid("4D1E55B2-F16F-11CF-88CB-001111000030");
        if (CM_Get_Device_Interface_List_SizeW(out uint size, ref hid, 0, 0) != 0 ||
            size is < 2 or > 1_048_576) return null;
        var paths = new char[size];
        if (CM_Get_Device_Interface_ListW(ref hid, 0, paths, size, 0) != 0) return null;
        var matches = new string(paths).Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Where(IsVivePath).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    internal static WirelessDongle Open(string path)
    {
        if (!IsVivePath(path)) throw new InvalidDataException("Unknown dongle path.");
        var file = CreateFileW(path, 0x40000000, FileShare.ReadWrite, 0, FileMode.Open, 0, 0);
        if (file.IsInvalid)
        {
            int error = Marshal.GetLastWin32Error();
            file.Dispose();
            throw new IOException($"Could not open the wireless dongle (Windows error {error}).");
        }
        try
        {
            var device = new Attributes { Size = Marshal.SizeOf<Attributes>() };
            if (!HidD_GetAttributes(file, ref device) || device.Vendor != 0x0bb4 || device.Product != 0x0350)
                throw new InvalidDataException("Unexpected USB hardware.");
            if (!HidD_GetPreparsedData(file, out var data))
                throw new InvalidDataException("Missing HID descriptor.");
            try
            {
                if (HidP_GetCaps(data, out var caps) != 0x00110000)
                    throw new InvalidDataException("Missing HID capabilities.");
                return new WirelessDongle(file, caps.FeatureReportByteLength);
            }
            finally { HidD_FreePreparsedData(data); }
        }
        catch { file.Dispose(); throw; }
    }

    internal void Send(string address, TrackerAction action)
        => Write(BuildReport(address, action));

    internal void Pair(int mask, bool start) => Write(BuildPairingReport(mask, start));

    internal static byte[] BuildPairingReport(int mask, bool start)
    {
        if (mask is < 1 or > 31) throw new ArgumentOutOfRangeException(nameof(mask));
        byte[] report = new byte[65];
        report[1] = 0x1D;
        report[2] = 9;
        report[3] = start ? (byte)0 : (byte)2;
        report[4] = 1;
        for (int slot = 0; slot < 5; slot++) report[5 + slot] = (byte)((mask >> slot) & 1);
        return report;
    }

    private void Write(byte[] report)
    {
        if (Size != 65) throw new InvalidDataException("This dongle has an unsupported report size.");
        // Set only. Reading a response could consume a response intended for the HTC service.
        if (!HidD_SetFeature(_file, report, report.Length))
            throw new IOException($"The dongle rejected the request (Windows error {Marshal.GetLastWin32Error()}).");
    }

    // Only two fixed tracker commands. No arbitrary or broadcast reports.
    internal static byte[] BuildReport(string address, TrackerAction action)
    {
        if (!TrackerActions.ValidAddress(address)) throw new InvalidDataException("Unknown radio address.");
        ReadOnlySpan<byte> message = action switch
        {
            TrackerAction.Find => "AHT1,1,1,1"u8,
            TrackerAction.PowerOff => "APF"u8,
            _ => throw new ArgumentOutOfRangeException(nameof(action))
        };
        byte[] report = new byte[65];
        report[0] = 0; // Unnumbered Windows HID report.
        report[1] = 0x18;
        report[2] = checked((byte)(message.Length + 12));
        report[3] = 0x04; // First two address bytes select the slot. Verified unique before sending.
        Convert.FromHexString(address).CopyTo(report, 4);
        report[11] = 1;
        report[12] = (byte)message.Length;
        message.CopyTo(report.AsSpan(13));
        return report;
    }

    public void Dispose() => _file.Dispose();

    [StructLayout(LayoutKind.Sequential)]
    private struct Attributes { public int Size; public ushort Vendor, Product, Version; }

    [StructLayout(LayoutKind.Explicit, Size = 64)]
    private struct Caps { [FieldOffset(8)] public ushort FeatureReportByteLength; }

    [DllImport("cfgmgr32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_Interface_List_SizeW(out uint size, ref Guid type, nint id, uint flags);
    [DllImport("cfgmgr32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_Interface_ListW(ref Guid type, nint id, [Out] char[] list, uint size, uint flags);
    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, FileShare share,
        nint security, FileMode mode, uint attributes, nint template);
    [DllImport("hid.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_GetAttributes(SafeFileHandle file, ref Attributes attributes);
    [DllImport("hid.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_GetPreparsedData(SafeFileHandle file, out nint data);
    [DllImport("hid.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_FreePreparsedData(nint data);
    [DllImport("hid.dll", ExactSpelling = true)]
    private static extern int HidP_GetCaps(nint data, out Caps caps);
    [DllImport("hid.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_SetFeature(SafeFileHandle file, byte[] report, int length);
}
