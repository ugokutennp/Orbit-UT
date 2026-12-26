using System.Numerics;

namespace Orbit.Core;

/// <summary>One user-initiated invitation for one empty radio slot.</summary>
public sealed class PairingSession
{
    private static readonly object Gate = new();
    private static PairingSession? _active;
    private static readonly StringComparer Equal = StringComparer.OrdinalIgnoreCase;
    private const string Unconfirmed = "Unable to confirm the pairing slot. Check the dongle connection and try again.";
    private const string Changed = "The dongle or tracker list changed. Check the connected trackers and try again.";

    private readonly Func<TrackerSnapshot> _read;
    private readonly Func<bool> _hubRunning;
    private readonly Func<string?> _singlePath;
    private readonly Func<string, IChannel> _open;
    private readonly string _path;
    private readonly DateTime? _serverStarted;
    private readonly HashSet<string> _serials;
    private readonly int _registered;
    private readonly int _bit;
    private bool _finished;

    /// <summary>The zero-based radio slot selected by this invitation.</summary>
    public int TargetSlot { get; }

    private PairingSession(TrackerSnapshot before, string path, Func<TrackerSnapshot> read,
        Func<bool> hubRunning, Func<string?> singlePath, Func<string, IChannel> open)
    {
        _read = read;
        _hubRunning = hubRunning;
        _singlePath = singlePath;
        _open = open;
        _path = path;
        _serverStarted = before.ServerStarted;
        _serials = before.Trackers.Select(t => t.Serial).ToHashSet(Equal);
        _registered = before.RegisteredSlotMask!.Value;
        int free = before.FreeSlotMask!.Value;
        // Each flag selects a slot. Restrict the invitation to the lowest free bit
        // so a second tracker cannot consume a different slot in this session.
        _bit = free & -free;
        TargetSlot = BitOperations.TrailingZeroCount((uint)_bit);
    }

    private static bool Reliable(TrackerSnapshot snapshot) =>
        snapshot is { ServerRunning: true, HubRunning: false, DongleConnected: true, Warning: null,
            FreeSlotMask: >= 0 and <= 31, RegisteredSlotMask: >= 0 and <= 31, PairingMask: >= 0 and <= 31 } &&
        (snapshot.RegisteredSlotMask & snapshot.FreeSlotMask) == 0 &&
        snapshot.Trackers.All(t => !string.IsNullOrWhiteSpace(t.Serial)) &&
        snapshot.Trackers.DistinctBy(t => t.Serial, Equal).Count() == snapshot.Trackers.Count &&
        (WirelessDongle.IsVivePath(snapshot.DongleSerial) ||
            snapshot is { DongleSerial: null, Trackers.Count: 0, RegisteredSlotMask: 0, FreeSlotMask: 31 });

    public static bool CanStart(TrackerSnapshot snapshot) =>
        Reliable(snapshot) && snapshot.PairingMask == 0 && snapshot.FreeSlotMask > 0 &&
        (snapshot.RegisteredSlotMask | snapshot.FreeSlotMask) == 31 &&
        BitOperations.PopCount((uint)snapshot.RegisteredSlotMask!.Value) == snapshot.Trackers.Count;

    public static PairingSession Start(ViveMonitor monitor, Func<bool> hubRunning) =>
        Begin(monitor.Read, hubRunning, WirelessDongle.SinglePath, path => new Channel(path));

    internal static PairingSession Begin(Func<TrackerSnapshot> read, Func<bool> hubRunning,
        Func<string?> singlePath, Func<string, IChannel> open)
    {
        lock (Gate)
        {
            if (_active != null) throw new InvalidOperationException("Pairing is already in progress.");
            var before = read();
            if (!CanStart(before) || hubRunning()) throw new InvalidOperationException(Unconfirmed);
            string? path = singlePath();
            if (path == null || !WirelessDongle.IsVivePath(path) ||
                (before.DongleSerial != null && !Equal.Equals(before.DongleSerial, path)))
                throw new InvalidOperationException("Connect a single VIVE Wireless Dongle to start pairing.");

            var session = new PairingSession(before, path, read, hubRunning, singlePath, open);
            using var channel = open(path);
            var now = session.Verify();
            if (!CanStart(now) || now.RegisteredSlotMask != session._registered ||
                now.FreeSlotMask != before.FreeSlotMask || !session.SameInventory(now))
                throw new InvalidOperationException(Changed);
            channel.Pair(session._bit, true);
            return _active = session;
        }
    }

    private bool SameInventory(TrackerSnapshot snapshot) =>
        _serials.SetEquals(snapshot.Trackers.Select(t => t.Serial));

    private bool SameServer(TrackerSnapshot snapshot) =>
        Reliable(snapshot) && snapshot.ServerStarted == _serverStarted &&
        (Equal.Equals(snapshot.DongleSerial, _path) || (snapshot.DongleSerial == null && _serials.Count == 0));

    private TrackerSnapshot Verify()
    {
        if (!Equal.Equals(_singlePath(), _path)) throw new InvalidOperationException(Changed);
        var now = _read();
        if (!SameServer(now) || _hubRunning()) throw new InvalidOperationException(Unconfirmed);
        return now;
    }

    public bool IsComplete(TrackerSnapshot snapshot)
    {
        lock (Gate)
        {
            if (_finished || !SameServer(snapshot) || snapshot.PairingMask != 0 ||
                snapshot.RegisteredSlotMask != (_registered | _bit) ||
                snapshot.Trackers.Count != _serials.Count + 1 ||
                !_serials.IsSubsetOf(snapshot.Trackers.Select(t => t.Serial))) return false;

            // An old tracker reconnecting, a mere radio event, and a JSON change
            // on their own are not evidence that the requested slot was paired.
            var added = snapshot.Trackers.Single(t => !_serials.Contains(t.Serial));
            if (!TrackerActions.CanControl(snapshot, added) ||
                (1 << (added.RadioAddress![3] - '0')) != _bit) return false;
            Finish();
            return true;
        }
    }

    public void Stop()
    {
        lock (Gate)
        {
            if (_finished) return;
            try
            {
                if (!CanClose(Verify())) return;
                using var channel = _open(_path);
                if (CanClose(Verify())) channel.Pair(_bit, false);
            }
            finally { Finish(); }
        }
    }

    private bool CanClose(TrackerSnapshot now)
    {
        // Never restart the radio for a slot that has acquired a registration.
        if ((now.RegisteredSlotMask & _bit) != 0) return false;
        if ((now.FreeSlotMask & _bit) == 0 || (now.PairingMask & ~_bit) != 0 ||
            now.RegisteredSlotMask != _registered || !SameInventory(now))
            throw new InvalidOperationException(Changed);
        return true;
    }

    private void Finish()
    {
        _finished = true;
        if (ReferenceEquals(_active, this)) _active = null;
    }

    internal interface IChannel : IDisposable
    {
        void Pair(int mask, bool start);
    }

    private sealed class Channel(string path) : IChannel
    {
        private readonly WirelessDongle _device = WirelessDongle.Open(path);
        public void Pair(int mask, bool start) => _device.Pair(mask, start);
        public void Dispose() => _device.Dispose();
    }
}
