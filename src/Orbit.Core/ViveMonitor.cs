using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;

namespace Orbit.Core;

/// <summary>Read-only snapshot. Unknown telemetry is null, never a fabricated zero.</summary>
public sealed record TrackerSnapshot(
    bool HubRunning, bool ServerRunning, bool? DongleConnected,
    IReadOnlyList<TrackerState> Trackers, string? Warning)
{
    public string? DongleSerial { get; init; }
    public int? FreeSlotMask { get; init; }
    public int? PairingMask { get; init; }
    public int? RegisteredSlotMask { get; init; }
    internal DateTime? ServerStarted { get; init; }
}

/// <summary>DisplayIndex is the zero-based position assigned by VIVE Hub.</summary>
public sealed record TrackerState(
    string Serial, string Name, int DisplayIndex, bool Connected, bool? Tracking,
    int? Battery, bool Charging, string? Firmware)
{
    /// <summary>Zero-based dongle slot when the tracker can be mapped unambiguously.</summary>
    public int? Slot { get; init; }
    public bool? RadioConnected { get; init; }
    public bool Searching { get; init; }
    public string? RadioAddress { get; init; }
    public bool? IsHost { get; init; }
    public bool? HasMap { get; init; }
    public int? MapStatus { get; init; }
    public int? MapState { get; init; }
    public string MapLabel => !Connected ? "Offline" : HasMap == false ? "No map" :
        MapState == 1 && IsHost == false ? "Syncing" :
        MapState == 2 && IsHost == false && HasMap == true ? "Synced" :
        HasMap == true && MapStatus == 6 && Tracking == true ? "Ready" :
        HasMap == true ? "Map loaded" : "Waiting for data";
}

internal readonly record struct RuntimeState(bool Hub, bool Server, DateTime? Started);

/// <summary>
/// Reuse one instance and call Read from a worker thread. This monitor opens only the
/// pairing inventory and Tracker Server status logs, never the dongle or the map.
/// </summary>
public sealed class ViveMonitor
{
    private readonly object _gate = new();
    private readonly Func<RuntimeState> _probe;
    private readonly string _config;
    private readonly ServerLog<ServerState> _log;
    private readonly ServerLog<RadioState> _radio;
    private Registration[] _devices = [];

