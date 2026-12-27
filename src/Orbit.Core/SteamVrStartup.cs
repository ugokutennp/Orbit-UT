using System.Diagnostics;
using System.Security.Cryptography;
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

    // Only the two byte-for-byte launcher builds shipped in 0.5.4 and
    // 0.5.5-0.5.6 lack SteamVR session tagging. Leave custom builds alone.
    private static bool CanUpgrade(string source, byte[] installed)
    {
        if (Convert.ToHexString(SHA256.HashData(installed)) is not
            ("9D8FB42A9C55EC5CF719E5652819103800BECD7024F2B30CCFA453C55B4C8F1C" or
             "FFAB2D8229BC2E53DB583C6A0FD8942EC0F97583D9DBD932816469DACBD123FC")) return false;
        var info = FileVersionInfo.GetVersionInfo(source);
        return info is { ProductName: "Orbit UT Launcher", OriginalFilename: "OrbitLatest.exe", ProductVersion: "1.3.0.0" };
    }

    internal bool UpgradeLauncherIfRegistered() => TryUpgradeLauncher(CanUpgrade);

    // Leave registration, auto-launch preference, manifest and release selection
    // untouched. A missing, locked, modified or unrelated installation is a no-op.
    internal bool TryUpgradeLauncher(Func<string, byte[], bool> canUpgrade)
    {
        lock (Gate)
        {
            try
            {
                if (!DirectFolder(_folder) || !DirectFolder(_install)) return false;
                string source = Path.Combine(_install, "OrbitLatest.exe");
                if (!Regular(_manifest, 32768) || !Regular(_target, 32768) ||
                    !Regular(_launcher, 1048576) || !Regular(source, 1048576) ||
                    !File.Exists(Path.Combine(_install, "Orbit.exe"))) return false;

                // Hold both configuration files and the replacement image open
                // while checking ownership and staging the atomic replacement.
                using var manifest = File.OpenRead(_manifest);
                using var target = File.OpenRead(_target);
                using var replacement = File.OpenRead(source);
                if (!Contents(manifest).AsSpan().SequenceEqual(ManifestBytes())) return false;
                var selection = Contents(target);
                if (!selection.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(LaunchTarget())) &&
                    !selection.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(Path.Combine(_install, "Orbit.exe"))))
                    return false;
                byte[] old;
                using (var installed = File.OpenRead(_launcher)) old = Contents(installed);
                if (!canUpgrade(source, old)) return false;
                using var apps = _open();
                if (Inspect(apps) is not (SteamVrStartupState.Enabled or SteamVrStartupState.Disabled))
                    return false;
                using var current = new FileStream(_launcher, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                if (current.Length != old.Length || !Contents(current).AsSpan().SequenceEqual(old)) return false;
                WriteFile(_launcher, Contents(replacement), replaceExisting: true);
                return true;
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or
                ArgumentException or NotSupportedException or System.ComponentModel.Win32Exception or InvalidDataException)
            {
                // A future launch can retry if SteamVR or the launcher was busy.
                return false;
            }
        }

        static byte[] Contents(FileStream stream)
        {
            if (stream.Length is 0 or > 1048576) throw new InvalidDataException();
            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            return bytes;
        }
    }

    private static bool DirectFolder(string path)
    {
        if (path.StartsWith(@"\\", StringComparison.Ordinal) ||
            new DriveInfo(Path.GetPathRoot(path)!).DriveType != DriveType.Fixed) return false;
        for (var dir = new DirectoryInfo(path); dir != null; dir = dir.Parent)
            if (!dir.Exists || (dir.Attributes & FileAttributes.ReparsePoint) != 0) return false;
        return true;
    }

    private static bool Regular(string path, long maximum)
    {
        var file = new FileInfo(path);
        return file.Exists && file.Length > 0 && file.Length <= maximum &&
            (file.Attributes & FileAttributes.ReparsePoint) == 0;
    }

    private string LaunchTarget()
    {
        var dir = new DirectoryInfo(_install);
        bool versioned = Regex.IsMatch(dir.Name, @"^Orbit-UT-[0-9]+\.[0-9]+\.[0-9]+-win-x64$",
            RegexOptions.CultureInvariant);
        return versioned && dir.Parent != null ? dir.Parent.FullName : Path.Combine(_install, "Orbit.exe");
    }

    private byte[] ManifestBytes()
    {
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
        return JsonSerializer.SerializeToUtf8Bytes(manifest);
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

        Directory.CreateDirectory(_folder);
        if ((File.GetAttributes(_folder) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("The SteamVR startup folder must be a local folder.");
        WriteFile(_launcher, File.ReadAllBytes(launcher));
        WriteFile(_target, Encoding.UTF8.GetBytes(LaunchTarget()));
        WriteFile(_manifest, ManifestBytes());
    }

    private static void WriteFile(string path, byte[] bytes, bool replaceExisting = false)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllBytes(temp, bytes);
            if (replaceExisting) File.Replace(temp, path, null);
            else File.Move(temp, path, overwrite: true);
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
