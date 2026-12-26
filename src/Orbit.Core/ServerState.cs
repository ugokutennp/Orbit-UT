using System.Globalization;

namespace Orbit.Core;

internal sealed record LiveSample(bool? Tracking, int? Battery, bool Charging, DateTime Seen,
    bool? Host = null, bool? HasMap = null, int? MapStatus = null, int? MapState = null);

/// <summary>
/// A session-local view of events emitted by the Windows Ultimate Tracker service.
/// Status events identify a device by its dongle slot, NOT its display index.
/// </summary>
internal sealed class ServerState : ISessionEvents
{
    private readonly Dictionary<int, string> _serials = [];
    private readonly Dictionary<int, LiveSample> _connected = [];
    private readonly Dictionary<int, DateTime> _disconnected = [];
    private DateTime _dongleSince;
    internal bool? Dongle { get; private set; }
    internal bool HasConnectedDevice => _connected.Count != 0;

    internal int? OccupiedSlotsAt(DateTime timestamp)
    {
        if (Dongle != true || timestamp < _dongleSince || _disconnected.Values.Any(t => t > timestamp))
            return null;
        int mask = 0;
        foreach (int slot in _connected.Keys)
        {
            if (slot is < 0 or > 4) return null;
            mask |= 1 << slot;
        }
        return mask;
    }

    internal int? Resolve(Registration device, bool uniqueSlot)
    {
        if (Dongle == false) return null;
        foreach (var (slot, serial) in _serials)
            if (serial.Equals(device.Serial, StringComparison.OrdinalIgnoreCase))
                return slot;
        return uniqueSlot && !_serials.ContainsKey(device.Slot) ? device.Slot : null;
    }

    internal LiveSample? Lookup(int slot) => _connected.GetValueOrDefault(slot);

    internal bool AcceptsRadio(int slot, DateTime time) =>
        Dongle == true && time >= _dongleSince && time > _disconnected.GetValueOrDefault(slot);

