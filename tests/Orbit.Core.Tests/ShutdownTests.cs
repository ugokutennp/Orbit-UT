using System.Runtime.CompilerServices;
using Orbit.Core;

// The sender and clock are in memory. No device is opened or queried.
internal static class ShutdownTests
{
    internal static int Run()
    {
        int count = 0;
        void Check(bool ok, [CallerLineNumber] int line = 0)
        {
            if (!ok) throw new Exception($"ShutdownTests failed on line {line}");
            count++;
        }

        const string path = @"\\?\HID#VID_0BB4&PID_0350#6&1234ABCD&0&0000#{4D1E55B2-F16F-11CF-88CB-001111000030}";
        var host = new TrackerState("A", "A", 0, true, true, 80, false, null)
            { RadioConnected = true, RadioAddress = "2330AABB0001", IsHost = true };
        var peer = host with { Serial = "B", Name = "B", DisplayIndex = 1, RadioAddress = "2331AABB0002", IsHost = false };
        var offA = host with { Connected = false, RadioConnected = null, RadioAddress = null };
        var offB = peer with { Connected = false, RadioConnected = false, RadioAddress = null };
        var waiting = offB with { RadioConnected = true };
        var on = new TrackerSnapshot(false, true, true, [host, peer], null)
            { DongleSerial = path, ServerStarted = new DateTime(2025, 5, 2) };
        var off = on with { Trackers = [offA, offB] };
        var sent = new List<(string Address, TrackerAction Action)>();
        long elapsed = 0;
        int batches = 0;

        string? Run(TrackerSnapshot initial, Func<TrackerSnapshot> poll, Func<bool>? hub = null,
            Action? onSend = null, Func<TrackerSnapshot>? recheck = null)
        {
            sent.Clear();
            elapsed = 0;
            batches = 0;
            bool first = true;
            TrackerSnapshot Read()
            {
                if (!first) return poll();
                first = false;
                return initial;
            }
            return TrackerShutdown.Execute(Read, hub ?? (() => false),
                (shown, targets, action, stop) =>
                {
                    batches++;
                    TrackerActions.Execute(shown, targets, action, recheck ?? (() => shown), stop,
                        (address, operation) =>
                        {
                            sent.Add((address, operation));
                            onSend?.Invoke();
                        }, _ => { });
                }, () => elapsed, ms => elapsed += ms);
        }

        Check(Run(off, () => on) == null && batches == 0);
        Check(Run(on with { Trackers = [] }, () => on) == null && batches == 0);
        Check(Run(on with { HubRunning = true }, () => off) != null && batches == 0);
        Check(Run(on, () => off, () => true) != null && batches == 0);
        Check(Run(off with { Warning = "unknown" }, () => off) != null && batches == 0);
        Check(Run(off with { Trackers = [waiting] }, () => off) != null && batches == 0);
        Check(Run(on with { Trackers = [host, peer with { RadioAddress = null }] }, () => off) != null &&
            batches == 0);

        Check(Run(on, () => elapsed < 600 ? on : off) == null);
        Check(elapsed == 600 && batches == 1);
        Check(sent is [("2331AABB0002", TrackerAction.PowerOff), ("2330AABB0001", TrackerAction.PowerOff)]);
        Check(Run(on with { Trackers = [host, offB] }, () => off) == null &&
            sent is [("2330AABB0001", TrackerAction.PowerOff)]);
        Check(Run(on, () => on) != null && elapsed == 4000 && batches == 1 && sent.Count == 2);
        Check(Run(on, () => off with { Trackers = [offA, waiting] }) != null && elapsed == 4000);
        Check(Run(on, () => off with { Trackers = [offA] }) != null && batches == 1);
        Check(Run(on, () => off with { Trackers = [offA, offB, peer with { Serial = "C" }] }) != null &&
            batches == 1 && sent.Count == 2);
        foreach (var lost in new[]
        {
            off with { ServerRunning = false }, off with { HubRunning = true },
            off with { ServerStarted = on.ServerStarted!.Value.AddMinutes(1) },
            off with { DongleConnected = false }, off with { DongleSerial = path.Replace("ABCD", "FFFF") },
            off with { Warning = "status unavailable" }
        }) Check(Run(on, () => lost) != null && batches == 1);

        Check(Run(on, () => off, () => sent.Count == 1) != null && sent.Count == 1 && batches == 1);
        Check(Run(on, () => off, recheck: () => off) != null && sent.Count == 0);
        var error = Run(on, () => off, onSend: () => throw new IOException("sensitive data"));
        Check(error != null && !error.Contains("sensitive") && batches == 1 && sent.Count == 1);
        Check(Run(on, () => throw new IOException()) != null && batches == 1);
        return count;
    }
}
