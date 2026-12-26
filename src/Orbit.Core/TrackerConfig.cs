using System.Text.Json;
using System.Text.Json.Nodes;

namespace Orbit.Core;

/// <summary>A snapshot of the JSON stored in the tracker's Config.ini.</summary>
public sealed class TrackerConfig
{
    private readonly string _path;
    private byte[] _original;
    public int Frequency { get; private set; }
    public bool AutoSleep { get; private set; }

    public static TrackerConfig Load() => Load(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "HTC", "ViveSoftware", "ViveUltimateTracker", "config", "Config.ini"));

    internal static TrackerConfig Load(string path) => new(path, Read(path));

    private static byte[] Read(string path)
    {
        if (new FileInfo(path).Length > 1_048_576) throw new InvalidDataException();
        return File.ReadAllBytes(path);
    }

    private static JsonObject Parse(byte[] bytes)
    {
        var json = bytes.AsSpan();
        if (json.StartsWith("\uFEFF"u8)) json = json[3..];
        if (JsonNode.Parse(json, documentOptions: new() { AllowDuplicateProperties = false })
            is not JsonObject root || root["server"] is not JsonObject)
            throw new InvalidDataException();
        return root;
    }

    private TrackerConfig(string path, byte[] bytes)
    {
        var server = Parse(bytes)["server"]!;
        if (server["camera_frame_rate"] is not JsonValue rate || !rate.TryGetValue<int>(out var hz)
            || hz is not (50 or 60) || server["is_auto_sleep"] is not JsonValue sleep
            || !sleep.TryGetValue<bool>(out var enabled))
            throw new InvalidDataException();
        _path = path;
        _original = bytes;
        Frequency = hz;
        AutoSleep = enabled;
    }

    /// <summary>Returns false for a stale snapshot. Never create a missing server configuration.</summary>
    public bool TrySave(int frequency, bool autoSleep)
    {
        if (frequency is not (50 or 60)) throw new ArgumentOutOfRangeException(nameof(frequency));
        if (Frequency == frequency && AutoSleep == autoSleep) return true;
        var root = Parse(_original);
        var server = root["server"]!;
        server["camera_frame_rate"] = frequency;
        server["is_auto_sleep"] = autoSleep;
        var bytes = JsonSerializer.SerializeToUtf8Bytes(root, new JsonSerializerOptions { WriteIndented = true });
        if (_original.AsSpan().StartsWith("\uFEFF"u8)) bytes = [0xef, 0xbb, 0xbf, .. bytes];

        var temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                output.Write(bytes);
                output.Flush(true);
            }
            // Deny in-place writes while comparing, but permit the atomic replacement.
            using var current = File.Open(_path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (current.Length != _original.Length) return false;
            var check = new byte[_original.Length];
            current.ReadExactly(check);
            if (!check.AsSpan().SequenceEqual(_original)) return false;
            File.Replace(temp, _path, _path + ".orbit.bak");
            _original = bytes;
            Frequency = frequency;
            AutoSleep = autoSleep;
            return true;
        }
        finally
        {
            File.Delete(temp);
        }
    }
}
