using System.Globalization;
using System.Text.Json;

namespace Orbit.Core;

/// <summary>
/// Independent PC-side evidence. Neither record can identify the map in a USB archive.
/// Empty arrays and nulls mean that a measurement was unavailable.
/// </summary>
public sealed record PcMapAnalysis(int[] Quality, DateTimeOffset? Created,
    DateTimeOffset? SessionStart, DateTimeOffset? SessionEnd, int? LossReports, double[] SyncSeconds)
{
    public static PcMapAnalysis Read() => Read(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "HTC", "ViveSoftware", "ViveUltimateTracker"), DateTime.Today.AddDays(-13));

    internal static PcMapAnalysis Read(string root, DateTime since)
    {
        var (scores, created) = Calibration(Path.Combine(root, "config", "Calibration.json"));
        Session? session = null;
        try
        {
            var log = new ServerLog<History>(Path.Combine(root, "Log"), "ViveTrackerServer_");
            session = log.Read(since).Latest;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return new(scores, created, session?.Start, session?.End, session?.Losses,
            session?.Durations.ToArray() ?? []);
    }

    private static (int[], DateTimeOffset?) Calibration(string path)
    {
        try
        {
            using var file = ViveMonitor.OpenShared(path);
            if (file.Length is < 2 or > 256 * 1024) return ([], null);
            using var json = JsonDocument.Parse(file);
            if (json.RootElement.ValueKind != JsonValueKind.Object ||
                !json.RootElement.TryGetProperty("map_setup", out var map) ||
                map.ValueKind != JsonValueKind.Object) return ([], null);

            DateTimeOffset? created = null;
            if (map.TryGetProperty("last_map_creation_time", out var timestamp) &&
                timestamp.ValueKind == JsonValueKind.Number && timestamp.TryGetInt64(out long seconds) &&
                seconds is > 0 and <= 253402300799L)
                created = DateTimeOffset.FromUnixTimeSeconds(seconds).ToLocalTime();

            if (!map.TryGetProperty("map_quality", out var values) ||
                values.ValueKind != JsonValueKind.Array || values.GetArrayLength() != 8)
                return ([], created);
            int[] scores = new int[8];
            for (int i = 0; i < scores.Length; i++)
                if (values[i].ValueKind != JsonValueKind.Number ||
                    !values[i].TryGetInt32(out scores[i]) || scores[i] is < 0 or > 100)
                    return ([], created);
            // An uninitialized setup can contain an all-zero placeholder.
            return (created is null && scores.All(x => x == 0) ? [] : scores, created);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return ([], null);
        }
    }

    private sealed class Session(DateTimeOffset start)
    {
        internal DateTimeOffset Start { get; } = start;
        internal DateTimeOffset End = start;
        internal bool SawTracking;
        internal int Losses;
        internal readonly List<double> Durations = [];
    }

    private sealed class Slot
    {
        internal DateTimeOffset? SyncStart;
        internal DateTimeOffset? LastLoss;
        internal bool CanLoseTracking;
    }

    // Replay complete status lines from one server run, across midnight rotation.
    // A newer idle server start should not eclipse the most recent recorded use.
    private sealed class History : ISessionEvents
    {
        private readonly Dictionary<int, Slot> _slots = [];
        private Session? _current;
        private Session? _last;
        private bool _disconnected;
        internal Session? Latest => _current?.SawTracking == true ? _current : _last;

        private void Finish(bool disconnected)
        {
            _last = Latest;
            _current = null;
            _slots.Clear();
            _disconnected = disconnected;
        }

        private void Disconnect(int slot)
        {
            if (_slots.Remove(slot) && _slots.Count == 0) Finish(false);
        }

        public void Accept(ReadOnlySpan<char> line, DateTime started)
        {
            if (line.Length < 25 || line[0] != '[' ||
                !DateTime.TryParseExact(line.Slice(1, 23), "yyyy-MM-dd HH:mm:ss.fff",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var local) || local < started)
                return;

            if (line.Contains("Tracker Server Starts.", StringComparison.Ordinal) ||
                line.Contains("Dongle is added.", StringComparison.Ordinal))
            {
                Finish(false);
                return;
            }
            if (line.Contains("---- Log End ----", StringComparison.Ordinal) ||
                line.Contains("OETServer::OnDongleRemovedCB]", StringComparison.Ordinal) ||
                line.Contains("OETServer::OnDongleRemoveCB]", StringComparison.Ordinal) ||
                line.Contains("dongle connected: 0", StringComparison.Ordinal))
            {
                Finish(true);
                return;
            }
            if (line.Contains("dongle connected: 1", StringComparison.Ordinal)) _disconnected = false;
            if (_disconnected) return;

            if (Field(line, "Remove tracker (", ')') is int removed) Disconnect(removed);
            if (Field(line, "Add new tracker: (", ')') is int added) _slots.Remove(added);
            if (Field(line, "resume it. ID: ") is int resumed) _slots.Remove(resumed);
            bool status = line.Contains("OETServer::DeviceStatusToVHServer]", StringComparison.Ordinal);
            int? index = status ? Field(line, "device index: ") : Field(line, "LOST TRACKING! index: ");
            if (index is not int slot || slot is < 0 or > 4) return;
            DateTimeOffset now = new(local);
            if (_current is not null)
            {
                // Neither missing daily logs nor a clock jump may bridge a sync.
                if (now - _current.End > TimeSpan.FromDays(1) || _current.End - now > TimeSpan.FromSeconds(1))
                    Finish(false);
                else if (now < _current.End) return;
            }
            if (!status)
            {
                if (_current != null && _slots.TryGetValue(slot, out var tracked) &&
                    tracked.CanLoseTracking && tracked.LastLoss != now)
                {
                    tracked.CanLoseTracking = false;
                    tracked.LastLoss = now;
                    _current.Losses++;
                    _current.End = now;
                }
                return;
            }
            if (Field(line, "connected: ") != 1 || Field(line, "bIsConnectedOnUSB: ") != 0 ||
                Field(line, "is unpaired: ") == 1)
            {
                Disconnect(slot);
                return;
            }

            _current ??= new Session(now);
            _current.End = now;
            if (!_slots.TryGetValue(slot, out var record)) _slots[slot] = record = new Slot();
            if (Field(line, "tracking status: ") == 2)
                record.CanLoseTracking = _current.SawTracking = true;

            int? state = Field(line, "map state: ");
            bool client = Field(line, "is host: ") == 0;
            if (client && state == 1) record.SyncStart ??= now;
            else
            {
                if (client && state == 2 && Field(line, "has map: ") == 1 &&
                    record.SyncStart is { } begin && now > begin)
                    _current.Durations.Add((now - begin).TotalSeconds);
                record.SyncStart = null;
            }
        }

        private static int? Field(ReadOnlySpan<char> line, string key, char end = ',')
        {
            int i = line.IndexOf(key, StringComparison.Ordinal);
            if (i < 0) return null;
            var tail = line[(i + key.Length)..];
            int j = tail.IndexOf(end);
            return int.TryParse((j < 0 ? tail : tail[..j]).Trim(), NumberStyles.Integer,
                CultureInfo.InvariantCulture, out int result) ? result : null;
        }
    }
}
