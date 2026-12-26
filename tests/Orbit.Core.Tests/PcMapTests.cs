using System.Runtime.CompilerServices;
using System.Text;
using Orbit.Core;

internal static class PcMapTests
{
    public static void Run()
    {
        static void Check(bool condition, [CallerLineNumber] int line = 0)
        {
            if (!condition) throw new Exception($"PcMapTests failed on line {line}");
        }
        var root = Directory.CreateTempSubdirectory("OrbitMapTest-");
        try
        {
            PcMapAnalysis Read() => PcMapAnalysis.Read(root.FullName, new DateTime(2026, 10, 1));
            Check(Read() is { Quality.Length: 0, Created: null, LossReports: null, SessionStart: null });
            string config = Path.Combine(root.CreateSubdirectory("config").FullName, "Calibration.json");
            const string valid = """{"map_setup":{"last_map_creation_time":1792000000,"map_quality":[70,71,72,73,74,75,0,100]}}""";
            File.WriteAllText(config, valid);
            Check(Read().Quality.SequenceEqual(new[] { 70, 71, 72, 73, 74, 75, 0, 100 }));
            Check(Read().Created?.ToUnixTimeSeconds() == 1792000000);
            File.WriteAllText(config, valid.Replace("100]", "101]"));
            Check(Read() is { Quality.Length: 0, Created: not null });
            File.WriteAllText(config, valid.Replace(",100]", "]"));
            Check(Read().Quality.Length == 0);
            File.WriteAllText(config, valid[..25]);
            Check(Read() is { Quality.Length: 0, Created: null });

            string logs = root.CreateSubdirectory("Log").FullName;
            string first = Path.Combine(logs, "ViveTrackerServer_20261001.txt");
            string second = Path.Combine(logs, "ViveTrackerServer_20261002.txt");
            string Status(int slot, int state, int tracking = 2, int usb = 0, int host = 0) =>
                $"OETServer::DeviceStatusToVHServer] display index: 4, device index: {slot}, connected: 1, " +
                $"tracking status: {tracking}, map state: {state}, has map: 1, is host: {host}, bIsConnectedOnUSB: {usb},";
            const string loss = "OET LOST TRACKING! index: 0";
            string A(string text) => "[2026-10-01 23:59:58.000 +9 INFO " + text + "\r\n";
            string B(int sec, string text) => $"[2026-10-02 00:00:{sec:00}.250 +9 INFO " + text + "\r\n";
            File.WriteAllText(first, A("Tracker Server Starts.") + A(loss) + A(Status(0, 1, 3)) +
                A(loss) + A(Status(1, 1, 3)) + A(Status(2, 1, usb: 1)), Encoding.Unicode);
            Check(Read().LossReports == null);
            string sequence = B(0, Status(0, 1, 3)) + B(1, Status(0, 2)) +
                B(2, "Remove tracker (1)") + B(3, Status(1, 2)) +
                B(4, loss) + B(4, loss) + B(5, loss) + B(6, Status(0, 2)) +
                B(7, loss) + B(8, Status(0, 2, usb: 1)) + B(9, loss) +
                B(10, Status(3, 1, host: 1)) + B(11, Status(3, 2)) +
                B(12, "---- Log End ----") + B(13, "Tracker Server Starts.") +
                B(14, Status(3, 1, 3)) + B(15, "OET LOST TRACKING! index: 3");
            File.WriteAllText(second, sequence, Encoding.Unicode);
            var old = Read();
            Check(old.SessionStart?.Day == 1 && old.SessionEnd?.Day == 2);
            Check(old.SyncSeconds is [3.25] && old.LossReports == 2);
            File.AppendAllText(second, B(16, "Tracker Server Starts.") + B(17, Status(3, 2)) +
                B(18, "OET LOST TRACKING! index: 3").TrimEnd(), Encoding.Unicode);
            Check(Read() is { LossReports: 0, SyncSeconds.Length: 0 });
            File.AppendAllText(second, "\r\n" + B(19, "Remove tracker (3)") + B(20, Status(0, 1, 3)) +
                B(21, loss), Encoding.Unicode);
            Check(Read() is { LossReports: 1, SyncSeconds.Length: 0 });
            File.AppendAllText(second, B(22, Status(0, 2)), Encoding.Unicode);
            Check(Read() is { LossReports: 0, SyncSeconds: [2.0] });
        }
        finally { root.Delete(recursive: true); }
    }
}
