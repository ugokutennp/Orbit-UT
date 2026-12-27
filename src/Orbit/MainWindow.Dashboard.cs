using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Text;
using Orbit.Core;

namespace Orbit;

public sealed partial class MainWindow
{
    private readonly CancellationTokenSource _dashboardStop = new();
    private DashboardPipe? _dashboardOutput;
    private bool _dashboardLive;
    private TrackerSnapshot? _simulated;
    private DashboardState? _published;
    private int _revision;
    private long _lastStatusRead;
    private readonly DashboardOsc _dashboardOsc = new();
    private bool _simulatedOsc;

    private void StartDashboard()
    {
        bool preview = _demo && Environment.GetCommandLineArgs().Contains("--dashboard-preview");
        var stop = _dashboardStop.Token;
        _ = Task.Run(async () =>
        {
            int lastServer = -1;
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    int server = preview ? 0 : FindSteamVr();
                    if (preview || (server != 0 && server != lastServer))
                    {
                        lastServer = server;
                        try
                        {
                            int result = await RunDashboardAsync(server, stop);
                            // The compositor can appear well before OpenVR is ready.
                            // Retry only initialization, never an explicit quit or overlay error.
                            for (int delay = 3500; result == 3 && !preview && delay <= 28000; delay *= 2)
                            {
                                await Task.Delay(delay, stop);
                                if (FindSteamVr() == server) result = await RunDashboardAsync(server, stop);
                                else result = 0;
                            }
                            if (result != 0 && !stop.IsCancellationRequested)
                                DashboardMessage($"Dashboard stopped ({result}). Reopen Orbit UT to retry.", preview);
                            else if (preview)
                                DispatcherQueue.TryEnqueue(() => { if (!_closed) Close(); });
                        }
                        catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
                        catch (Exception ex)
                        {
                            DashboardMessage(ex is InvalidOperationException ? ex.Message :
                                "Couldn't start the dashboard helper. Check the extracted files.", preview);
                        }
                        if (preview) return;
                    }
                    if (server == 0) lastServer = -1;
                    await Task.Delay(3000, stop);
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            catch (Exception) { DashboardMessage("SteamVR detection stopped. Reopen Orbit UT to retry.", preview); }
        }, stop);
    }

    private static int FindSteamVr()
    {
        static int Find(string name, int session)
        {
            var processes = Process.GetProcessesByName(name);
            try
            {
                foreach (var process in processes)
                {
                    try { if (process.SessionId == session && !process.HasExited) return process.Id; }
                    catch (InvalidOperationException) { }
                    catch (System.ComponentModel.Win32Exception) { }
                }
                return 0;
            }
            finally { foreach (var process in processes) process.Dispose(); }
        }
        using var self = Process.GetCurrentProcess();
        int server = Find("vrserver", self.SessionId);
        return server > 0 && Find("vrcompositor", self.SessionId) > 0 ? server : 0;
    }

