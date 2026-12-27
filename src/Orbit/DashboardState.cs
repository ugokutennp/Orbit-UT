using Orbit.Core;
using System.Text;

namespace Orbit;

// The native panel gets an ordered, redacted list. Hardware identifiers stay
// in the parent. An index is only valid for this exact set of control targets.
internal sealed record DashboardState(TrackerSnapshot? Data, bool Demo, int Lock)
{
    internal bool CanStart => Lock == 0 && Data?.ServerRunning == false && !Demo;
    internal bool CanPowerOffAll => Lock == 0 && (Demo ?
        Data?.Trackers.Any(t => t.Connected) == true : TrackerActions.CanPowerOffAll(Data));

    internal bool CanControl(TrackerState tracker) =>
        Lock == 0 && (Demo ? tracker.Connected : TrackerActions.CanControl(Data, tracker));

    internal bool SameTargets(DashboardState? previous)
    {
        if (previous == null || previous.Lock != Lock || previous.Demo != Demo) return false;
        var other = previous.Data;
        if (ReferenceEquals(Data, other)) return true;
        if (Data == null || other == null || Data.ServerRunning != other.ServerRunning ||
            Data.ServerStarted != other.ServerStarted || Data.DongleConnected != other.DongleConnected ||
            Data.DongleSerial != other.DongleSerial || Data.Trackers.Count != other.Trackers.Count ||
            CanStart != previous.CanStart || CanPowerOffAll != previous.CanPowerOffAll) return false;
        for (int i = 0; i < Data.Trackers.Count; i++)
        {
            var a = Data.Trackers[i];
            var b = other.Trackers[i];
            if (a.Serial != b.Serial || a.Slot != b.Slot || a.DisplayIndex != b.DisplayIndex ||
                a.RadioAddress != b.RadioAddress || a.RadioConnected != b.RadioConnected ||
                a.Connected != b.Connected || CanControl(a) != previous.CanControl(b)) return false;
        }
        return true;
    }

    private static int Flag(bool? flag) => flag switch { true => 1, false => 0, null => -1 };

    internal string Encode(int revision, bool hideSerial)
    {
        bool running = Data?.ServerRunning == true;
        int count = Math.Min(Data?.Trackers.Count ?? 0, 5);
        var line = new StringBuilder(192);
        line.Append(FormattableString.Invariant(
            $"state {revision} {Flag(Demo)} {Flag(running)} {Flag(Data?.DongleConnected)} {Lock} {Flag(CanPowerOffAll)} {Flag(CanStart)} {count}"));
        for (int index = 0; index < count; index++)
        {
            var t = Data!.Trackers[index];
            int status = !running ? 6 : t.Connected ? t.Tracking switch { true => 5, false => 4, null => 3 } :
                t.RadioConnected == true ? 2 : t.Searching ? 1 : 0;
            int battery = t.Connected ? t.Battery ?? -1 : -1;
            int charging = Flag(t.Connected && t.Charging);
            int role = Flag(t.Connected ? t.IsHost : null);
            int map = t.MapLabel switch
            {
                "Synced" => 1, "Syncing" => 2, "No map" => 3,
                "Ready" or "Map loaded" => 4, _ => 0
            };
            string suffix = TrackerRow.SerialFor(t, hideSerial);
            if (suffix.Length != 4 || !suffix.All(char.IsAsciiLetterOrDigit)) suffix = "-";
            line.Append(FormattableString.Invariant(
                $" {t.DisplayIndex + 1} {status} {battery} {charging} {role} {map} {Flag(CanControl(t))} {suffix}"));
        }
        return line.ToString();
    }
}
