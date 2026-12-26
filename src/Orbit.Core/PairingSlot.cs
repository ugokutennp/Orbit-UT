namespace Orbit.Core;

public enum PairingSlotKind { Paired, Empty, Searching, Reserved, Unknown }

/// <summary>A physical radio slot, or an unnumbered registration when its slot is uncertain.</summary>
public sealed record PairingSlot(int? Index, TrackerState? Device, PairingSlotKind Kind)
{
    public static IReadOnlyList<PairingSlot> Describe(TrackerSnapshot data, int? target = null)
    {
        bool live = data is { ServerRunning: true, DongleConnected: true, Warning: null };
        var devices = new TrackerState?[5];
        var uncertain = new List<TrackerState>();
        foreach (var tracker in data.Trackers)
        {
            // Retain every registration, including offline trackers and devices on
            // multiple dongles. Never assume the display order is a radio index.
            if (tracker.Slot is not int slot || slot is < 0 or >= 5 ||
                data.Trackers.Count(t => t.Slot == slot) != 1 ||
                (live && data.RegisteredSlotMask is >= 0 and <= 31 &&
                    !HasBit(data.RegisteredSlotMask, slot)))
            {
                uncertain.Add(tracker);
                continue;
            }
            devices[slot] = tracker;
        }

        var result = new List<PairingSlot>(5);
        for (int i = 0; i < devices.Length; i++)
        {
            if (devices[i] is { } device)
                result.Add(new(i, device, PairingSlotKind.Paired));
            else if (uncertain.Count == 0)
                result.Add(new(i, null, live ? DescribeRadio(data, i, target) : PairingSlotKind.Unknown));
        }
        // With inconsistent registration data show just the inventory. Filling
        // gaps would imply we knew which of the remaining slots were really free.
        foreach (var tracker in uncertain)
            result.Add(new(null, tracker, PairingSlotKind.Paired));
        return result.AsReadOnly();
    }

    private static PairingSlotKind DescribeRadio(TrackerSnapshot data, int index, int? target)
    {
        if (HasBit(data.RegisteredSlotMask, index)) return PairingSlotKind.Reserved;
        // The local invitation is known immediately. A dongle status change can
        // arrive several seconds later. TrackerState.Searching means reconnecting.
        if (index == target || HasBit(data.PairingMask, index)) return PairingSlotKind.Searching;
        return HasBit(data.FreeSlotMask, index) ? PairingSlotKind.Empty : PairingSlotKind.Unknown;
    }

    private static bool HasBit(int? mask, int index) =>
        mask is >= 0 and <= 31 && (mask.Value & (1 << index)) != 0;
}
