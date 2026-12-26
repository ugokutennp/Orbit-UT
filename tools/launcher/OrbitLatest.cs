using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("Orbit UT")]
[assembly: AssemblyProduct("Orbit UT Launcher")]
[assembly: AssemblyDescription("Open the latest local Orbit UT release")]
[assembly: AssemblyVersion("1.1.0.0")]

internal static class OrbitLatest
{
    private static readonly Regex ReleaseName = new Regex(
        @"^(?:Orbit-UT|OrbitTracker)-([0-9]+\.[0-9]+\.[0-9]+)-win-x64$", RegexOptions.CultureInvariant);
    private static readonly string[] Required = {
        "Orbit.exe", "Orbit.dll", "Orbit.Core.dll", "Orbit.pri", "Orbit.deps.json",
        "Orbit.runtimeconfig.json", "App.xbf", "MainWindow.xbf", "TrackerRow.xbf",
        "SettingsPage.xbf", "PairingTile.xbf", "TrackerPicture.xbf",
        @"Assets\Orbit.ico", @"Assets\Orbit.png", "Microsoft.UI.Xaml.dll",
        "coreclr.dll", "hostfxr.dll", "hostpolicy.dll", "System.Private.CoreLib.dll",
        "WinRT.Runtime.dll", "Microsoft.WinUI.dll", "Microsoft.WindowsAppRuntime.dll"
    };

    private static bool IsRegularFile(string path)
    {
        var file = new FileInfo(path);
        return file.Exists && file.Length > 0 && (file.Attributes & FileAttributes.ReparsePoint) == 0;
    }

    // A ZIP is optional. When available its directory gives us the complete
    // file list even if another process is still expanding the release.
    private static bool Complete(DirectoryInfo folder, Version version)
    {
        try
        {
            if (!Required.All(f => IsRegularFile(Path.Combine(folder.FullName, f)))) return false;
            var info = FileVersionInfo.GetVersionInfo(Path.Combine(folder.FullName, "Orbit.exe"));
            bool renamed = folder.Name.StartsWith("Orbit-UT-", StringComparison.Ordinal);
            // The publish script copies the guide last. Legacy OrbitTracker releases used a Japanese filename.
            string guide = renamed ? "GETTING-STARTED.txt" : "\u306F\u3058\u3081\u306B.txt";
            if (!IsRegularFile(Path.Combine(folder.FullName, guide))) return false;
            if (renamed && (!IsRegularFile(Path.Combine(folder.FullName, "Orbit.Scene.dll"))
                || !IsRegularFile(Path.Combine(folder.FullName, "LiveView.xbf"))
                || !IsRegularFile(Path.Combine(folder.FullName, "MapView.xbf")))) return false;
            if (info.ProductName != (renamed ? "Orbit UT" : "Orbit Tracker") || info.ProductVersion != version.ToString()
                || info.FileMajorPart != version.Major || info.FileMinorPart != version.Minor
                || info.FileBuildPart != version.Build) return false;

            string zip = folder.FullName + ".zip";
            if (!File.Exists(zip)) return true;
            if (!IsRegularFile(zip)) return false;
            using (var stream = File.OpenRead(zip))
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Read))
            {
                string prefix = folder.Name + "/";
                bool hasExe = false;
                foreach (var entry in archive.Entries)
                {
                    if (entry.Name.Length == 0) continue;
                    if (!entry.FullName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;
                    string relative = entry.FullName.Substring(prefix.Length).Replace('/', '\\');
                    if (Path.IsPathRooted(relative) || relative.Contains(":") || relative.Split('\\').Contains("..")) return false;
                    var target = new FileInfo(Path.Combine(folder.FullName, relative));
                    if (!target.Exists || target.Length != entry.Length ||
                        (target.Attributes & FileAttributes.ReparsePoint) != 0) return false;
                    if (relative == "Orbit.exe") hasExe = true;
                }
                return hasExe;
            }
        }
        catch (Exception) { return false; } // Skip a busy, incomplete or inaccessible release.
    }

    internal static string Resolve(string home)
    {
        var roots = new List<string> { home };
        string list = Path.Combine(home, "Releases.txt");
        try
        {
            if (IsRegularFile(list))
            {
                string path = File.ReadAllText(list).Trim();
                if (Regex.IsMatch(path, @"^[a-zA-Z]:\\") && new DriveInfo(path.Substring(0, 3)).DriveType == DriveType.Fixed)
                    roots.Add(Path.GetFullPath(path));
            }
        }
        catch (Exception) { } // The installed copy is independent of the project directory.

        var candidates = new List<KeyValuePair<Version, DirectoryInfo>>();
        foreach (string root in roots)
        {
            try
            {
                foreach (var dir in new DirectoryInfo(root).GetDirectories("Orbit*-*-win-x64"))
                {
                    var name = ReleaseName.Match(dir.Name);
                    Version version;
                    if (name.Success && Version.TryParse(name.Groups[1].Value, out version) &&
                        (dir.Attributes & FileAttributes.ReparsePoint) == 0)
                        candidates.Add(new KeyValuePair<Version, DirectoryInfo>(version, dir));
                }
            }
            catch (Exception) { } // Unavailable source folder, keep the other candidates.
        }
        foreach (var candidate in candidates.OrderByDescending(c => c.Key))
            if (Complete(candidate.Value, candidate.Key))
                return Path.Combine(candidate.Value.FullName, "Orbit.exe");
        return null;
    }

    [STAThread]
    private static int Main(string[] args)
    {
        bool startup = args.Length == 1 && args[0] == "--startup";
        bool check = args.Length == 1 && args[0] == "--resolve";
        if (args.Length != 0 && !startup && !check) return 2;
        try
        {
            EventWaitHandle instance;
            if (!check && EventWaitHandle.TryOpenExisting(@"Local\OrbitTracker.Desktop.Window", out instance))
            {
                using (instance) { if (!startup) instance.Set(); }
                return 0;
            }

            string exe = Resolve(AppDomain.CurrentDomain.BaseDirectory);
            if (exe == null) throw new FileNotFoundException("No complete Orbit UT release was found.");
            if (check) { Console.WriteLine(exe); return 0; }
            using (Process.Start(new ProcessStartInfo(exe)
            {
                WorkingDirectory = Path.GetDirectoryName(exe),
                UseShellExecute = false
            })) { }
            return 0;
        }
        catch (Exception error)
        {
            if (check) Console.Error.WriteLine(error.Message);
            else if (!startup) MessageBox.Show(error.Message, "Orbit UT", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }
}
