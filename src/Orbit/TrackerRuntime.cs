using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Win32;
using Orbit.Core;

namespace Orbit;

/// <summary>The HTC server watches its parent. Keeping Orbit UT alive owns the session.
/// Never invoke Hub, modify registration, or kill a process already started by someone else.</summary>
internal sealed class TrackerRuntime : IDisposable
{
    private Process? _child;
    public bool OwnsServer => _child is { HasExited: false };

    public static bool IsRunning(string processName)
    {
        var processes = Process.GetProcessesByName(processName);
        foreach (var process in processes) process.Dispose();
        return processes.Length > 0;
    }

    public static bool HubRunning => IsRunning("VHConsole") || IsRunning("ViveHubServer");
    // tracker_setup_lite is the SteamVR space calibrator and can run at the same time.
    internal static bool MapSetupRunning => IsRunning("tracker_setup");
    internal static bool DeviceBusy => HubRunning || MapSetupRunning;


    private static string? MapSetupPath() =>
        Locate(Path.Combine("VIVE Ultimate Tracker", "ViveUTTrackerSetup", "tracker_setup.exe"));

    internal static bool MapSetupInstalled => MapSetupPath() != null;

    // Mirror HTC's visible, argument-free launch. Never issue any scan, reset,
    // tracker selection or save command. The external tool owns the entire flow.
    internal static string? OpenMapSetup(ViveMonitor monitor)
    {
        var path = MapSetupPath();
        var blocked = MapSetupPolicy.BlockReason(monitor.Read(), HubRunning, MapSetupRunning,
            pairing: false, installed: path != null);
        if (blocked != null) return blocked;
        if (path == null || !string.Equals(FileVersionInfo.GetVersionInfo(path).ProductName,
                "VIVE Ultimate Tracker Setup", StringComparison.OrdinalIgnoreCase))
            return "Could not identify HTC's map setup tool. Check your Ultimate Tracker installation.";
        using var setup = Process.Start(new ProcessStartInfo(path)
        {
            WorkingDirectory = Path.GetDirectoryName(path)!,
            UseShellExecute = false,
            WindowStyle = ProcessWindowStyle.Normal
        });
        return setup == null || setup.WaitForExit(950)
            ? "HTC setup stopped during startup. Check the connection and try again." : null;
    }

    internal static string? TrackerModel() =>
        Locate(Path.Combine("VIVE Ultimate Tracker", "ViveUTOpenVrDriver", "vive_ultimate_tracker",
            "resources", "rendermodels", "vive_ultimate_tracker", "Vive_Ultimate_Tracker.obj"));

    internal static string? ProductImage() =>
        Locate(Path.Combine("VIVE Hub", "VHConsole", "Assets", "Icon_OET.png"));

    private static string? Locate(string relativePath)
    {
        const string key = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\VIVE HUB";
        foreach (RegistryView view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                using var installed = machine.OpenSubKey(key);
                if (installed?.GetValue("InstallLocation") is string path && Resolve(path) is { } file)
                    return file;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        }
        return Resolve(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "VIVE Hub"));

        string? Resolve(string path)
        {
            path = path.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\")) return null;
            var file = Path.Combine(path, relativePath);
            return File.Exists(file) ? Path.GetFullPath(file) : null;
        }
    }

    public string? Start()
    {
        try
        {
            if (HubRunning) return "Close VIVE Hub before starting the tracker server.";
            if (OwnsServer || IsRunning("ViveTrackerServer")) return null;
            var path = Locate(Path.Combine("VIVE Ultimate Tracker", "ViveUTServer", "ViveTrackerServer.exe"));
            if (path == null)
                return "Tracker server not found. Install the VIVE Ultimate Tracker service using the VIVE Hub installer.";
            _child?.Dispose();
            _child = Process.Start(new ProcessStartInfo(path)
            {
                WorkingDirectory = Path.GetDirectoryName(path)!,
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            });
            if (_child == null || _child.WaitForExit(650))
                return "The tracker server stopped during startup. Wait a moment and try again.";
            return null;
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException
            or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return "Couldn't start the tracker server. Check the installation path and your permissions.";
        }
    }

    public void Dispose() => _child?.Dispose();
}
