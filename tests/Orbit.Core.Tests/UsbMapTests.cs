using System.Runtime.CompilerServices;
using Orbit.Core;
using static Orbit.Core.UsbMapReader;

// Synthetic PnPUtil and HTC ADB listings. No adb session, registry or hardware.
internal static class UsbMapTests
{
    public static void Run()
    {
        const string unit = "DEMO-0001";
        const string tracker = @"Instance ID: USB\VID_0BB4&PID_06A3\DEMO-0001";
        const string iface = @"Instance ID: USB\VID_0BB4&PID_06A3&MI_01\SECONDARY";
        const string other = @"Instance ID: USB\VID_0BB4&PID_02F3\DONGLE";
        Check(ParseTracker(other + "\r\n" + tracker + "\r\n" + iface) == unit);
        // PnPUtil localizes this heading on Japanese Windows.
        Check(ParseTracker(tracker.Replace("Instance ID", "\u30A4\u30F3\u30B9\u30BF\u30F3\u30B9 ID")) == unit);
        Check(ParseTracker(string.Join('\0', tracker.ToCharArray())) == unit);
        Reject(() => ParseTracker(iface + "\n" + other));
        Reject(() => ParseTracker(tracker + "\n" + tracker.Replace("0001", "0002")));
        Reject(() => ParseTracker(tracker + " extra arguments"));
        Reject(() => ParseTracker(tracker + ":5555"));
        Reject(() => ParseTracker(tracker.Replace(unit, "x")));
        Reject(() => ParseTracker(tracker.Replace(unit, "-invalid")));

        const string device = "List of devices attached\r\nDEMO-0001\tdevice\r\n";
        CheckDevice(device, unit, true);
        CheckDevice("* daemon started successfully *\n" + device, unit, true);
        CheckDevice(device + "PHONE-02\tdevice\n", unit, false);
        Reject(() => CheckDevice(device + "PHONE-02\tdevice\n", unit, true));
        Reject(() => CheckDevice(device.Replace("0001", "0002"), unit, false));
        Reject(() => CheckDevice(device.Replace("\tdevice", "\toffline"), unit, true));
        Reject(() => CheckDevice(device.Replace("\tdevice", "\tunauthorized"), unit, false));
        Reject(() => CheckDevice(device + device, unit, false));

        const string saved = "000081B6 05A8E7BD 6B2FC4AF hdlog.tgz";
        var file = ParseReport("000041ed 00000000 61666363 .\r\n " + saved + "\r\n");
        Check(file == new Report(94955453, 0x6B2FC4AF));
        Check(file?.Modified?.ToUnixTimeSeconds() == 0x6B2FC4AF);
        Check(ParseReport("000081b6 00000000 00000000 hdlog.tgz")?.Modified == null);
        Check(ParseReport("") == null);
        Check(ParseReport(saved + ".old") == null);
        Reject(() => ParseReport(saved.Replace("000081B6", "0000a1ff")));
        Reject(() => ParseReport(saved.Replace("000081B6", "000041ed")));
        Reject(() => ParseReport(saved + "\n" + saved));
        Reject(() => ParseReport(saved.Replace("05A8E7BD", "ZZZZZZZZ")));
        Reject(() => ParseReport("hdlog.tgz"));
        Check(!IsFresh(file, file));
        Check(!IsFresh(null, file));
        Check(!IsFresh(new Report(1, 1), file));
        Check(!IsFresh(new Report(1, 0x6B2FC4AF), file));
        Check(!IsFresh(new Report(0, 0x6B2FC4B0), file));
        Check(IsFresh(file, null));
        Check(IsFresh(new Report(94955453, 0x6B2FC4B0), file));
    }

    private static void Check(bool ok, [CallerLineNumber] int line = 0)
    {
        if (!ok) throw new Exception($"UsbMapTests failed on line {line}");
    }

    private static void Reject(Action operation, [CallerLineNumber] int line = 0)
    {
        try { operation(); }
        catch (InvalidOperationException ex) when (!ex.Message.Contains("DEMO-")) { return; }
        throw new Exception($"UsbMapTests expected a safe error on line {line}");
    }
}