    private async Task<int> RunDashboardAsync(int server, CancellationToken stop)
    {
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "Orbit.Dashboard.exe"))
        {
            WorkingDirectory = AppContext.BaseDirectory,
            RedirectStandardInput = true,
            StandardInputEncoding = Encoding.ASCII,
            RedirectStandardOutput = true,
            StandardOutputEncoding = Encoding.ASCII,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        start.ArgumentList.Add(((nuint)_hwnd).ToString(CultureInfo.InvariantCulture));
        start.ArgumentList.Add(server == 0 ? "preview" : server.ToString(CultureInfo.InvariantCulture));
        start.ArgumentList.Add(TrackerRuntime.ProductImage() ?? "");
        if (TrackerRuntime.TrackerModel() is string model) start.ArgumentList.Add(model);
        // Keep the checks and handles separate from the short-lived startup registration session.
        var paths = server == 0 ? default : SteamVrLibrary.Locate();
        if (server != 0) SteamVrLibrary.CheckInstallation(paths.Server!);
        using var api = server == 0 ? null : SteamVrLibrary.OpenVerified(paths.Api!);
        using var client = server == 0 ? null : SteamVrLibrary.OpenVerified(paths.Client!);
        stop.ThrowIfCancellationRequested();
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Dashboard helper unavailable.");
        var outbound = new DashboardPipe();
        var send = outbound.WriteAsync(process.StandardInput, stop);
        try
        {
            string? problem = null;
            while (await process.StandardOutput.ReadLineAsync(stop) is { } line)
            {
                if (line.Split(' ') is [var kind, var number] && (kind is "overlay-error" or "render-error")
                    && int.TryParse(number, out int code))
                {
                    if (kind == "overlay-error")
                        problem = code == 17 ? "Another Orbit UT instance already owns the SteamVR dashboard tab." :
                            $"SteamVR could not display Orbit UT (OpenVR overlay error {code}).";
                    if (kind == "render-error")
                        problem = $"Could not render the dashboard (graphics error 0x{code:X8}).";
                }
                else DashboardEvent(outbound, line, server == 0);
            }
            await process.WaitForExitAsync(stop);
            if (problem != null) throw new InvalidOperationException(problem);
            return process.ExitCode;
        }
        finally
        {
            outbound.Complete();
            DashboardEvent(outbound, "hide", server == 0);
            await send;
        }
    }

    private void DashboardMessage(string text, bool preview) =>
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_closed || _exiting) return;
            if (preview && _hidden) ShowMain();
            Notify(text);
        });

    private void DashboardEvent(DashboardPipe output, string line, bool preview)
    {
        long received = Environment.TickCount64;
        DispatcherQueue.TryEnqueue(async () =>
        {
            if (_closed || _exiting) return;
            bool sync = line is "sync 0" or "sync 1";
            if (line == "show" || (sync && _dashboardOutput == null))
            {
                if (_dashboardLive) SetDashboardLive(false);
                if (preview && !_hidden)
                {
                    _hidden = true;
                    AppWindow.Hide();
                }
                _dashboardOutput = output;
                _published = null;
                _dashboardOsc.Reset();
                if (!_timer.IsRunning) _timer.Start();
                if (_last != null && Environment.TickCount64 - _lastStatusRead is >= 0 and <= 2000)
                    PublishDashboard();
                if (sync) SetDashboardLive(line == "sync 1");
                await RefreshAsync();
                return;
            }
            if (output != _dashboardOutput || line == "ready") return;
            if (sync)
            {
                if (!_timer.IsRunning) _timer.Start();
                SetDashboardLive(line == "sync 1");
                await RefreshAsync();
                return;
            }
            if (line == "hide")
            {
                if (_dashboardLive) SetDashboardLive(false);
                _dashboardOutput = null;
                _published = null;
                if (_demo || (_hidden && _output == null)) _timer.Stop();
                return;
            }
            if (line is "live 1" or "live 0")
            {
                SetDashboardLive(line == "live 1");
                return;
            }
            try { await DashboardCommandAsync(output, line, received); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                output.TryWrite("notice 2 Could not complete the request. Check Orbit UT on your PC.");
            }
        });
    }

    private void SetDashboardLive(bool active)
    {
        if (_dashboardLive == active) return;
        _dashboardLive = active;
        UpdatePoseSource();
        if (active && _published != null) PublishDashboard();
    }

    // Capture UI-owned state on the dispatcher. The pipe worker samples the
    // same thread-safe feed as desktop Live and OSC. It never touches XAML.
    private void UpdateDashboardFeed()
    {
        if (_dashboardOutput is not { } output) return;
        output.Live = _dashboardLive && !_closed && !_exiting && _published != null
            ? new(_revision, _published, _poses, LivePanel.FloorHeight, LivePanel.FloorTracker) : null;
    }

    private DashboardState ReadDashboard()
    {
        int reason = _busy || _transfer != null ? 1 :
            _hub || _last?.HubRunning == true ? 2 : _mapping ? 3 : _pairing != null ? 4 :
            _inDialog ? 5 : _last == null || _last.Warning != null || _last.Trackers.Count > 5 ? 6 : 0;
        return new DashboardState(_last, _demo, reason);
    }

    private void PublishDashboard()
    {
        if (_closed || _exiting || _dashboardOutput == null) return;
        var next = ReadDashboard();
        if (!next.SameTargets(_published))
            _revision = _revision == int.MaxValue ? 1 : _revision + 1;
        _published = next;
        UpdateDashboardFeed();
        _dashboardOutput.TryWrite(next.Encode(_revision, _prefs.HideSerial), _revision);
        PublishDashboardOsc(force: true);
    }

    private void PublishDashboardOsc(bool force = false)
    {
        if (_closed || _exiting || _dashboardOutput == null || _published == null) return;
        var saved = _prefs.OscTarget ?? OscDestination.Default;
        bool matches = OscPanel.Matches(saved);
        bool running = _output != null;
        int mask = _poses == null ? 0 : _sentMask;
        if (_demo)
        {
            // No settings or sockets are used by either dashboard demo.
            running = _simulatedOsc;
            if (_last != null)
                foreach (var t in _last.Trackers)
                    if (t.Connected && t.Tracking == true && (uint)t.DisplayIndex < 5)
                        mask |= 1 << t.DisplayIndex;
        }
        if (_dashboardOsc.Update(saved, matches, running, mask, _oscError != null, ReadDashboard().Lock != 0) || force)
            _dashboardOutput.TryWrite(_dashboardOsc.Encode());
    }

    private void DashboardOscCommand(int epoch, int requested, long received)
    {
        PublishDashboardOsc();
        if (!_dashboardLive && _published != null && Environment.TickCount64 - received <= 750 &&
            _dashboardOsc.Accepts(epoch, requested))
        {
            if (_demo) _simulatedOsc = requested == 1;
            else if (requested == 0) StopOsc();
            else
            {
                var target = _prefs.OscTarget ?? OscDestination.Default;
                StartOsc(target.Address, target.Port);
            }
        }
        PublishDashboardOsc(force: true);
    }

    private bool SetDashboardFloor(DashboardPipe output, int revision, int session, long received)
    {
        if (!_dashboardLive || output.Live is not { } source || revision != _revision ||
            source.Revision != revision || Environment.TickCount64 - received > 750 ||
            ReadDashboard() is not { Lock: 0 } state || !state.SameTargets(source.State)) return false;
        Span<Vector3> positions = stackalloc Vector3[5];
        int visible = source.SampleFloor(session, positions);
        return visible != 0 && LivePanel.TrySetFloor(positions, visible);
    }

    private async Task DashboardCommandAsync(DashboardPipe output, string line, long received)
    {
        var fields = line.Split(' ');
        if (fields.Length != 3 || fields[0] is not ("find" or "off" or "all" or "start" or "reset" or "osc" or "floor") ||
            !int.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out int revision) ||
            !int.TryParse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture, out int index)) return;
        string command = fields[0];
        if (command == "floor")
        {
            output.TryWrite(SetDashboardFloor(output, revision, index, received)
                ? $"notice 1 Floor set from Tracker {LivePanel.FloorTracker}."
                : "notice 2 Floor not set. Check tracking and try again.");
            return;
        }
        if (command == "osc")
        {
            DashboardOscCommand(revision, index, received);
            return;
        }
        var current = ReadDashboard();
        if (_dashboardLive || Environment.TickCount64 - received > 750 || revision != _revision ||
            !current.SameTargets(_published) || current.Lock != 0 || current.Data is not { } data ||
            !(command switch
            {
                "find" or "off" => index < data.Trackers.Count && current.CanControl(data.Trackers[index]),
                "all" => index == 0 && current.CanPowerOffAll,
                "start" => index == 0 && current.CanStart,
                "reset" => index == 0 && _demo,
                _ => false
            }))
        {
            PublishDashboard();
            output.TryWrite("notice 2 Tracker status changed. Check the selection and try again.");
            return;
        }

        if (_demo)
        {
            if (command == "reset") _simulated = null;
            if (command is "all" or "off")
            {
                _simulated = data with
                {
                    Trackers = data.Trackers.Select((t, i) => t.Connected && (command == "all" || i == index) ?
                        t with { Connected = false, Battery = null, Tracking = null, IsHost = null,
                            HasMap = null, MapState = null, MapStatus = null } : t).ToArray()
                };
            }
            await RefreshAsync();
            output.TryWrite(command switch
            {
                "find" => $"notice 1 Demo LED flash on {TrackerRow.NameFor(data.Trackers[index])}.",
                "reset" => "notice 1 Demo trackers restored.",
                _ => "notice 1 Power off simulated."
            });
            return;
        }

        if (command == "start")
        {
            await StartAsync(false);
            output.TryWrite(_last?.ServerRunning == true ? "notice 1 Tracker server running." :
                "notice 2 Could not start the server. Check Orbit UT on your PC.");
            return;
        }
        bool all = command == "all", find = command == "find";
        TrackerState[] targets = all ? data.Trackers.Where(t => t.Connected).ToArray() : [data.Trackers[index]];
        if (!find) output.TryWrite("notice 0 Powering off. Checking the connection...");
        // The native panel only sends off/all after confirmation for this
        // revision. RequestAsync still rechecks the live radio bindings.
        bool ok = await RequestAsync(find ? TrackerAction.Find : TrackerAction.PowerOff, targets, all,
            confirmedInDashboard: !find);
        output.TryWrite(find ? (ok ? "notice 1 Find signal sent. Look for the flashing LED." :
            "notice 2 Could not send the find signal. Check the connection.") :
            ok ? "notice 1 Disconnection confirmed." : "notice 2 Could not confirm power off. Check the tracker LEDs.");
    }
}
