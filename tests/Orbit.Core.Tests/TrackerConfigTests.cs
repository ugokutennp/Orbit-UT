using System.Runtime.CompilerServices;
using System.Text.Json;
using Orbit.Core;

internal static class TrackerConfigTests
{
    internal static int Run()
    {
        int passed = 0;
        void Check(bool condition, [CallerLineNumber] int line = 0)
        {
            if (!condition) throw new Exception($"TrackerConfigTests failed on line {line}");
            passed++;
        }

        var dir = Directory.CreateTempSubdirectory("orbit-config-");
        var path = Path.Combine(dir.FullName, "Config.ini");
        const string initial = """
            {"extra":{"camera_frame_rate":999},"server":{"camera_frame_rate":50,
            "is_auto_sleep":false,"auto_sleep_timeout":0,"log_level":"info","future":[1,2]}}
            """;
        try
        {
            File.WriteAllText(path, initial);
            var cfg = TrackerConfig.Load(path);
            Check(cfg.Frequency == 50 && !cfg.AutoSleep);
            Check(cfg.TrySave(50, false) && File.ReadAllText(path) == initial && !File.Exists(path + ".orbit.bak"));
            Check(cfg.TrySave(60, true));
            Check(File.ReadAllText(path + ".orbit.bak") == initial);
            var saved = TrackerConfig.Load(path);
            Check(saved.Frequency == 60 && saved.AutoSleep);
            using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
            var server = doc.RootElement.GetProperty("server");
            Check(server.GetProperty("auto_sleep_timeout").GetInt32() == 0);
            Check(server.GetProperty("log_level").GetString() == "info");
            Check(server.GetProperty("future").GetArrayLength() == 2);
            Check(doc.RootElement.GetProperty("extra").GetProperty("camera_frame_rate").GetInt32() == 999);
            Check(cfg.TrySave(50, false) && TrackerConfig.Load(path).Frequency == 50);
            var external = File.ReadAllText(path).Replace("info", "warn");
            File.WriteAllText(path, external);
            Check(!cfg.TrySave(60, false) && File.ReadAllText(path) == external);
            Check(dir.GetFiles("*.tmp").Length == 0);
            try { cfg.TrySave(55, true); Check(false); }
            catch (ArgumentOutOfRangeException) { passed++; }
            foreach (var invalid in new[] { "{", "{}", initial.Replace("50", "55"),
                         initial.Replace("false", "0"), initial.Replace("false", "false,\"is_auto_sleep\":true") })
            {
                File.WriteAllText(path, invalid);
                try { TrackerConfig.Load(path); Check(false); }
                catch (Exception ex) when (ex is InvalidDataException or JsonException) { passed++; }
                Check(File.ReadAllText(path) == invalid);
            }
        }
        finally
        {
            dir.Delete(recursive: true);
        }
        return passed;
    }
}
