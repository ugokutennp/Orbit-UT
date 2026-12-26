using System.Globalization;
using System.Text.RegularExpressions;

namespace Orbit.Core;

/// <summary>
/// The radio log records changes, not a heartbeat. Pair rows within the same
/// status dump and keep only the latest dump for the active dongle session.
/// </summary>
internal sealed partial class RadioState : ISessionEvents
{
    private readonly Dictionary<int, (DateTime Time, string Value)> _addresses = [];
    private readonly Dictionary<int, (string Dongle, string Serial)> _bindings = [];
    private bool?[]? _connecting, _registered, _connected;
    private DateTime _began;
    private DateTime _pairingTime;
    private int? _pairing;
    internal (int Registered, int Connected, int Pairing)? Masks { get; private set; }
    internal DateTime Timestamp { get; private set; }

    // Only a positive link event carries a device address. A subsequent status dump
    // may corroborate it but must never restore an address after a disconnect.
    internal string? Address(Registration device, string dongle, ServerState state, DateTime seen)
    {
        int slot = device.Slot;
        if (!_addresses.TryGetValue(slot, out var link) || !state.AcceptsRadio(slot, link.Time) ||
            link.Time > seen || (Timestamp >= link.Time && Lookup(slot).Connected != true)) return null;

        // Never transfer a link to a different inventory entry on a JSON rewrite.
        // Only a fresh connection event can establish a different binding.
        var binding = (dongle, device.Serial);
        if (!_bindings.TryAdd(slot, binding) && _bindings[slot] != binding) return null;

        // A short radio identifier is not unique on all dongles. Reject both
        // ends of a collision, including peers missing from the inventory.
        foreach (var (other, address) in _addresses)
        {
            if (other != slot && address.Value.AsSpan(0, 4).SequenceEqual(link.Value.AsSpan(0, 4)))
                return null;
        }
        return link.Value;
    }

    [GeneratedRegex(@"Change Status:\s*Connected,\s*bt mac address: \(#([0-4])\)\(([0-9A-Fa-f]{2}(?: [0-9A-Fa-f]{2}){5})\)\s*$")]
    private static partial Regex Connection();

    private void ChangeLink(ReadOnlySpan<char> line, DateTime time)
    {
        Masks = null;
        _pairing = null;
        int marker = line.IndexOf("(#", StringComparison.Ordinal);
        if (marker < 0 || line.Length < marker + 4 || line[marker + 3] != ')' || line[marker + 2] is < '0' or > '4')
        {
            _addresses.Clear();
            _bindings.Clear();
            return;
        }
        int slot = line[marker + 2] - '0';
        _addresses.Remove(slot);
        _bindings.Remove(slot);
        if (_connected != null && slot < _connected.Length) _connected[slot] = null;
        Match match = Connection().Match(line.ToString());
        if (!match.Success || match.Groups[1].Value[0] - '0' != slot) return;
        string address = match.Groups[2].Value.Replace(" ", "").ToUpperInvariant();
        if (address is "000000000000" or "FFFFFFFFFFFF") return;
        _addresses[slot] = (time, address);
    }

    internal (bool? Connected, bool Searching) Lookup(int slot)
    {
        if (_connected == null || slot < 0 || slot >= _connected.Length ||
            (_registered != null && _registered.ElementAtOrDefault(slot) != true)) return default;
        var rf = _connected[slot];
        return (rf, rf == false && _connecting?.ElementAtOrDefault(slot) == true);
    }

    public void Accept(ReadOnlySpan<char> line, DateTime started)
    {
        if (line.Length < 25 || line[0] != '[' ||
            !DateTime.TryParseExact(line.Slice(1, 23), "yyyy-MM-dd HH:mm:ss.fff",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) ||
            time.Ticks / TimeSpan.TicksPerMillisecond < started.Ticks / TimeSpan.TicksPerMillisecond)
            return;

        if (line.Contains("---- Log End ----", StringComparison.Ordinal) ||
            line.Contains("==== Log Start ====", StringComparison.Ordinal))
        {
            _addresses.Clear();
            _bindings.Clear();
            _connected = _registered = _connecting = null;
            Masks = null;
            _pairing = null;
            Timestamp = default;
            return;
        }
        if (line.Contains("dumpPUMRFConnect]", StringComparison.Ordinal) &&
            line.Contains("Change Status:", StringComparison.Ordinal))
        {
            ChangeLink(line, time);
            return;
        }
        if (!line.Contains("dumpPUMRFQueryStatus]", StringComparison.Ordinal)) return;
        if (line.EndsWith("Rx Status:", StringComparison.Ordinal))
        {
            _connected = _registered = _connecting = null;
            Masks = null;
            _pairing = null;
        }
        else if (Flags(line, "Pairing:") is { } pairing)
        {
            _connected = _registered = _connecting = null;
            Masks = null;
            _pairing = Mask(pairing);
            _pairingTime = _began = time;
        }
        else if (Flags(line, "Connecting:") is { } connecting)
        {
            Masks = null;
            if (_connecting != null || _registered != null) _pairing = null;
            _began = time;
            _connected = _registered = null;
            _connecting = connecting;
        }
        else if (Flags(line, "Exist DB:") is { } registered)
        {
            Masks = null;
            if (_registered != null) _pairing = null;
            _registered = registered;
        }
        else if (Flags(line, "RF Connected:") is { } connected)
        {
            if (_connected != null || time < _began || time - _began > TimeSpan.FromSeconds(1))
                _connecting = _registered = null;
            Timestamp = time;
            _connected = connected;
            Masks = null;
            if (_pairing is int pairingMask && time >= _pairingTime &&
                time - _pairingTime <= TimeSpan.FromSeconds(1) &&
                Mask(_registered) is int db && Mask(connected) is int rf)
                Masks = (db, rf, pairingMask);
            _pairing = null;
            foreach (var (slot, link) in _addresses)
                if (time >= link.Time && Lookup(slot).Connected != true) _addresses.Remove(slot);
        }
    }

    private static int? Mask(bool?[]? flags)
    {
        if (flags?.Length != 5) return null;
        int mask = 0;
        for (int i = 0; i < flags.Length; i++)
        {
            if (flags[i] is not bool value) return null;
            if (value) mask |= 1 << i;
        }
        return mask;
    }

    private static bool?[]? Flags(ReadOnlySpan<char> line, string key)
    {
        int index = line.IndexOf(key, StringComparison.Ordinal);
        if (index < 0) return null;
        var values = line[(index + key.Length)..].ToString().Split('/', StringSplitOptions.TrimEntries);
        return Array.ConvertAll<string, bool?>(values, value => value switch
        {
            "1" => true,
            "0" => false,
            _ => null
        });
    }
}
