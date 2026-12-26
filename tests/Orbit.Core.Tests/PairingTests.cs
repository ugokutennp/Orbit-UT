using System.Runtime.CompilerServices;
using Orbit.Core;

// All test data is synthetic. The only channel used here records commands in memory.
internal static class PairingTests
{
    private sealed class Recorder : PairingSession.IChannel
    {
        public readonly List<(int Mask, bool Start)> Reports = [];
        public void Pair(int mask, bool start) => Reports.Add((mask, start));
        public void Dispose() { }
    }

    internal static int Run()
    {
        int count = 0;
        void Check(bool ok, [CallerLineNumber] int line = 0)
        {
            if (!ok) throw new Exception($"PairingTests failed on line {line}");
            count++;
        }
        void Reject(Action attempt, [CallerLineNumber] int line = 0)
        {
            try { attempt(); }
            catch (InvalidOperationException) { count++; return; }
            throw new Exception($"PairingTests expected refusal on line {line}");
        }

        for (int slot = 0; slot < 5; slot++)
        {
            foreach (bool start in new[] { false, true })
            {
                byte[] report = WirelessDongle.BuildPairingReport(1 << slot, start);
                byte[] expected = new byte[65];
                expected[1] = 0x1D;
                expected[2] = 9;
                expected[3] = start ? (byte)0 : (byte)2;
                expected[4] = 1;
                expected[5 + slot] = 1;
                Check(report.SequenceEqual(expected));
            }
        }
        foreach (int mask in new[] { -1, 0, 32, 33 })
        {
            bool rejected = false;
            try { WirelessDongle.BuildPairingReport(mask, true); }
            catch (Exception e) when (e is ArgumentException or InvalidDataException or InvalidOperationException)
            {
                rejected = true;
            }
            Check(rejected);
        }

        const string path = @"\\?\HID#VID_0BB4&PID_0350#6&1234ABCD&0&0000#{4D1E55B2-F16F-11CF-88CB-001111000030}";
        var old = new TrackerState("old", "Tracker A", 2, false, null, null, false, null);
        var added = new TrackerState("new", "Tracker B", 0, true, false, 80, false, null)
            { RadioAddress = "2331AAFF0001", RadioConnected = true };
        var before = new TrackerSnapshot(false, true, true, [old], null)
        {
            DongleSerial = path, ServerStarted = new DateTime(2025, 5, 2),
            RegisteredSlotMask = 1, FreeSlotMask = 30, PairingMask = 0
        };
        var complete = before with { RegisteredSlotMask = 3, FreeSlotMask = 28, Trackers = [old, added] };
        var blank = before with { Trackers = [], DongleSerial = null, RegisteredSlotMask = 0, FreeSlotMask = 31 };
        var channel = new Recorder();
        var current = before;
        bool hub = false;
        string? physicalPath = path;
        PairingSession Begin(Func<TrackerSnapshot>? refresh = null) =>
            PairingSession.Begin(refresh ?? (() => current), () => hub, () => physicalPath, _ => channel);

        Check(PairingSession.CanStart(before));
        Check(PairingSession.CanStart(blank));
        foreach (var invalid in new[]
        {
            before with { ServerRunning = false }, before with { HubRunning = true },
            before with { DongleConnected = null }, before with { Warning = "unknown" },
            before with { FreeSlotMask = 0 }, before with { FreeSlotMask = 32 },
            before with { RegisteredSlotMask = 3 }, before with { RegisteredSlotMask = 0 },
            before with { PairingMask = 2 }, before with { FreeSlotMask = null },
            before with { PairingMask = null }, before with { RegisteredSlotMask = null },
            before with { DongleSerial = null }, before with { DongleSerial = "unknown" },
            before with { Trackers = [old, old] }
        }) Check(!PairingSession.CanStart(invalid));

        int reads = 0;
        Reject(() => Begin(() => ++reads == 1 ? before : complete));
        physicalPath = null;
        Reject(() => Begin());
        physicalPath = path.Replace("ABCD", "FFFF");
        Reject(() => Begin());
        physicalPath = path;
        hub = true;
        Reject(() => Begin());
        hub = false;
        Check(channel.Reports.Count == 0);

        var session = Begin();
        Check(channel.Reports is [(2, true)]);
        Reject(() => Begin());
        foreach (var pending in new[]
        {
            before, before with { PairingMask = 2 },
            before with { Trackers = [added with { Serial = old.Serial }] },
            complete with { ServerStarted = before.ServerStarted!.Value.AddSeconds(5) },
            complete with { PairingMask = 2 }, complete with { FreeSlotMask = null },
            complete with { DongleSerial = path.Replace("ABCD", "FFFF") },
            complete with { RegisteredSlotMask = 5, FreeSlotMask = 26 },
            complete with { Trackers = [added] },
            complete with { Trackers = [old, added with { Serial = "OLD" }] },
            complete with { Trackers = [old, added with { Connected = false }] },
            complete with { Trackers = [old, added with { RadioAddress = "2332AAFF0001" }] },
            complete with { Trackers = [old, added with { RadioConnected = false }] }
        }) Check(!session.IsComplete(pending));
        Check(session.IsComplete(complete));
        session.Stop();
        Check(channel.Reports is [(2, true)]);

        channel.Reports.Clear();
        current = blank;
        session = Begin();
        current = blank with { PairingMask = 1 };
        session.Stop();
        session.Stop();
        Check(channel.Reports is [(1, true), (1, false)]);

        channel.Reports.Clear();
        current = before;
        session = Begin();
        current = before with { FreeSlotMask = null };
        Reject(session.Stop);
        Check(channel.Reports is [(2, true)]);

        channel.Reports.Clear();
        current = before;
        session = Begin();
        hub = true;
        Reject(session.Stop);
        hub = false;
        Check(channel.Reports is [(2, true)]);

        // The target filled between the two cancellation checks.
        channel.Reports.Clear();
        reads = 0;
        session = Begin(() => ++reads < 4 ? before : complete);
        session.Stop();
        Check(reads == 4 && channel.Reports is [(2, true)]);
        return count;
    }
}
