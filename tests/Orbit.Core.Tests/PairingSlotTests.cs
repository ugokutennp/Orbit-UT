using System.Runtime.CompilerServices;
using Orbit.Core;
using static Orbit.Core.PairingSlotKind;

internal static class PairingSlotTests
{
    private sealed class RecordedChannel : PairingSession.IChannel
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
            if (!ok) throw new Exception($"PairingSlotTests failed on line {line}");
            count++;
        }

        var a = new TrackerState("A", "Left", 0, false, null, null, false, null)
            { Slot = 4, Searching = true };
        var b = a with { Serial = "B", Name = "Right", Slot = 2, DisplayIndex = 1 };
        var data = new TrackerSnapshot(false, true, true, [a, b], null)
            { RegisteredSlotMask = 20, PairingMask = 0, FreeSlotMask = 11 };
        var slots = PairingSlot.Describe(data);
        Check(slots.Select(s => s.Index).SequenceEqual(new int?[] { 0, 1, 2, 3, 4 }));
        Check(slots.Select(s => s.Kind).SequenceEqual(new[] { Empty, Empty, Paired, Empty, Paired }));
        Check(slots[2].Device == b && slots[4].Device == a);
        Check(PairingSlot.Describe(data, 3)[3].Kind == Searching);
        Check(PairingSlot.Describe(data, 4)[4].Kind == Paired);
        Check(PairingSlot.Describe(data, -1).SequenceEqual(slots));
        Check(PairingSlot.Describe(data, 5).SequenceEqual(slots));
        Check(PairingSlot.Describe(data with { PairingMask = 9 }).Count(s => s.Kind == Searching) == 2);
        Check(PairingSlot.Describe(data with { RegisteredSlotMask = 21, FreeSlotMask = 10 }, 0)[0]
            is { Kind: Reserved, Device: null });
        Check(PairingSlot.Describe(data with { FreeSlotMask = null }).Count(s => s.Kind == Unknown) == 3);
        Check(PairingSlot.Describe(data with { FreeSlotMask = 32 }).Count(s => s.Kind == Unknown) == 3);
        Check(PairingSlot.Describe(data with { DongleConnected = false }, 1).Count(s => s.Kind == Unknown) == 3);
        Check(PairingSlot.Describe(data with { Warning = "unavailable" }).All(s => s.Kind is Paired or Unknown));
        Check(PairingSlot.Describe(new TrackerSnapshot(false, false, null, [], null))
            .Count(s => s.Kind == Unknown) == 5);

        var mismatch = PairingSlot.Describe(data with { RegisteredSlotMask = 4, FreeSlotMask = 27 });
        Check(mismatch.Count == 2 && mismatch.All(s => s.Kind == Paired));
        Check(mismatch.Single(s => s.Device == a).Index == null && mismatch.Single(s => s.Device == b).Index == 2);
        var ambiguous = PairingSlot.Describe(data with { Trackers = [a, b with { Slot = 4 }] });
        Check(ambiguous.Count == 2 && ambiguous.All(s => s.Device != null && s.Index == null));
        var several = Enumerable.Range(0, 7).Select(i => a with { Serial = $"Test{i}", Slot = null }).ToArray();
        var unnumbered = PairingSlot.Describe(data with { Trackers = several });
        Check(unnumbered.Select(s => s.Device).SequenceEqual(several) && unnumbered.All(s => s.Index == null));

        // A synthetic HTC inventory uses reverse display order.
        using (var fixture = new Fixture())
        {
            fixture.Connect();
            fixture.Slots("0/0/0/0/0", "1/1/0/0/0", "0/0/0/0/0");
            var initial = fixture.Read();
            Check(initial.Trackers is [{ Serial: "B", Slot: 1, DisplayIndex: 0 }, { Serial: "A", Slot: 0, DisplayIndex: 1 }]);
            Check(PairingSlot.Describe(initial)[0].Device?.Serial == "A");
            fixture.Write(Fixture.Identity(0, "B"));
            var relocated = fixture.Read();
            Check(relocated.Trackers is [{ Serial: "B", Slot: 0 }, { Serial: "A", Slot: null }]);
            Check(PairingSlot.Describe(relocated).Count == 2);
            File.WriteAllText(fixture.Config, Fixture.Inventory.Replace("\"Dongles\":[", "\"Dongles\":[{\"Trackers\":[]},"));
            Check(PairingSlot.Describe(fixture.Read()).All(s => s.Index == null && s.Device != null));
        }

        // TargetSlot is a zero-based index, not a mask or an on-screen position.
        const string path = @"\\?\HID#VID_0BB4&PID_0350#6&1234ABCD&0&0000#{4D1E55B2-F16F-11CF-88CB-001111000030}";
        var before = data with { DongleSerial = path, Trackers = [a with { Slot = 0 }, b with { Slot = 1 }],
            RegisteredSlotMask = 3, FreeSlotMask = 28 };
        var channel = new RecordedChannel();
        var session = PairingSession.Begin(() => before, () => false, () => path, _ => channel);
        try
        {
            Check(session.TargetSlot == 2 && channel.Reports is [(4, true)]);
            Check(PairingSlot.Describe(before, session.TargetSlot)[2].Kind == Searching);
        }
        finally { session.Stop(); }
        Check(channel.Reports is [(4, true), (4, false)]);
        return count;
    }
}
