namespace Orbit.Core;

public enum TrackerAction { Find, PowerOff }

/// <summary>Use the UI snapshot to select the targets. Re-read the live
/// inventory and check its radio mapping again before each individual send.</summary>
public static class TrackerActions
{
    internal static bool ValidAddress(string? value) => value is { Length: 12 } &&
        value.StartsWith("233", StringComparison.Ordinal) && value[3] is >= '0' and <= '4' &&
        value.All(Uri.IsHexDigit);

    public static bool CanControl(TrackerSnapshot? data, TrackerState target)
    {
        if (data is not { ServerRunning: true, HubRunning: false, DongleConnected: true, Warning: null } ||
            !WirelessDongle.IsVivePath(data.DongleSerial) || !target.Connected ||
            target.RadioConnected != true || !ValidAddress(target.RadioAddress) ||
            string.IsNullOrWhiteSpace(target.Serial)) return false;
        var prefix = target.RadioAddress![..4];
        return data.Trackers.Count(t => t.RadioAddress?.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) == true) == 1 &&
            data.Trackers.Count(t => string.Equals(t.Serial, target.Serial, StringComparison.OrdinalIgnoreCase)) == 1 &&
            data.Trackers.Any(t => t.Connected && t.RadioConnected == true &&
                t.Serial == target.Serial && t.RadioAddress == target.RadioAddress);
    }

    public static bool CanPowerOffAll(TrackerSnapshot? data) =>
        data != null && data.Trackers.Any(t => t.Connected) &&
        data.Trackers.Where(t => t.Connected).All(t => CanControl(data, t));

    public static void Send(ViveMonitor monitor, TrackerSnapshot shown, IReadOnlyList<TrackerState> selected,
        TrackerAction action, Func<bool> shouldStop)
    {
        using var dongle = WirelessDongle.Open(shown.DongleSerial ?? "");
        Execute(shown, selected, action, monitor.Read, shouldStop, dongle.Send, Thread.Sleep);
    }

    internal static void Execute(TrackerSnapshot shown, IReadOnlyList<TrackerState> selected, TrackerAction action,
        Func<TrackerSnapshot> refresh, Func<bool> shouldStop, Action<string, TrackerAction> send, Action<int> delay)
    {
        if (selected.Count is < 1 or > 5 || (action == TrackerAction.Find && selected.Count != 1) ||
            (action != TrackerAction.Find && action != TrackerAction.PowerOff) ||
            selected.DistinctBy(t => t.Serial).Count() != selected.Count ||
            !selected.All(t => CanControl(shown, t)))
            throw new InvalidOperationException("The selected trackers are not available.");
        for (int i = 0; i < selected.Count; i++)
        {
            if (i > 0) delay(180);
            var state = refresh();
            if (!string.Equals(state.DongleSerial, shown.DongleSerial, StringComparison.OrdinalIgnoreCase) ||
                !CanControl(state, selected[i]) || shouldStop())
                throw new InvalidOperationException("The connection changed. No further requests were sent.");
            send(selected[i].RadioAddress!, action);
        }
    }
}