    public void Accept(ReadOnlySpan<char> line, DateTime started)
    {
        if (line.Length < 25 || line[0] != '[') return;
        bool reset = line.Contains("Tracker Server Starts.", StringComparison.Ordinal) ||
                     line.Contains("---- Log End ----", StringComparison.Ordinal);
        // In standalone mode ServiceStatusToVHServer can only report "No connection
        // to VH server." The local dongle callback still precedes device updates.
        bool dongleAdded = line.Contains("OETServer::OnDongleAddedCB]", StringComparison.Ordinal) &&
                           line.Contains("Dongle is added.", StringComparison.Ordinal);
        bool dongleRemoved = line.Contains("OETServer::OnDongleRemovedCB]", StringComparison.Ordinal) ||
                             line.Contains("OETServer::OnDongleRemoveCB]", StringComparison.Ordinal);
        bool added = line.Contains("OETServer::AddTrackerCB]", StringComparison.Ordinal);
        bool removed = line.Contains("OETServer::RemoveTrackerCB]", StringComparison.Ordinal);
        bool service = line.Contains("OETServer::ServiceStatusToVHServer]", StringComparison.Ordinal);
        bool status = line.Contains("OETServer::DeviceStatusToVHServer]", StringComparison.Ordinal);
        bool identity = line.Contains("OETServer::GetDeviceInfoAndResponse]", StringComparison.Ordinal);
        if (!reset && !service && !status && !identity && !dongleAdded && !dongleRemoved && !added && !removed) return;
        if (!DateTime.TryParseExact(line.Slice(1, 23), "yyyy-MM-dd HH:mm:ss.fff",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) ||
            time.Ticks / TimeSpan.TicksPerMillisecond < started.Ticks / TimeSpan.TicksPerMillisecond)
            return;

        if (reset || dongleRemoved || dongleAdded)
        {
            Clear(reset ? null : dongleAdded, time);
            return;
        }
        if (removed || added)
        {
            var indexText = removed ? Field(line, "Remove tracker (", ')') : Field(line, "Add new tracker: (", ')');
            if (added && indexText.IsEmpty && line.Contains("resume it. ID:", StringComparison.Ordinal))
                indexText = Field(line, "resume it. ID: ", ',');
            if (!int.TryParse(indexText, NumberStyles.None, CultureInfo.InvariantCulture, out int index) ||
                index is < 0 or > 255) return;
            if (removed)
            {
                _disconnected[index] = time;
                _connected.Remove(index);
                _serials.Remove(index);
            }
            else if (Dongle != false && Number(line, "connection type: ") == 1)
            {
                // A later DeviceStatus event supplies the actual battery and tracking data.
                _connected.TryAdd(index, new LiveSample(null, null, false, time));
            }
            return;
        }
        if (service)
        {
            switch (Number(line, "dongle connected: "))
            {
                case 0: Clear(false, time); break;
                case 1:
                    if (Dongle != true) _dongleSince = time;
                    Dongle = true;
                    break;
            }
            return;
        }
        if (Number(line, "device index: ") is not int slot || slot is < 0 or > 255) return;
        if (identity)
        {
            if (Number(line, "result: ") != 0) return;
            var serial = Field(line, "sn: (", ')');
            if (serial.Length is > 0 and <= 128)
            {
                // Pairing can move a serial to a different slot during the same session.
                foreach (var (otherSlot, otherSerial) in _serials)
                {
                    if (slot != otherSlot && serial.Equals(otherSerial, StringComparison.OrdinalIgnoreCase))
                    {
                        _disconnected[otherSlot] = time;
                        _connected.Remove(otherSlot);
                        _serials.Remove(otherSlot);
                        break;
                    }
                }
                if (_serials.TryGetValue(slot, out var previous) &&
                    !serial.Equals(previous, StringComparison.OrdinalIgnoreCase))
                {
                    _disconnected[slot] = time;
                    _connected.Remove(slot);
                }
                _serials[slot] = serial.ToString();
            }
            return;
        }

        int? connected = Number(line, "connected: ");
        if (connected == 0 || Number(line, "is unpaired: ") == 1)
        {
            _disconnected[slot] = time;
            _connected.Remove(slot);
            _serials.Remove(slot);
            return;
        }
        if (connected != 1 || Dongle == false) return;

        // Observed in 1.2.5 and 1.2.7: 2 denotes a working 6-DoF pose.
        // 3–6 include loading, syncing and pose loss. Do not infer a specific cause.
        bool? tracking = Number(line, "tracking status: ") switch
        {
            2 => true,
            0 or 3 or 4 or 5 or 6 or 7 => false,
            _ => null
        };
        // The service emits zero while waiting for the first battery report.
        var battery = Number(line, "percentage: ");
        if (battery is not (>= 1 and <= 100)) battery = null;
        static bool? Flag(int? value) => value switch { 1 => true, 0 => false, _ => null };
        var host = Flag(Number(line, "is host: "));
        if (host == true)
        {
            foreach (var (key, previous) in _connected)
                if (key != slot && previous.Host == true)
                    _connected[key] = previous with { Host = null };
        }
        _connected[slot] = new LiveSample(tracking, battery, Number(line, "charging: ") == 1,
            Number(line, "bIsConnectedOnUSB: ") == 1 ? DateTime.MinValue : time,
            host, Flag(Number(line, "has map: ")), Number(line, "map status: "), Number(line, "map state: "));
    }

    private void Clear(bool? dongle, DateTime time)
    {
        _dongleSince = time;
        _disconnected.Clear();
        _serials.Clear();
        _connected.Clear();
        Dongle = dongle;
    }

    private static int? Number(ReadOnlySpan<char> line, string key) =>
        int.TryParse(Field(line, key, ','), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : null;

    private static ReadOnlySpan<char> Field(ReadOnlySpan<char> line, string key, char end)
    {
        int index = line.IndexOf(key, StringComparison.Ordinal);
        if (index < 0) return default;
        var rest = line[(index + key.Length)..];
        int limit = rest.IndexOf(end);
        if (limit < 0 && end != ',') return default;
        return (limit < 0 ? rest : rest[..limit]).Trim();
    }
}
