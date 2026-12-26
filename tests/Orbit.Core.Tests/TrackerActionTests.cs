using Orbit.Core;
using System.Runtime.CompilerServices;

// Synthetic messages and injected delegates only. Never open a HID handle.
internal static class TrackerActionTests
{
    internal static int Run()
    {
        int passed = 0;
        void Check(bool ok, [CallerLineNumber] int line = 0)
        {
            if (!ok) throw new Exception($"TrackerActionTests failed on line {line}");
            passed++;
        }
        void Reject<T>(Action test, [CallerLineNumber] int line = 0) where T : Exception
        {
            try { test(); }
            catch (T) { passed++; return; }
            throw new Exception($"Expected {typeof(T).Name} on line {line}");
        }

        const string path = @"\\?\HID#VID_0BB4&PID_0350#6&1234ABCD&0&0000#{4D1E55B2-F16F-11CF-88CB-001111000030}";
        const string address = "2331ABCD0002";
        var a = new TrackerState("A", "A", 0, true, true, 90, false, null)
            { RadioConnected = true, RadioAddress = address };
        var b = a with { Serial = "B", DisplayIndex = 1, RadioAddress = "2334ACDC0001" };
        var shown = new TrackerSnapshot(false, true, true, [a, b], null) { DongleSerial = path };
        Check(TrackerActions.CanPowerOffAll(shown));
        Check(WirelessDongle.IsVivePath(path.ToLowerInvariant()));
        foreach (string? bad in new[] { null, "", @"\\.\PhysicalDrive0", @"C:\Test", path + "\n", path + ":x",
                     path.Replace("0350", "0351"), path.Replace("0BB4", "FFFF"), path.Replace("1234ABCD", @"..\X"),
                     path.Replace("1234ABCD", new string('F', 300)) })
        {
            Check(!WirelessDongle.IsVivePath(bad));
            Check(!TrackerActions.CanControl(shown with { DongleSerial = bad }, a));
        }

        foreach (var (action, command, size) in new[] {
            (TrackerAction.PowerOff, "415046", 3), (TrackerAction.Find, "414854312C312C312C31", 10) })
        {
            byte[] report = WirelessDongle.BuildReport(address, action);
            Check(report.Length == 65 && report[0] == 0 && report[1] == 0x18 && report[2] == 12 + size);
            Check(report[3] == 4 && Convert.ToHexString(report, 4, 6) == address);
            Check(report[10] == 0 && report[11] == 1 && report[12] == size);
            Check(Convert.ToHexString(report, 13, size) == command);
            Check(report.Skip(13 + size).All(value => value == 0));
            Check(report.AsSpan().IndexOf("APC"u8) < 0);
        }
        Check(Enum.GetValues<TrackerAction>().Length == 2);
        Reject<ArgumentOutOfRangeException>(() => WirelessDongle.BuildReport(address, (TrackerAction)255));
        foreach (string bad in new[] { "", "23310000AA", "2335ABCD0002", "FFFFFFFFFFFF", "2331XXXXXXXX", address + "00" })
            Reject<InvalidDataException>(() => WirelessDongle.BuildReport(bad, TrackerAction.PowerOff));

        var sent = new List<(string Address, TrackerAction Action)>();
        var delays = new List<int>();
        void Execute(TrackerState[] targets, TrackerAction action, Func<TrackerSnapshot>? refresh = null,
            Func<bool>? stop = null) =>
            TrackerActions.Execute(shown, targets, action, refresh ?? (() => shown), stop ?? (() => false),
                (radio, op) => sent.Add((radio, op)), delays.Add);

        Reject<InvalidOperationException>(() => Execute([], TrackerAction.PowerOff));
        Reject<InvalidOperationException>(() => Execute([a, a], TrackerAction.PowerOff));
        Reject<InvalidOperationException>(() => Execute([a, b], TrackerAction.Find));
        Reject<InvalidOperationException>(() => Execute([a], (TrackerAction)255));
        Reject<InvalidOperationException>(() => Execute([a], TrackerAction.Find, stop: () => true));
        foreach (TrackerSnapshot changed in new[] {
            shown with { HubRunning = true }, shown with { ServerRunning = false },
            shown with { Warning = "unavailable" }, shown with { DongleConnected = null },
            shown with { DongleSerial = path.Replace("ABCD", "EEFF") },
            shown with { Trackers = [a with { Connected = false }, b] },
            shown with { Trackers = [a with { RadioConnected = null }, b] },
            shown with { Trackers = [a with { RadioAddress = "2331FEED0002" }, b] },
            shown with { Trackers = [a, b with { RadioAddress = "2331FEED0002" }] },
            shown with { Trackers = [a, b with { Serial = "a" }] } })
            Reject<InvalidOperationException>(() => Execute([a], TrackerAction.PowerOff, () => changed));
        Check(sent.Count == 0 && delays.Count == 0);

        Execute([b], TrackerAction.Find);
        Check(sent.Count == 1 && sent[0] == (b.RadioAddress, TrackerAction.Find));
        sent.Clear();
        Execute([b, a], TrackerAction.PowerOff);
        Check(sent.Count == 2 && sent[0] == (b.RadioAddress, TrackerAction.PowerOff) &&
            sent[1] == (address, TrackerAction.PowerOff) && delays is [180]);
        sent.Clear();
        Reject<InvalidOperationException>(() => Execute([a, b], TrackerAction.PowerOff,
            () => sent.Count == 0 ? shown : shown with { Trackers = [a] }));
        Check(sent.Count == 1 && sent[0].Address == address);
        sent.Clear();
        Reject<InvalidOperationException>(() => Execute([b, a], TrackerAction.PowerOff, stop: () => sent.Count > 0));
        Check(sent.Count == 1 && sent[0].Address == b.RadioAddress);
        int attempts = 0;
        Reject<IOException>(() => TrackerActions.Execute(shown, [a, b], TrackerAction.PowerOff,
            () => shown, () => false, (_, _) => { attempts++; throw new IOException(); }, _ => { }));
        Check(attempts == 1);
        return passed;
    }
}
