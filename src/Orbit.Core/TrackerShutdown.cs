namespace Orbit.Core;

/// <summary>One power-off attempt followed by read-only confirmation before exit.</summary>
public static class TrackerShutdown
{
    private const string HubConflict = "VIVE Hub is running. Some trackers may still be on.";
    private const string Unknown = "Could not verify all tracker connections.";
    private const string Unconfirmed = "Some trackers may still be on.";
    private const int TimeoutMs = 4000;

    /// <summary>Call on a worker thread. A null result means no exit warning is needed.</summary>
    public static string? PowerOff(ViveMonitor monitor, Func<bool> hubRunning) =>
        Execute(monitor.Read, hubRunning,
            (snapshot, selected, action, stop) => TrackerActions.Send(monitor, snapshot, selected, action, stop),
            () => Environment.TickCount64, Thread.Sleep);

    internal static string? Execute(Func<TrackerSnapshot> read, Func<bool> hubRunning,
        Action<TrackerSnapshot, IReadOnlyList<TrackerState>, TrackerAction, Func<bool>> send,
        Func<long> clock, Action<int> delay)
    {
        bool conflict = false;
        bool attempted = false;
        bool StopRequested() => conflict |= hubRunning();
        try
        {
            var before = read();
            if (before.HubRunning || StopRequested()) return HubConflict;
            if (before.Warning != null) return Unknown;

            // Keep the host available while the other trackers shut down.
            var targets = before.Trackers.Where(t => t.Connected)
                .OrderBy(t => t.IsHost == true).ToArray();
            var active = before.Trackers.Where(t => t.Connected || t.RadioConnected == true).ToArray();
            if (active.Length == 0) return null;
            if (!TrackerActions.CanPowerOffAll(before)) return Unknown;

            attempted = true;
            send(before, targets, TrackerAction.PowerOff, StopRequested);
            long started = clock();
            while (true)
            {
                var now = read();
                if (now.HubRunning || StopRequested()) return HubConflict;
                if (!now.ServerRunning || now.ServerStarted != before.ServerStarted ||
                    now.DongleConnected != true || now.Warning != null ||
                    !string.Equals(now.DongleSerial, before.DongleSerial, StringComparison.OrdinalIgnoreCase))
                    return Unknown;

                // A removed dongle or a disappearing inventory entry is not a
                // disconnect acknowledgement. Radio status may briefly be null
                // between a server disconnect and the next full radio dump.
                if (now.Trackers.All(t => !t.Connected && t.RadioConnected != true) &&
                    active.All(t => now.Trackers.Count(current =>
                        string.Equals(current.Serial, t.Serial, StringComparison.OrdinalIgnoreCase)) == 1))
                    return null;

                long remaining = TimeoutMs - (clock() - started);
                if (remaining <= 0) return Unconfirmed;
                delay((int)Math.Min(200, remaining));
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // A send may already have succeeded for one or more trackers. Never
            // retry the batch or expose device identifiers in the exit dialog.
            if (conflict) return HubConflict;
            return attempted ? Unconfirmed : Unknown;
        }
    }
}