    public ViveMonitor() : this(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "HTC", "ViveSoftware", "ViveUltimateTracker"), Probe) { }

    internal ViveMonitor(string root, Func<RuntimeState> probe)
    {
        _config = Path.Combine(root, "config", "Trackers.json");
        _log = new(Path.Combine(root, "Log"), "ViveTrackerServer_");
        _radio = new(Path.Combine(root, "Log"), "ViveTrackerDongle_");
        _probe = probe;
    }

    public TrackerSnapshot Read()
    {
        lock (_gate)
        {
            RuntimeState runtime;
            try { runtime = _probe(); }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or UnauthorizedAccessException)
            {
                _log.Reset();
                _radio.Reset();
                return Snapshot(default, null, "Unable to check whether Tracker Server is running.");
            }

            bool singleDongle = false;
            string? dongleSerial = null;
            int? inventoryMask = 0;
            try
            {
                // Trackers.json is tiny and may be rewritten in place by the Hub.
                // Publish a new inventory only after decoding the entire file.
                _devices = Registration.Load(_config, out singleDongle, out dongleSerial, out inventoryMask);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                _devices = [];
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or InvalidDataException)
            {
                // Do not attach fresh telemetry to a partially written inventory.
                return Snapshot(runtime, null, "Unable to read paired trackers. Retrying automatically.");
            }

            if (!runtime.Server || runtime.Started is not DateTime started)
            {
                _log.Reset();
                _radio.Reset();
                return Snapshot(runtime, null, runtime.Server ? "Unable to determine when Tracker Server started." : null,
                    knownSlots: singleDongle && inventoryMask.HasValue);
            }

            try
            {
                var state = _log.Read(started);
                string? warning = null;
                if (state.Dongle == null && DateTime.Now - started > TimeSpan.FromSeconds(15))
                    warning = "Dongle status unavailable. Check the USB connection.";
                else if (_devices.Length == 0 && state.HasConnectedDevice)
                    warning = "Pairing details are unavailable for connected trackers.";
                RadioState? radio = null;
                if ((singleDongle || inventoryMask == 0) && state.Dongle == true)
                {
                    try { radio = _radio.Read(started); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                    {
                        // Missing optional radio diagnostics must not suppress server telemetry.
                        _radio.Reset();
                    }
                }
                var snapshot = Snapshot(runtime, state, warning, radio, state.Dongle == true ? dongleSerial : null,
                    knownSlots: singleDongle && inventoryMask.HasValue);
                if (radio?.Masks is { } slots && inventoryMask.HasValue &&
                    state.OccupiedSlotsAt(radio.Timestamp) is int active)
                {
                    int used = slots.Registered | slots.Connected | active | inventoryMask.Value;
                    return snapshot with
                    {
                        FreeSlotMask = singleDongle || used == 0 ? 31 & ~used : null,
                        RegisteredSlotMask = slots.Registered,
                        PairingMask = slots.Pairing
                    };
                }
                return snapshot;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                return Snapshot(runtime, null, "Unable to read tracker status. Retrying automatically.",
                    knownSlots: singleDongle && inventoryMask.HasValue);
            }
        }
    }

    private TrackerSnapshot Snapshot(RuntimeState runtime, ServerState? state, string? warning,
        RadioState? radio = null, string? dongleSerial = null, bool knownSlots = false)
    {
        var trackers = new List<TrackerState>(_devices.Length);
        foreach (var device in _devices)
        {
            // Slots can repeat across dongles. Only use a slot as a fallback when unambiguous.
            bool uniqueSlot = _devices.Count(other => other.Slot == device.Slot) == 1;
            var slot = state?.Resolve(device, uniqueSlot);
            // A live serial-to-slot mapping overrides the file. An occupied slot with
            // a conflicting serial remains unknown until the inventory catches up.
            int? inventorySlot = state?.Dongle == true ? slot : device.Slot;
            var sample = slot.HasValue ? state?.Lookup(slot.Value) : null;
            (bool? Connected, bool Searching) link = default;
            if (radio != null && uniqueSlot && slot.HasValue && state!.AcceptsRadio(slot.Value, radio.Timestamp))
                link = radio.Lookup(slot.Value);
            trackers.Add(new TrackerState(device.Serial, device.Name, device.DisplayIndex,
                sample != null, sample?.Tracking, sample?.Battery, sample?.Charging ?? false, device.Firmware)
            {
                Slot = knownSlots && uniqueSlot && inventorySlot is >= 0 and < 5 ? inventorySlot : null,
                IsHost = sample?.Host, HasMap = sample?.HasMap,
                MapState = sample?.MapState, MapStatus = sample?.MapStatus,
                RadioConnected = sample != null && link.Connected == false ? null : link.Connected,
                Searching = sample == null && link.Searching,
                RadioAddress = dongleSerial != null && sample != null && uniqueSlot && slot == device.Slot
                    ? radio?.Address(device, dongleSerial, state!, sample.Seen) : null
            });
        }
        return new TrackerSnapshot(runtime.Hub, runtime.Server, state?.Dongle, trackers.AsReadOnly(), warning)
        {
            DongleSerial = dongleSerial, ServerStarted = runtime.Started
        };
    }

    internal static FileStream OpenShared(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    private static RuntimeState Probe()
    {
        var hubs = Process.GetProcessesByName("VHConsole");
        foreach (var hub in hubs) hub.Dispose();
        var servers = Process.GetProcessesByName("ViveTrackerServer");
        try
        {
            // Never use a previous run when the service has stopped, restarted, or is ambiguous.
            DateTime? started = servers.Length == 1 ? servers[0].StartTime : null;
            return new RuntimeState(hubs.Length != 0, servers.Length != 0, started);
        }
        finally
        {
            foreach (var server in servers) server.Dispose();
        }
    }
}
