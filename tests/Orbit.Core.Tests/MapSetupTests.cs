using System.Runtime.CompilerServices;
using Orbit.Core;

// Policy checks only. No installed software, live monitor or hardware is needed.
internal static class MapSetupTests
{
    internal static int Run()
    {
        int count = 0;
        void Check(TrackerSnapshot? data, bool allowed = false, bool hubRunning = false,
            bool setupRunning = false, bool pairing = false, bool installed = true,
            [CallerLineNumber] int line = 0)
        {
            string? reason = MapSetupPolicy.BlockReason(data, hubRunning, setupRunning, pairing, installed);
            if (allowed ? reason != null : string.IsNullOrWhiteSpace(reason) || !reason.Any(char.IsAsciiLetter))
                throw new Exception($"MapSetupTests failed on line {line}");
            count++;
        }

        var first = new TrackerState("A", "Tracker A", 0, true, null, null, false, null);
        var offline = first with { Serial = "B", Name = "Tracker B", DisplayIndex = 1, Connected = false };
        var ready = new TrackerSnapshot(false, true, true, [first], null);

        // First-time setup can start before any map, host or radio details arrive.
        Check(ready, allowed: true);
        Check(ready with { PairingMask = 0 }, allowed: true);
        Check(ready with { Trackers = [offline, first with
            { Tracking = false, HasMap = false, IsHost = false, RadioConnected = null }] }, allowed: true);
        Check(ready with { Trackers = [first with
            { Tracking = true, HasMap = true, IsHost = true, MapStatus = 6 }] }, allowed: true);

        Check(null);
        Check(ready with { ServerRunning = false });
        Check(ready with { DongleConnected = false });
        Check(ready with { DongleConnected = null });
        Check(ready with { Warning = "Status unavailable." });
        Check(ready with { HubRunning = true });
        Check(ready, hubRunning: true);
        Check(ready, setupRunning: true);
        Check(ready, pairing: true);
        Check(ready with { PairingMask = 0 }, pairing: true);
        Check(ready with { PairingMask = 1 });
        Check(ready with { PairingMask = 16 });
        Check(ready with { PairingMask = 31 });
        Check(ready, installed: false);
        Check(ready with { Trackers = [] });
        Check(ready with { Trackers = [offline] });
        Check(ready with { Trackers = [offline with { RadioConnected = true }] });
        return count;
    }
}
