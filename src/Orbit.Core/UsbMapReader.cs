using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Orbit.Core;

/// <summary>
/// Imports a report from one physically connected Ultimate Tracker. A normal read
/// never invokes HTC's report generator. The caller must confirm a fresh report.
/// </summary>
public static class UsbMapReader
{
    private static readonly SemaphoreSlim Busy = new(1, 1);
    private const string Missing = "No saved USB report found. Choose Create fresh report to collect one.";
    private const string Changed = "The USB report is still changing. Wait for the tracker to finish, then try again.";
    private const string Offline = "The tracker is not ready over USB. Keep it powered on and check the data cable.";
    private const string AdbBusy = "Another Android debugging session is in use. Close it before scanning the tracker.";
    private const long Limit = 1024L * 1024 * 1024;

    public static Task<T> ReadAsync<T>(bool refresh, Func<string, DateTimeOffset?, CancellationToken, T> read,
        IProgress<string> progress, CancellationToken token) =>
        Task.Run(async () =>
        {
            if (!Busy.Wait(0, token)) throw new InvalidOperationException("A USB scan is already running.");
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromMinutes(refresh ? 12 : 4));
                try { return await ScanAsync(refresh, read, progress, timeout.Token); }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    throw new TimeoutException("USB scan timed out. If a report is being created, try reading it again later.");
                }
                catch (Exception ex) when (ex is Win32Exception or UnauthorizedAccessException or IOException)
                {
                    throw new InvalidOperationException("Could not access the HTC tools or temporary report. Check the USB connection and free disk space.");
                }
            }
            finally { Busy.Release(); }
        }, token);

    private static async Task<T> ScanAsync<T>(bool refresh, Func<string, DateTimeOffset?, CancellationToken, T> read,
        IProgress<string> progress, CancellationToken token)
    {
        progress.Report("Looking for a USB tracker…");
        var serial = await FindTracker(token);
        var tools = ToolsDirectory();
        var adb = Path.Combine(tools, @"CommonTools\ADB\adb.exe");
        var retriever = Path.Combine(tools, @"ViveUTUpdateManager\UTCollectLog\Tools\TrackerLogRetriever\UTLogRetriever.exe");
        if (refresh && !File.Exists(retriever))
            throw new InvalidOperationException("HTC's diagnostic tool is missing. Repair the Ultimate Tracker installation.");

        var folder = Directory.CreateTempSubdirectory("Orbit-USB-");
        int? owned = null;
        try
        {
            var before = AdbProcess(adb);
            var devices = await Run(adb, ["devices"], 15, token);
            if (before == null && devices.StartedDaemon) owned = AdbProcess(adb);
            CheckDevice(devices.Output, serial, refresh);
            async Task<Report?> List()
            {
                // Long-running reports leave time for other Android tools to
                // start. Never let an incompatible client restart their server.
                AdbProcess(adb);
                return ParseReport((await Run(adb, ["-s", serial, "ls", "/sdcard/"], 15, token)).Output);
            }

            var previous = await List();
            string path = Path.Combine(folder.FullName, "hdlog.tgz");
            DateTimeOffset? modified;
            if (refresh)
            {
                // UTLogRetriever cannot be scoped with -s. Recheck the physical
                // device and sole ADB target immediately before starting it.
                if (await FindTracker(token) != serial) throw new InvalidOperationException(Offline);
                AdbProcess(adb);
                CheckDevice((await Run(adb, ["devices"], 15, token)).Output, serial, true);
                var logs = folder.CreateSubdirectory("HTC");
                progress.Report("Requesting a new HTC report. Keep the tracker connected…");
                // The HTC tool can exit with an error before the device finishes
                // writing; the new report itself is the success condition.
                await Run(retriever, ["-LogFolder:" + logs.FullName, "-getmap"], 120, token, isRetriever: true);
                var (local, remote) = await WaitForReport(logs, previous, List, progress, token);
                if (local != null)
                {
                    path = local.FullName;
                    modified = local.LastWriteTimeUtc;
                }
                else modified = await Copy(remote!.Value);
            }
            else
            {
                var report = previous ?? throw new InvalidOperationException(Missing);
                progress.Report("Checking the saved report…");
                await Task.Delay(1500, token);
                if (await List() != report) throw new InvalidOperationException(Changed);
                modified = await Copy(report);
            }

            token.ThrowIfCancellationRequested();
            progress.Report("Reading map points and camera positions…");
            return read(path, modified, token);

            async Task<DateTimeOffset?> Copy(Report report)
            {
                ValidateLength(report.Size);
                progress.Report($"Copying the USB report ({report.Size / 1048576d:N1} MB)…");
                AdbProcess(adb);
                await Run(adb, ["-s", serial, "pull", "/sdcard/hdlog.tgz", path], 150, token);
                if (!File.Exists(path) || new FileInfo(path).Length != report.Size || await List() != report)
                    throw new InvalidOperationException(Changed);
                return report.Modified;
            }
        }
        finally
        {
            try
            {
                if (owned != null) await ReleaseOwnedServer(adb, serial, owned.Value);
            }
            finally
            {
                // Only the unique local workspace created above is removed.
                // No delete command is sent to a tracker.
                try { folder.Delete(recursive: true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    throw new InvalidOperationException("Could not remove a local diagnostic copy. Check the Orbit-USB- folder in Windows Temp.");
                }
            }
        }
    }

    internal readonly record struct Report(uint Size, uint Timestamp)
    {
        public DateTimeOffset? Modified => Timestamp == 0 ? null : DateTimeOffset.FromUnixTimeSeconds(Timestamp);
    }

    private static void ValidateLength(long length)
    {
        if (length is <= 0 or > Limit)
            throw new InvalidOperationException("The USB report is empty or exceeds the 1 GB limit.");
    }

    internal static bool IsFresh(Report? value, Report? previous) =>
        value is { Size: > 0 } now && (previous == null || now.Timestamp > previous.Value.Timestamp);

    private static async Task<(FileInfo? Local, Report? Remote)> WaitForReport(DirectoryInfo logs, Report? previous,
        Func<Task<Report?>> list, IProgress<string> progress, CancellationToken token)
    {
        var elapsed = Stopwatch.StartNew();
        var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 4,
            AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
        (string Path, long Size, long Modified)? last = null;
        int repeats = 0;
        while (elapsed.Elapsed < TimeSpan.FromMinutes(8))
        {
            token.ThrowIfCancellationRequested();
            // Some HTC versions copy the finished archive into LogFolder
            // themselves. Never mistake a pre-existing report for a new one.
            var locals = logs.EnumerateFiles("*.tgz", options)
                .Where(f => f.Length > 0 && (previous == null ||
                    (f.Length != previous.Value.Size && new DateTimeOffset(f.LastWriteTimeUtc)
                        .ToUnixTimeSeconds() > previous.Value.Timestamp)))
                .Take(2).ToArray();
            var local = locals.Length == 1 ? locals[0] : null;
            var remote = local == null ? await list() : null;
            (string Path, long Size, long Modified)? current =
                local != null ? (local.FullName, local.Length, local.LastWriteTimeUtc.Ticks) :
                IsFresh(remote, previous) ? ("", remote!.Value.Size, remote.Value.Timestamp) : null;

            if (current is { } file)
            {
                ValidateLength(file.Size);
                repeats = current == last ? repeats + 1 : 0;
                if (repeats >= 2) return (local, remote);
                progress.Report($"Waiting for the report to finish ({file.Size / 1048576d:N1} MB)…");
            }
            else progress.Report($"Waiting for HTC diagnostics ({elapsed.Elapsed:m\\:ss}). This can take several minutes.");
            last = current;
            await Task.Delay(3000, token);
        }
        throw new TimeoutException("No new report was found. Try reading the saved USB report in a few minutes.");
    }

    private static async Task<string> FindTracker(CancellationToken token) =>
        ParseTracker((await Run(Path.Combine(Environment.SystemDirectory, "pnputil.exe"),
            ["/enum-devices", "/connected", "/bus", "USB"], 20, token)).Output);

    internal static string ParseTracker(string rows)
    {
        const string prefix = @"USB\VID_0BB4&PID_06A3\";
        var hits = rows.Replace("\0", "").Split('\n')
            .Where(row => row.Contains(prefix, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (hits.Length == 0)
            throw new InvalidOperationException("Connect and power on one Ultimate Tracker using a USB data cable.");
        if (hits.Length != 1)
            throw new InvalidOperationException("Connect only one Ultimate Tracker by USB before scanning.");
        string unit = hits[0][(hits[0].IndexOf(prefix, StringComparison.OrdinalIgnoreCase) + prefix.Length)..].Trim();
        if (!Regex.IsMatch(unit, @"\A[A-Za-z0-9][A-Za-z0-9._-]{3,39}\z"))
            throw new InvalidOperationException("Could not identify the USB tracker.");
        return unit;
    }

    internal static void CheckDevice(string rows, string serial, bool exclusive)
    {
        var devices = rows.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Where(s => !s.StartsWith("List of devices attached", StringComparison.Ordinal) &&
                        !s.StartsWith("* daemon", StringComparison.Ordinal)).ToArray();
        if (devices.Count(row => Regex.IsMatch(row, "^" + Regex.Escape(serial) + @"\s+device$")) != 1)
            throw new InvalidOperationException(Offline);
        if (exclusive && devices.Length != 1) throw new InvalidOperationException(AdbBusy);
    }

    internal static Report? ParseReport(string listing)
    {
        Report? result = null;
        foreach (var row in listing.Split('\n'))
        {
            string[] parts = row.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0 || parts[^1] != "hdlog.tgz") continue;
            if (result != null || parts.Length != 4 ||
                !Hex(parts[0], out uint mode) || (mode & 0xf000) != 0x8000 ||
                !Hex(parts[1], out uint size) || !Hex(parts[2], out uint timestamp))
                throw new InvalidOperationException("Unexpected USB report listing. Check the HTC tools and retry.");
            result = new Report(size, timestamp);
        }
        return result;
        static bool Hex(string value, out uint n) =>
            uint.TryParse(value, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out n) && value.Length is >= 1 and <= 8;
    }

    private static string ToolsDirectory()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        const string key = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\VIVE HUB";
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                using var hub = machine.OpenSubKey(key);
                if (hub?.GetValue("InstallLocation") is string root && Resolve(root) is { } tools) return tools;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        }
        return Resolve(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "VIVE Hub"))
            ?? throw new InvalidOperationException("Install the VIVE Ultimate Tracker component to enable USB scans.");

        static string? Resolve(string path)
        {
            path = path.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\")) return null;
            string folder = Path.GetFullPath(Path.Combine(path, "VIVE Ultimate Tracker"));
            return File.Exists(Path.Combine(folder, @"CommonTools\ADB\adb.exe")) ? folder : null;
        }
    }

    // Never displace an existing Android SDK server, nor act on a remote server.
    private static int? AdbProcess(string adb)
    {
        if (new[] { "ADB_SERVER_SOCKET", "ANDROID_ADB_SERVER_ADDRESS", "ANDROID_ADB_SERVER_PORT" }
            .Any(n => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(n))))
            throw new InvalidOperationException(AdbBusy);
        var sessions = Process.GetProcessesByName("adb");
        try
        {
            if (sessions.Length == 0) return null;
            if (sessions.Length != 1 || !string.Equals(sessions[0].MainModule?.FileName, adb, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(AdbBusy);
            return sessions[0].Id;
        }
        finally { foreach (var session in sessions) session.Dispose(); }
    }

    private static async Task ReleaseOwnedServer(string adb, string serial, int owned)
    {
        try
        {
            if (AdbProcess(adb) != owned) return;
            var devices = await Run(adb, ["devices"], 4, CancellationToken.None);
            CheckDevice(devices.Output, serial, true);
            if (!devices.StartedDaemon && AdbProcess(adb) == owned)
                await Run(adb, ["kill-server"], 4, CancellationToken.None);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or TimeoutException or Win32Exception or UnauthorizedAccessException)
        {
            // Ownership could not be confirmed. Leave the server alone.
        }
    }

    private static async Task<(string Output, bool StartedDaemon)> Run(string program, string[] args, int timeout,
        CancellationToken token, bool isRetriever = false)
    {
        token.ThrowIfCancellationRequested();
        var info = new ProcessStartInfo(program)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(program)!,
            // HTC can spawn a separate progress window. Don't let inherited
            // pipe handles keep the parent command open after it returns.
            RedirectStandardOutput = !isRetriever, RedirectStandardError = !isRetriever,
            WindowStyle = ProcessWindowStyle.Hidden
        };
        foreach (string arg in args) info.ArgumentList.Add(arg);
        using var child = Process.Start(info) ?? throw new InvalidOperationException("Could not start a USB tool.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(timeout));
        try
        {
            if (isRetriever)
            {
                await child.WaitForExitAsync(deadline.Token);
                return ("", false);
            }
            var stdout = Capture(child.StandardOutput, deadline.Token);
            var stderr = Capture(child.StandardError, deadline.Token);
            await child.WaitForExitAsync(deadline.Token);
            var results = await Task.WhenAll(stdout, stderr).WaitAsync(deadline.Token);
            if (child.ExitCode != 0) throw new InvalidOperationException(Offline);
            return (results[0], results.Any(text => text.Contains("daemon started successfully", StringComparison.OrdinalIgnoreCase)));
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!child.HasExited) { child.Kill(); child.WaitForExit(3000); }
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { }
            token.ThrowIfCancellationRequested();
            throw new TimeoutException("A USB tool timed out. Check the connection and try again.");
        }

        static async Task<string> Capture(StreamReader reader, CancellationToken stop)
        {
            char[] buffer = new char[4096];
            var text = new StringBuilder();
            int count;
            while ((count = await reader.ReadAsync(buffer.AsMemory(), stop)) != 0)
            {
                if (text.Length < 1024 * 1024) text.Append(buffer, 0, count);
            }
            return text.ToString();
        }
    }
}
