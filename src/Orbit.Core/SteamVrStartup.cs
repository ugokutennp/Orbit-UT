using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Orbit.Core;

internal interface ISteamVrApplications : IDisposable
{
    bool IsInstalled(string appKey);
    string BinaryPath(string appKey);
    bool IsDashboardOverlay(string appKey);
    bool AutoLaunch(string appKey);
    void SetAutoLaunch(string appKey, bool enabled);
    void Add(string manifestPath);
    void Remove(string manifestPath);
}

public enum SteamVrStartupState { NotRegistered, Enabled, Disabled, Conflict, Unavailable }

/// <summary>SteamVR owns both the registration and its on/off switch.</summary>
public sealed class SteamVrStartup
{
    internal const string AppKey = "ugokutennp.orbitut";
    private static readonly object Gate = new();
    private readonly string _install, _folder, _launcher, _target, _manifest;
    private readonly Func<ISteamVrApplications> _open;
    private readonly bool _local;

    public SteamVrStartup() : this(AppContext.BaseDirectory, Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "OrbitTracker", "SteamVR"), SteamVrApplications.Open) => _local = true;

    internal SteamVrStartup(string installFolder, string registrationFolder, Func<ISteamVrApplications> open)
    {
        _install = Path.TrimEndingDirectorySeparator(Path.GetFullPath(installFolder));
        _folder = Path.GetFullPath(registrationFolder);
        _launcher = Path.Combine(_folder, "OrbitLatest.exe");
        _target = Path.Combine(_folder, "Releases.txt");
        _manifest = Path.Combine(_folder, "OrbitUT.vrmanifest");
        _open = open;
    }

    public SteamVrStartupState Read()
    {
        lock (Gate)
        {
            if (_local)
            {
                if (!SteamVrApplications.IsAvailable()) return SteamVrStartupState.Unavailable;
                // Avoid starting a utility session for people who never chose to register.
                if (!File.Exists(_manifest)) return SteamVrStartupState.NotRegistered;
            }
            using var apps = _open();
            return Inspect(apps);
        }
    }

    private SteamVrStartupState Inspect(ISteamVrApplications apps)
    {
        if (!apps.IsInstalled(AppKey)) return SteamVrStartupState.NotRegistered;
        // The key alone is not proof that we own an existing registration.
        if (!apps.IsDashboardOverlay(AppKey) ||
            !string.Equals(apps.BinaryPath(AppKey).Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar),
                _launcher, StringComparison.OrdinalIgnoreCase))
            return SteamVrStartupState.Conflict;
        return apps.AutoLaunch(AppKey) ? SteamVrStartupState.Enabled : SteamVrStartupState.Disabled;
    }

    public SteamVrStartupState Register()
    {
        lock (Gate)
        {
            using var apps = _open();
            var current = Inspect(apps);
            if (current != SteamVrStartupState.NotRegistered) return current;
            WriteLaunchFiles();
            bool added = false;
            try
            {
                apps.Add(_manifest);
                added = true;
                if (Inspect(apps) is SteamVrStartupState.NotRegistered or SteamVrStartupState.Conflict)
                    throw new InvalidOperationException("SteamVR did not recognize the Orbit UT startup entry.");
                apps.SetAutoLaunch(AppKey, true);
                if (Inspect(apps) != SteamVrStartupState.Enabled)
                    throw new InvalidOperationException("SteamVR did not enable startup for Orbit UT.");
                return SteamVrStartupState.Enabled;
            }
            catch
            {
                // Only roll back the manifest added by this operation. Never remove another app by key.
                if (added) apps.Remove(_manifest);
                if (!apps.IsInstalled(AppKey)) DeleteLaunchFiles();
                throw;
            }
        }
    }

    public SteamVrStartupState Remove()
    {
        lock (Gate)
        {
            using var apps = _open();
            var current = Inspect(apps);
            if (current is SteamVrStartupState.Conflict or SteamVrStartupState.NotRegistered) return current;
            if (current == SteamVrStartupState.Enabled) apps.SetAutoLaunch(AppKey, false);
            try
            {
                apps.Remove(_manifest);
                if (apps.IsInstalled(AppKey))
                    throw new InvalidOperationException("SteamVR still lists Orbit UT. Reopen Settings to check again.");
            }
            catch
            {
                if (current == SteamVrStartupState.Enabled && Inspect(apps) == SteamVrStartupState.Disabled)
                    apps.SetAutoLaunch(AppKey, true);
                throw;
            }
            DeleteLaunchFiles();
            return SteamVrStartupState.NotRegistered;
        }
    }

    private void WriteLaunchFiles()
    {
        string exe = Path.Combine(_install, "Orbit.exe");
        string launcher = Path.Combine(_install, "OrbitLatest.exe");
        if (!File.Exists(exe) || !File.Exists(launcher))
            throw new InvalidOperationException("Orbit UT is missing files. Extract the full release ZIP and try again.");
        if (_local && (_install.StartsWith(@"\\", StringComparison.Ordinal) ||
            new DriveInfo(Path.GetPathRoot(_install)!).DriveType != DriveType.Fixed))
            throw new InvalidOperationException("Move Orbit UT to a local drive before registering with SteamVR.");

        var dir = new DirectoryInfo(_install);
        bool versioned = Regex.IsMatch(dir.Name, @"^Orbit-UT-[0-9]+\.[0-9]+\.[0-9]+-win-x64$",
            RegexOptions.CultureInvariant);
        string target = versioned && dir.Parent != null ? dir.Parent.FullName : exe;
        var manifest = new
        {
            source = "builtin",
            applications = new[]
            {
                new
                {
                    app_key = AppKey,
                    launch_type = "binary",
                    binary_path_windows = _launcher,
                    working_directory = _folder,
                    arguments = "--startup",
                    is_dashboard_overlay = true,
                    strings = new { en_us = new { name = "Orbit UT" } }
                }
            }
        };
        Directory.CreateDirectory(_folder);
        if ((File.GetAttributes(_folder) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("The SteamVR startup folder must be a local folder.");
        WriteFile(_launcher, File.ReadAllBytes(launcher));
        WriteFile(_target, Encoding.UTF8.GetBytes(target));
        WriteFile(_manifest, JsonSerializer.SerializeToUtf8Bytes(manifest));
    }

    private static void WriteFile(string path, byte[] bytes)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, path, overwrite: true);
        }
        finally { File.Delete(temp); }
    }

    private void DeleteLaunchFiles()
    {
        if (!Directory.Exists(_folder) || (File.GetAttributes(_folder) & FileAttributes.ReparsePoint) != 0) return;
        File.Delete(_manifest);
        File.Delete(_target);
        File.Delete(_launcher);
    }
}
