using System.Globalization;
using System.Text;
using Orbit.Core;

// All default tests use synthetic data. The optional probes only print counts.
if (args is ["--live"])
{
    Print(new ViveMonitor().Read());
    return;
}
if (args is ["--replay", var root, var isoTime])
{
    var time = DateTime.Parse(isoTime, CultureInfo.InvariantCulture);
    var monitor = new ViveMonitor(root, () => new RuntimeState(false, true, time));
    Print(monitor.Read());
    Print(monitor.Read());
    return;
}

var tests = new (string Name, Action<Fixture> Run)[]
{
    ("Map telemetry follows slot changes and only one active host is shown", f => {
        f.Connect();
        f.Write(Fixture.Status(0, 2, 72) + ", map status: 6, has map: 1, map state: 0, is host: 1");
        f.Write(Fixture.Status(1, 6, 60) + ", map status: 1, has map: 1, map state: 1, is host: 0");
        Check(f.Read().Trackers is [{ MapLabel: "Syncing", IsHost: false }, { IsHost: true, MapLabel: "Ready" }]);
        f.Write(Fixture.Status(1, 2, 60) + ", map status: 6, has map: 1, map state: 2, is host: 0");
        Check(f.Read().Trackers[0].MapLabel == "Synced");
        f.Write(Fixture.Status(1, 2, 60) + ", map status: 6, has map: 1, map state: 0, is host: 1");
        Check(f.Read().Trackers is [{ IsHost: true }, { IsHost: null }]);
        f.Write("OETServer::RemoveTrackerCB] [1] Remove tracker (1)");
        Check(f.Read().Trackers[0] is { IsHost: null, MapState: null, HasMap: null, MapLabel: "Offline" });
        f.Write(Fixture.Status(0, 0, 72) + ", has map: 0, is host: -1");
        Check(f.Read().Trackers[1] is { MapLabel: "No map", IsHost: null });
    }),
    ("Pairing masks reserve inventory, database, radio and live server slots", f => {
        f.Connect();
        f.Slots("0/0/0/0/1", "0/1/1/0/0", "0/0/0/1/0");
        Check(f.Read() is { FreeSlotMask: 16, PairingMask: 16, RegisteredSlotMask: 6 });
        f.Write(Fixture.Status(4, 2, 50));
        Check(f.Read().FreeSlotMask == 0);
        f.Link(4);
        Check(f.Read() is { FreeSlotMask: null, PairingMask: null, RegisteredSlotMask: null });
        f.Slots("0/0/0/0/0", "1/1/1/1/1", "0/0/0/0/1");
        Check(f.Read() is { FreeSlotMask: 0, PairingMask: 0, RegisteredSlotMask: 31 });
    }),
    ("A new dongle needs explicit evidence of five empty slots", f => {
        File.Delete(f.Config);
        f.Connect();
        Check(f.Read().FreeSlotMask == null);
        f.Slots("0/0/0/0/0", "0/0/0/0/0", "0/0/0/0/0");
        Check(f.Read() is { FreeSlotMask: 31, PairingMask: 0, RegisteredSlotMask: 0, DongleSerial: null });
        f.Slots("0/1/1/1/1", "1/0/0/0/0", "1/0/0/0/0");
        Check(f.Read() is { FreeSlotMask: null, PairingMask: 30, RegisteredSlotMask: 1 });
    }),
    ("Incomplete, invalid, old or ambiguous slot data is never available for pairing", f => {
        f.Connect();
        f.Slots("0/0/0/0/0", "1/1/1/0/0", "1/1/1/0/0");
        Check(f.Read() is { FreeSlotMask: 24, RegisteredSlotMask: 7, PairingMask: 0 });
        f.RadioRow("Pairing: 0/0/0/0/1");
        Check(f.Read().FreeSlotMask == null);
        f.Slots("0/0/0/0/1", "1/1/1/0", "1/1/1/0/0");
        Check(f.Read().FreeSlotMask == null);
        f.Slots("0/0/0/0/1", "1/1/1/0/0", "1/1/?/0/0");
        Check(f.Read().FreeSlotMask == null);
        f.Slots("0/0/0/0/1", "1/1/1/0/0", "1/1/1/0/0");
        File.WriteAllText(f.Config, Fixture.Inventory.Replace("\"Dongles\":[", "\"Dongles\":[{\"Trackers\":[]},"));
        Check(f.Read().FreeSlotMask == null);
        File.WriteAllText(f.Config, Fixture.Inventory);
        f.Now = f.Now.AddMinutes(1);
        f.Write("OETServer::OnDongleRemovedCB] [1] Dongle removed.");
        f.Connect();
        Check(f.Read().FreeSlotMask == null);
        f.Runtime = new RuntimeState(false, true, f.Now);
        Check(f.Read().FreeSlotMask == null);
    }),
    ("No VIVE installation", f => {
        var absent = new ViveMonitor(Path.Combine(f.Root, "missing"), () => default).Read();
        Check(absent is { HubRunning: false, ServerRunning: false, DongleConnected: null, Trackers.Count: 0 });
    }),
    ("Radio address needs both a new link and live server telemetry for the correct slot", f => {
        f.Runtime = new RuntimeState(false, true, f.Now);
        f.Connect();
        f.Link(1, "ab cd 00 01 02 03");
        Check(f.Read() is { DongleSerial: "test-dongle", Trackers: [{ RadioAddress: null }, { RadioAddress: null }] });
        f.Write(Fixture.Status(0, 5, 42));
        Check(f.Read().Trackers.All(t => t.RadioAddress == null));
        f.Write(Fixture.Status(1, 2, 58));
        f.Radio("1 / 0", "0 / 1");
        Check(f.Read().Trackers is [{ Serial: "B", RadioAddress: "ABCD00010203" }, { RadioAddress: null }]);
        f.Now = f.Now.AddSeconds(1);
        f.Link(1, "ab cd 00 01 02 03", connected: false);
        Check(f.Read().Trackers.All(t => t.RadioAddress == null));
        f.Now = f.Now.AddSeconds(1);
        f.Link(1, "ab cd 00 01 02 03");
        Check(f.Read().Trackers.All(t => t.RadioAddress == null));
        f.Write(Fixture.Status(1, 2, 57));
        Check(f.Read().Trackers[0].RadioAddress == "ABCD00010203");
    }),
    ("Short identifier collisions invalidate both peers", f => {
        f.Connect();
        f.Link(0, "12 ab 00 00 00 01");
        f.Link(1, "12 AB 11 22 33 44");
        f.Write(Fixture.Status(0, 2, 50));
        f.Write(Fixture.Status(1, 2, 70));
        Check(f.Read().Trackers.All(t => t.RadioAddress == null));
        f.Link(1, "12 AB 11 22 33 44", connected: false);
        Check(f.Read().Trackers is [{ RadioAddress: null }, { RadioAddress: "12AB00000001" }]);
    }),
    ("An inventory rewrite cannot transfer a live radio address to another device", f => {
        f.Connect();
        f.Link(0);
        f.Write(Fixture.Status(0, 2, 50));
        Check(f.Read().Trackers[1].RadioAddress != null);
        File.WriteAllText(f.Config, Fixture.Inventory.Replace("test-dongle", "another-dongle"));
        Check(f.Read().Trackers[1].RadioAddress == null);
        File.WriteAllText(f.Config, Fixture.Inventory.Replace("\"A\"", "\"C\""));
        Check(f.Read().Trackers[1] is { Serial: "C", RadioAddress: null });
        f.Now = f.Now.AddMinutes(1);
        f.Link(0, "02 12 34 56 78 9b");
        f.Write(Fixture.Status(0, 2, 80));
        Check(f.Read().Trackers[1] is { Serial: "C", RadioAddress: "02123456789B" });
    }),
    ("Server disconnect, radio loss and USB removal revoke addresses", f => {
        f.Connect();
        f.Link(0);
        f.Write(Fixture.Status(0, 2, 50));
        Check(f.Read().Trackers[1].RadioAddress != null);
        f.Now = f.Now.AddSeconds(1);
        f.Write("OETServer::RemoveTrackerCB] [1] Remove tracker (0), connection type: 1");
        f.Write(Fixture.Status(0, 2, 50));
        Check(f.Read().Trackers[1].RadioAddress == null);
        f.Now = f.Now.AddSeconds(1);
        f.Link(0);
        f.Write(Fixture.Status(0, 2, 50));
        Check(f.Read().Trackers[1].RadioAddress != null);
        f.Radio("1 / 1", "0 / 0");
        f.Radio("0 / 1", "1 / 0");
        Check(f.Read().Trackers[1].RadioAddress == null);
        f.Link(0);
        f.Now = f.Now.AddSeconds(1);
        f.Write("OETServer::OnDongleRemovedCB] [2] Dongle removed.");
        Check(f.Read() is { DongleSerial: null, Trackers: [_, { RadioAddress: null }] });
        f.Connect();
        f.Write(Fixture.Status(0, 2, 50));
        Check(f.Read().Trackers[1].RadioAddress == null);
    }),
    ("Expired session and malformed addresses fail closed", f => {
        f.Connect();
        f.Link(0);
        f.Write(Fixture.Status(0, 2, 50));
        Check(f.Read().Trackers[1].RadioAddress != null);
        f.Now = f.Now.AddMinutes(1);
        f.Runtime = new RuntimeState(false, true, f.Now);
        f.Connect();
        f.Write(Fixture.Status(0, 2, 50));
        Check(f.Read().Trackers[1].RadioAddress == null);
        foreach (string invalid in new[] { "00 00 00 00 00 00", "FF FF FF FF FF FF", "00 01 0Z 03 04 05", "AB CD" })
        {
            f.Link(0, invalid);
            Check(f.Read().Trackers[1].RadioAddress == null);
        }
        f.Link(0);
        f.Write(Fixture.Status(0, 2, 50) + ", bIsConnectedOnUSB: 1");
        Check(f.Read().Trackers[1].RadioAddress == null);
    }),
    ("Addresses suppressed for ambiguous dongles, slots and mismatched identities", f => {
        f.Connect();
        f.Link(0);
        f.Write(Fixture.Status(0, 2, 50));
        File.WriteAllText(f.Config, Fixture.Inventory.Replace("\"Dongles\":[", "\"Dongles\":[{\"Trackers\":[]},"));
        Check(f.Read() is { DongleSerial: null, Trackers: [{ RadioAddress: null }, { RadioAddress: null }] });
        File.WriteAllText(f.Config, Fixture.Inventory.Replace("\"uTrackerIndex\": 1", "\"uTrackerIndex\": 0"));
        Check(f.Read().Trackers.All(t => t.RadioAddress == null));
        File.WriteAllText(f.Config, Fixture.Inventory);
        f.Write(Fixture.Identity(0, "B"));
        Check(f.Read().Trackers.All(t => t.RadioAddress == null));
    }),
    ("Radio linked and searching are distinct from tracker telemetry", f => {
        f.Runtime = new RuntimeState(false, true, f.Now);
        f.Connect();
        f.Radio("1 / 0", "0 / 1");
        Check(f.Read().Trackers is [
            { Serial: "B", Connected: false, RadioConnected: true, Searching: false, Battery: null },
            { Serial: "A", Connected: false, RadioConnected: false, Searching: true }]);
        f.Write(Fixture.Status(1, 5, 96));
        Check(f.Read().Trackers[0] is { Connected: true, RadioConnected: true, Searching: false, Battery: 96 });
        f.Write(Fixture.Status(0, 2, 88));
        Check(f.Read().Trackers[1] is { Connected: true, RadioConnected: null, Searching: false, Battery: 88 });
    }),
    ("Radio history is invalidated on disconnect and dongle replacement", f => {
        f.Connect();
        f.Radio("1 / 0", "0 / 1");
        Check(f.Read().Trackers[0].RadioConnected == true);
        f.Now = f.Now.AddSeconds(2);
        f.Write("OETServer::RemoveTrackerCB] [2] Remove tracker (1), connection type: 1");
        Check(f.Read().Trackers is [{ RadioConnected: null, Searching: false }, { Searching: true }]);
        f.Now = f.Now.AddSeconds(2);
        f.Radio("1 / 1", "0 / 0");
        Check(f.Read().Trackers.All(t => t.Searching));
        f.Now = f.Now.AddSeconds(2);
        f.Write("OETServer::OnDongleRemovedCB] [2] Dongle removed.");
        Check(f.Read().Trackers.All(t => t.RadioConnected == null && !t.Searching));
        f.Connect();
        Check(f.Read().Trackers.All(t => t.RadioConnected == null && !t.Searching));
    }),
    ("Radio samples never survive a server restart", f => {
        f.Connect();
        f.Radio("1 / 0", "0 / 1");
        Check(f.Read().Trackers[0].RadioConnected == true);
        f.Now = f.Now.AddMinutes(1);
        f.Runtime = new RuntimeState(false, true, f.Now);
        f.Connect();
        Check(f.Read().Trackers.All(t => t.RadioConnected == null && !t.Searching));
        f.Radio("0 / 1", "1 / 0");
        Check(f.Read().Trackers is [{ Searching: true }, { RadioConnected: true }]);
        f.RadioRow("---- Log End ----");
        Check(f.Read().Trackers.All(t => t.RadioConnected == null && !t.Searching));
    }),
    ("Multiple dongles and duplicate slots suppress ambiguous radio data", f => {
        f.Connect();
        f.Radio("1 / 0", "0 / 1");
        File.WriteAllText(f.Config, Fixture.Inventory.Replace("\"uTrackerIndex\": 1", "\"uTrackerIndex\": 0"));
        Check(f.Read().Trackers.All(t => t.RadioConnected == null && !t.Searching));
        File.WriteAllText(f.Config, Fixture.Inventory.Replace("\"Dongles\":[", "\"Dongles\":[{\"Trackers\":[]},"));
        Check(f.Read().Trackers.All(t => t.RadioConnected == null && !t.Searching));
    }),
    ("Serial mapping overrides a moved radio slot", f => {
        f.Connect();
        f.Radio("1 / 0", "0 / 1");
        f.Write(Fixture.Identity(0, "B"));
        Check(f.Read().Trackers is [{ Serial: "B", Searching: true }, { Serial: "A", RadioConnected: null }]);
    }),
    ("Incomplete, unregistered and invalid radio rows cannot imply a link", f => {
        f.Connect();
        f.RadioRow("Connecting: 1 / 1");
        Check(f.Read().Trackers.All(t => t.RadioConnected == null && !t.Searching));
        f.RadioRow("Exist DB: 0 / 1");
        f.RadioRow("RF Connected: 1 / invalid");
        Check(f.Read().Trackers.All(t => t.RadioConnected == null && !t.Searching));
        f.Now = f.Now.AddDays(1);
        f.Radio("1 / 1", "0 / 0");
        Check(f.Read().Trackers.All(t => t.Searching));
        f.RadioRow("Connecting: 0 / 0");
        Check(f.Read().Trackers.All(t => t.RadioConnected == null && !t.Searching));
    }),
    ("Standalone server retains dongle while Hub RPC is unavailable", f => {
        f.Runtime = new RuntimeState(false, true, f.Now);
        f.Write("main] [1] Tracker Server Starts.");
        f.Write("OETServer::Initial] [1] Skip connecting to ViveHub");
        f.Write("OETServer::OnDongleAddedCB] [2] Dongle is added. version: (test)");
        f.Write("OETServer::ServiceStatusToVHServer] [2] No connection to VH server.");
        f.Write("OETServer::OnDongleAddedCB] [2] SERVICE to VH FAILED!");
        f.Write("OETServer::DeviceStatusToVHServer] [2] device index: 0, connected: 0, tracking status: 0, percentage: 0");
        f.Write("OETServer::SendCommandToServer] [2] Client is NULL!");
        Check(f.Read() is { HubRunning: false, ServerRunning: true, DongleConnected: true, Warning: null,
            Trackers: [{ Connected: false }, { Connected: false }] });
        f.Write(Fixture.Status(1, 2, 65, true));
        f.Write("OETServer::ServiceStatusToVHServer] [2] No connection to VH server.");
        Check(f.Read() is { DongleConnected: true, Trackers: [{ Connected: true, Battery: 65, Tracking: true, Charging: true }, _] });
        f.Write("OETServer::OnDongleRemovedCB] [2] Dongle is removed.");
        Check(f.Read() is { DongleConnected: false, Trackers: [{ Connected: false, Battery: null }, _] });
    }),
    ("Standalone slot callbacks do not mix up battery readings", f => {
        f.Runtime = new RuntimeState(false, true, f.Now);
        f.Write("OETServer::OnDongleAddedCB] [2] Dongle is added. version: (test)");
        f.Write("OETServer::AddTrackerCB] [2] Add new tracker: (0), connection type: 1");
        f.Write("OETServer::OnPeripheralDataChanged] [2] Peripheral data changed - is charging: 1, battery percent: 45");
        Check(f.Read().Trackers is [{ Connected: false }, { Connected: true, Battery: null, Tracking: null }]);
        f.Write(Fixture.Status(0, 2, 68));
        Check(f.Read().Trackers[1].Battery == 68);
        f.Write("OETServer::RemoveTrackerCB] [2] Remove tracker (0), connection type: 1, power state:21");
        Check(f.Read().Trackers[1] is { Connected: false, Battery: null });
        f.Write("OETServer::AddTrackerCB] [2] Found old tracker instance, resume it. ID: 0, connection type: 1");
        Check(f.Read().Trackers[1] is { Connected: true, Battery: null });
    }),
    ("Device slot differs from display order", f => {
        f.Connect();
        f.Write(Fixture.Status(0, 2, 73));
        var s = f.Read();
        Check(s is { DongleConnected: true, Warning: null, Trackers.Count: 2 });
        Check(s.Trackers[0] is { Serial: "B", DisplayIndex: 0, Connected: false, Battery: null });
        Check(s.Trackers[1] is { Serial: "A", DisplayIndex: 1, Connected: true, Tracking: true, Battery: 73, Firmware: "1.2" });
        Check(f.Read().Trackers.SequenceEqual(s.Trackers));
    }),
    ("Server serial overrides inventory slot", f => {
        f.Connect();
        f.Write(Fixture.Status(0, 3, 55));
        f.Write(Fixture.Identity(0, "B"));
        var s = f.Read();
        Check(s.Trackers[0] is { Serial: "B", Connected: true, Tracking: false, Battery: 55 });
        Check(!s.Trackers[1].Connected);
        f.Write(Fixture.Identity(1, "B"));
        f.Write(Fixture.Status(1, 2, 36));
        Check(f.Read().Trackers[0].Battery == 36);
    }),
    ("No previous session presented after restart", f => {
        f.Connect();
        f.Write(Fixture.Status(0, 2, 91));
        Check(f.Read().Trackers[1].Connected);
        f.Runtime = new RuntimeState(true, false, null);
        Check(f.Read() is { ServerRunning: false, DongleConnected: null, Trackers: [_, { Connected: false }] });
        f.Now = f.Now.AddMinutes(2);
        f.Runtime = new RuntimeState(true, true, f.Now);
        Check(f.Read() is { DongleConnected: null, Trackers: [_, { Connected: false }] });
        f.Connect();
        f.Write(Fixture.Status(1, 5, 0));
        Check(f.Read().Trackers is [{ Connected: true, Battery: null }, { Connected: false }]);
    }),
    ("Shutdown, unpair and dongle removal", f => {
        f.Connect();
        f.Write(Fixture.Status(0, 2, 20));
        f.Write(Fixture.Status(1, 2, 40));
        Check(f.Read().Trackers.All(t => t.Connected));
        f.Write(Fixture.Status(0, 0, 0) + ", is unpaired: 1");
        Check(!f.Read().Trackers[1].Connected);
        f.Write("OETServer::ServiceStatusToVHServer] [1] dongle connected: 0, device counts: 2");
        Check(f.Read() is { DongleConnected: false, Trackers: [{ Battery: null }, { Battery: null }] });
        f.Connect();
        f.Write(Fixture.Status(0, 2, 20));
        f.Write("] [1] -------- Log End --------");
        Check(f.Read() is { DongleConnected: null, Trackers: [{ Connected: false }, { Connected: false }] });
    }),
    ("Split UTF-16 record and incomplete byte", f => {
        f.Connect();
        var message = f.Record(Fixture.Status(1, 6, 88, true));
        var bytes = Encoding.Unicode.GetBytes(message);
        using var writer = new FileStream(f.Log, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
        writer.Write(bytes.AsSpan(0, bytes.Length - 1));
        writer.Flush();
        Check(!f.Read().Trackers[0].Connected);
        writer.WriteByte(bytes[^1]);
        writer.Flush();
        Check(f.Read().Trackers[0] is { Connected: true, Tracking: false, Battery: 88, Charging: true });
    }),
    ("No stale battery while disconnected", f => {
        f.Connect();
        f.Write(Fixture.Status(0, 2, 41));
        Check(f.Read().Trackers[1].Battery == 41);
        f.Write("OETServer::DeviceStatusToVHServer] [1] device index: 0, connected: 0, tracking status: 0, percentage: 41");
        Check(f.Read().Trackers[1] is { Connected: false, Battery: null, Tracking: null, Charging: false });
    }),
    ("Midnight rotation with no repeated server header", f => {
        f.Connect();
        f.Write(Fixture.Status(0, 2, 40));
        Check(f.Read().Trackers[1].Connected);
        f.Now = f.Now.AddDays(1);
        f.Write(Fixture.Status(1, 2, 61));
        Check(f.Read() is { DongleConnected: true, Trackers: [{ Battery: 61 }, { Battery: 40 }] });
        var freshMonitor = new ViveMonitor(f.Root, () => f.Runtime);
        Check(freshMonitor.Read().Trackers.SequenceEqual(f.Read().Trackers));
    }),
    ("Same path replaced with longer log", f => {
        f.Connect();
        f.Write(Fixture.Status(0, 2, 40));
        Check(f.Read().Trackers[1].Connected);
        File.WriteAllText(f.Log, new string('x', 600) + "\n", Encoding.UTF8);
        f.Encoding = Encoding.UTF8;
        f.Connect();
        f.Write(Fixture.Status(1, 2, 62));
        Check(f.Read() is { DongleConnected: true, Trackers: [{ Battery: 62 }, { Connected: false }] });
    }),
    ("Partial pairing inventory recovers", f => {
        f.Connect();
        f.Write(Fixture.Status(0, 2, 18));
        Check(f.Read().Trackers[1].Connected);
        File.WriteAllText(f.Config, "{\"Dongles\":[");
        Check(f.Read() is { Warning: not null, Trackers.Count: 2, Trackers: [_, { Connected: false }] });
        File.WriteAllText(f.Config, Fixture.Inventory);
        Check(f.Read() is { Warning: null, Trackers: [_, { Connected: true }] });
    }),
    ("Unknown status and invalid battery are nullable", f => {
        f.Connect();
        f.Write(Fixture.Status(0, 99, 255));
        f.Write("OETServer::DeviceStatusToVHServer] [1] device index: 0, connected: unknown");
        Check(f.Read().Trackers[1] is { Tracking: null, Battery: null, Connected: true });
    }),
    ("Repeated dongle slot without a serial is ambiguous", f => {
        File.WriteAllText(f.Config, Fixture.Inventory.Replace("\"uTrackerIndex\": 1", "\"uTrackerIndex\": 0"));
        f.Connect();
        f.Write(Fixture.Status(0, 2, 51));
        Check(f.Read().Trackers.All(t => !t.Connected));
        f.Write(Fixture.Identity(0, "A"));
        Check(f.Read().Trackers is [{ Connected: false }, { Connected: true }]);
    }),
    ("Multi-block input, shared access and invalid session", f => {
        f.Connect();
        File.AppendAllText(f.Log, string.Concat(Enumerable.Repeat(new string('z', 4092) + "\r\n", 49)), f.Encoding);
        f.Write(Fixture.Status(0, 2, 30));
        Check(f.Read().Trackers[1].Battery == 30);
        f.Runtime = new RuntimeState(true, true, null);
        Check(f.Read() is { Warning: not null, DongleConnected: null, Trackers: [_, { Connected: false }] });
    })
};
foreach (var test in tests)
{
    using var fixture = new Fixture();
    test.Run(fixture);
    Console.WriteLine($"PASS  {test.Name}");
}
int deviceChecks = TrackerActionTests.Run();
int pairingChecks = PairingTests.Run();
int configChecks = TrackerConfigTests.Run();
int shutdownChecks = ShutdownTests.Run();
int slotChecks = PairingSlotTests.Run();
int setupChecks = MapSetupTests.Run();
MapArchiveTests.Run();
MapSnapshotTests.Run();
UsbMapTests.Run();
PcMapTests.Run();
PoseFeedTests.Run();
TrackerMeshTests.Run();
OscSenderTests.Run();
DashboardOscTests.Run();
SteamVrStartupTests.Run();
SteamVrLifetimeTests.Run();
Console.WriteLine("Passed 10 additional suites for geometry, map snapshots, USB, PC analysis, live poses, tracker meshes, OSC, dashboard OSC, SteamVR startup and shutdown.");
Console.WriteLine($"Passed {tests.Length + deviceChecks + pairingChecks + configChecks + shutdownChecks + slotChecks + setupChecks} tests ({tests.Length} monitoring, {deviceChecks} controls, {pairingChecks} pairing, {configChecks} settings, {shutdownChecks} shutdown, {slotChecks} pairing display, {setupChecks} map setup)");

static void Check(bool condition)
{
    if (!condition) throw new InvalidOperationException("Unexpected tracker state.");
}

static void Print(TrackerSnapshot s) => Console.WriteLine(
    $"Map {string.Join(", ", s.Trackers.Select(t => $"#{t.DisplayIndex+1} {t.MapLabel} {(t.IsHost == true ? "Master" : "")}"))}. " +
    $"Masks (free, pairing, registered) {s.FreeSlotMask}, {s.PairingMask}, {s.RegisteredSlotMask}. " +
    $"Hub {s.HubRunning}, Server {s.ServerRunning}, Dongle {s.DongleConnected}, " +
    $"Registered {s.Trackers.Count}, Connected {s.Trackers.Count(d => d.Connected)}, " +
    $"Dongle IDs {(s.DongleSerial == null ? 0 : 1)}, Radio addresses {s.Trackers.Count(d => d.RadioAddress != null)}, " +
    $"Radio links {s.Trackers.Count(d => d.RadioConnected == true)}, Searching {s.Trackers.Count(d => d.Searching)}, " +
    $"Tracking {s.Trackers.Count(d => d.Tracking == true)}, Battery available {s.Trackers.Count(d => d.Battery.HasValue)}, Warning {s.Warning != null}");

internal sealed class Fixture : IDisposable
{
    internal const string Inventory = """
        {"Dongles":[{"serial":"test-dongle","Trackers":[
            {"strTrackerSN":"A","strTrackerName":"Left","uTrackerIndex":0,"uDisplayIndex":1,"strTrackerFWVersion":"1.2"},
            {"strTrackerSN":"B","strTrackerName":"Right","uTrackerIndex": 1,"uDisplayIndex":0}
        ]}]}
        """;
    private readonly ViveMonitor _monitor;
    internal readonly string Root = Path.Combine(AppContext.BaseDirectory, $"test-{Guid.NewGuid():N}");
    internal string Config => Path.Combine(Root, "config", "Trackers.json");
    internal string Log => Path.Combine(Root, "Log", $"ViveTrackerServer_{Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture)}.txt");
    internal DateTime Now = new(2024, 1, 31, 11, 15, 00);
    internal RuntimeState Runtime;
    internal Encoding Encoding = Encoding.Unicode;

    internal Fixture()
    {
        Directory.CreateDirectory(Path.Combine(Root, "config"));
        Directory.CreateDirectory(Path.Combine(Root, "Log"));
        File.WriteAllText(Config, Inventory);
        Runtime = new RuntimeState(true, true, Now);
        _monitor = new ViveMonitor(Root, () => Runtime);
    }

    internal TrackerSnapshot Read() => _monitor.Read();
    internal string Record(string body) => $"[{Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)} +9 0x0 INFO {body}\r\n";
    internal void Write(string body) => File.AppendAllText(Log, Record(body), Encoding);
    internal void Link(int slot, string address = "02 12 34 56 78 9a", bool connected = true) => File.AppendAllText(
        Log.Replace("ViveTrackerServer_", "ViveTrackerDongle_"),
        Record($"dumpPUMRFConnect] [1]   - Change Status:    {(connected ? "Connected" : "Disconnected")}, bt mac address: (#{slot})({address})"), Encoding);
    internal void RadioRow(string body) => File.AppendAllText(
        Log.Replace("ViveTrackerServer_", "ViveTrackerDongle_"),
        Record("dumpPUMRFQueryStatus] [1]   - " + body), Encoding);
    internal void Radio(string connecting, string linked)
    {
        RadioRow("Connecting: " + connecting);
        RadioRow("Exist DB: 1 / 1");
        RadioRow("RF Connected: " + linked);
    }
    internal void Slots(string pairing, string registered, string linked)
    {
        RadioRow("Pairing: " + pairing);
        RadioRow("Connecting: 0/0/0/0/0");
        RadioRow("Exist DB: " + registered);
        RadioRow("RF Connected: " + linked);
    }
    internal void Connect() => Write("OETServer::ServiceStatusToVHServer] [1] dongle connected: 1, device counts: 2");
    internal static string Identity(int slot, string serial) =>
        $"OETServer::GetDeviceInfoAndResponse] [1] Response - device index: {slot}, result: 0, sn: ({serial}), model name: (Tracker)";
    internal static string Status(int slot, int tracking, int battery, bool charging = false) =>
        $"OETServer::DeviceStatusToVHServer] [1] display index: 0, device index: {slot}, connected: 1, tracking status: {tracking}, charging: {(charging ? 1 : 0)}, percentage: {battery}";

    public void Dispose() => Directory.Delete(Root, recursive: true);
}
