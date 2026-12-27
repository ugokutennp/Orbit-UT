using System.Text.Json;
using Orbit.Core;

namespace Orbit;

internal sealed class Preferences
{
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "OrbitTracker", "settings.json");

    public int Theme { get; set; }
    public bool Pin { get; set; }
    public bool Acrylic { get; set; } = true;
    public bool StartServer { get; set; } = true;
    public bool HideSerial { get; set; } = true;
    public bool TrayOnClose { get; set; }
    public bool PowerOffOnExit { get; set; } = true;
    public OscDestination? OscTarget { get; set; }

    public static Preferences Load()
    {
        try
        {
            if (File.Exists(FilePath) && new FileInfo(FilePath).Length < 512_000)
            {
                var saved = JsonSerializer.Deserialize<Preferences>(File.ReadAllText(FilePath));
                if (saved != null)
                {
                    saved.Theme = Math.Clamp(saved.Theme, 0, 2);
                    if (saved.OscTarget?.IsValid() != true) saved.OscTarget = null;
                    return saved;
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        return new();
    }

    public bool Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath + ".new", JsonSerializer.Serialize(this));
            File.Move(FilePath + ".new", FilePath, overwrite: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}
