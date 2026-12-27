using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Orbit.Core;
using Windows.Graphics;
using Windows.UI;
using WinRT.Interop;

namespace Orbit;

public sealed partial class MainWindow : Window
{
    private readonly ViveMonitor _monitor = new();
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _timer;
    private readonly TrackerRuntime _runtime = new();
    private readonly List<TrackerRow> _rows = [];
    private readonly Preferences _prefs;
    private readonly bool _demo;
    private readonly nint _hwnd;
    private TrackerSnapshot? _last;
    private ContentDialog? _question;
    private readonly SteamVrLifetime? _steamVrSession;
    private TrayIcon? _tray;
    private bool _reading, _busy, _closed, _inDialog, _hidden, _exiting, _hub, _mapping, _setupInstalled;

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hwnd);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint hwnd);

    public MainWindow(bool demo, bool steamVrStartup)
    {
        _demo = demo;
        _prefs = _demo ? new() : Preferences.Load();
        InitializeComponent();
        // Poll even when the XAML surface is occluded by SteamVR or a game.
        _timer = DispatcherQueue.CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(2);
        _timer.IsRepeating = true;
        _hwnd = WindowNative.GetWindowHandle(this);
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(DragArea);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Orbit.ico"));
        double scale = GetDpiForWindow(_hwnd) / 96.0;
        int Dip(int value) => (int)Math.Round(value * scale);
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        int width = Math.Min(Dip(896), area.Width);
        int height = Math.Min(Dip(632), area.Height - Dip(12));
        AppWindow.MoveAndResize(new RectInt32(area.X + (area.Width - width) / 2,
            area.Y + (area.Height - height) / 2, width, height));
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = Dip(680);
            presenter.PreferredMinimumHeight = Dip(420);
            presenter.IsAlwaysOnTop = _prefs.Pin;
        }
        if (_demo)
        {
            Title = DragArea.Title = "Orbit UT  ·  Demo";
            _prefs.Theme = 2;
        }

        Nav.SelectionChanged += OnNavigate;
        OscPanel.Restore(_prefs.OscTarget ?? OscDestination.Default);
        OscPanel.DestinationChanged += () => PublishDashboardOsc();
        OscPanel.StartRequested += StartOsc;
        OscPanel.StopRequested += StopOsc;
        LivePanel.FloorChanged += UpdatePoseSource;
        Nav.SelectedItem = TrackersTab;
        SettingsView.Saved += () =>
        {
            if (!_demo && !_prefs.Save()) SettingsView.ReportSaveFailed();
            ApplyPreferences();
        };
        ApplyPreferences();
        if (!_demo && steamVrStartup)
        {
            _steamVrSession = new SteamVrLifetime();
            _ = WatchSteamVrAsync(_steamVrSession, _dashboardStop.Token);
        }
        Root.ActualThemeChanged += (_, _) => ColorsChanged();
        Root.Loaded += async (_, _) =>
        {
            ColorsChanged();
            if (Nav.SettingsItem is NavigationViewItem settings) settings.Content = "Settings";
            StartDashboard();
            if (!_demo && _prefs.StartServer) await StartAsync(true);
            else await RefreshAsync();
            if (!_demo && !_closed) _timer.Start();
            if (_demo && Environment.GetCommandLineArgs().Contains("--map")) Nav.SelectedItem = MapTab;
            if (_demo && Environment.GetCommandLineArgs().Contains("--live")) Nav.SelectedItem = LiveTab;
            if (_demo && Environment.GetCommandLineArgs().Contains("--osc")) Nav.SelectedItem = OscTab;
        };
        _timer.Tick += async (_, _) =>
        {
            if (!_closed && LivePanel.Visibility == Visibility.Visible) UpdateMapActivity();
            await RefreshAsync();
        };
        Activated += async (_, args) =>
        {
            if (!_closed) UpdateMapActivity();
            if (!_closed && !_hidden && args.WindowActivationState != WindowActivationState.Deactivated &&
                SettingsView.Visibility == Visibility.Visible)
                SettingsView.RefreshStartup();
            if (!_hidden && _last != null && args.WindowActivationState != WindowActivationState.Deactivated)
                await RefreshAsync();
        };
        AppWindow.Changed += (_, args) =>
        {
            if (!_closed && (args.DidVisibilityChange || args.DidPresenterChange || args.DidSizeChange))
                UpdateMapActivity();
        };
        AppWindow.Closing += OnClosing;
        Closed += (_, _) =>
        {
            _closed = true;
            _dashboardStop.Cancel();
            _output?.Dispose();
            _output = null;
            _transfer?.Cancel();
            StopMapActivity();
            _timer.Stop();
            _pairTimer?.Stop();
            _tray?.Dispose();
            _runtime.Dispose();
        };
    }

    private void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_exiting || _demo) return;
        if (_transfer != null)
        {
            args.Cancel = true;
            _transfer.Cancel();
            return;
        }
        args.Cancel = true;
        if (_inDialog || _busy) return;
        DispatcherQueue.TryEnqueue(async () =>
        {
            if (_closed || _busy || _inDialog || _hidden) return;
            if (_prefs.TrayOnClose)
            {
                if (_pairing != null) await StopPairingAsync();
                if (_closed) return;
                _tray ??= new TrayIcon(_hwnd, () => DispatcherQueue.TryEnqueue(ShowMain),
                    () => DispatcherQueue.TryEnqueue(async () =>
                    {
                        if (_closed || _exiting) return;
                        ShowMain();
                        await ExitAsync();
                    }));
                _tray.PowerOffOnExit = _prefs.PowerOffOnExit;
                if (!_tray.Show(TrayTip))
                {
                    Notify("Couldn't minimize to the system tray. Orbit UT is still running.");
                    return;
                }
                _hidden = true;
                StopMapActivity();
                if (_output == null && _dashboardOutput == null) _timer.Stop();
                AppWindow.Hide();
                return;
            }
            await ExitAsync();
        });
    }

    private async void OnExit(object sender, RoutedEventArgs e) => await ExitAsync();

    private async Task WatchSteamVrAsync(SteamVrLifetime session, CancellationToken stop)
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                bool? running = await Task.Run(session.Probe, stop);
                if (_closed || _exiting || stop.IsCancellationRequested) return;
                if (session.HasStopped(running, Environment.TickCount64) &&
                    !_busy && _transfer == null && !SettingsView.ChangingStartup)
                {
                    // A device detail or pending confirmation must not trap a tray session.
                    // Leave native file pickers and any ongoing work alone.
                    if (_question != null) _question.Hide();
                    else if (!_inDialog && await ExitAsync(automatic: true)) return;
                }
                await Task.Delay(1000, stop);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    // False means that a temporary blocker delayed the exit. Do not repeat a
    // power request after the user dismissed the shutdown warning.
    private async Task<bool> ExitAsync(bool automatic = false)
    {
        if (_closed || _exiting || _inDialog || _busy) return false;
        if (SettingsView.ChangingStartup)
        {
            Notify("Wait for the SteamVR startup change to finish before exiting.");
            return false;
        }
        if (_pairing != null) await StopPairingAsync();
        if (_closed || _exiting || _busy || _inDialog || SettingsView.ChangingStartup) return false;
        // The UI's cached map state can be stale while hidden in the tray.
        if (!_demo && TrackerRuntime.MapSetupRunning)
        {
            if (!automatic) Notify("Close HTC map setup before exiting Orbit UT.");
            return false;
        }
        if (!_demo && _prefs.PowerOffOnExit)
        {
            _busy = true;
            SetButtons();
            ExitButton.Content = "Exiting…";
            string? problem;
            try
            {
                problem = await Task.Run(() => TrackerShutdown.PowerOff(_monitor, () => TrackerRuntime.HubRunning));
            }
            catch (Exception)
            {
                problem = "Couldn't confirm that all trackers powered off. Check their LEDs.";
            }
            if (_closed) return true;
            if (problem != null && automatic) ShowMain();
            if (problem != null && !await AskAsync("Exit anyway?", problem, "Exit Orbit UT", true))
            {
                _steamVrSession?.DismissExit();
                _busy = false;
                ExitButton.Content = "Exit Orbit UT";
                SetButtons();
                return true;
            }
        }
        _exiting = true;
        Close();
        return true;
    }

    internal void ShowMain()
    {
        if (_closed) return;
        _hidden = false;
        _tray?.Hide();
        AppWindow.Show();
        UpdateMapActivity();
        if (AppWindow.Presenter is OverlappedPresenter p && p.State == OverlappedPresenterState.Minimized)
            p.Restore();
        Activate();
        SetForegroundWindow(_hwnd);
        if (!_demo) _timer.Start();
        _ = RefreshAsync();
    }

    private void ApplyPreferences()
    {
        ExitHint.Text = _demo ? "Demo mode. No device commands are sent." : _prefs.PowerOffOnExit
            ? "Exiting powers off connected trackers." : "Exiting leaves connected trackers on.";
        ToolTipService.SetToolTip(ExitButton, _prefs.PowerOffOnExit && !_demo
            ? "Power off connected trackers and exit Orbit UT" : "Exit Orbit UT");
        Root.RequestedTheme = (ElementTheme)_prefs.Theme;
        SystemBackdrop = _prefs.Acrylic ? new DesktopAcrylicBackdrop() : null;
        if (AppWindow.Presenter is OverlappedPresenter presenter) presenter.IsAlwaysOnTop = _prefs.Pin;
        ColorsChanged();
    }

    private void ColorsChanged()
    {
        bool dark = Root.ActualTheme == ElementTheme.Dark;
        bool highContrast = new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast;
        var system = new Windows.UI.ViewManagement.UISettings();
        Color background = highContrast ? system.GetColorValue(Windows.UI.ViewManagement.UIColorType.Background) :
            dark ? Color.FromArgb(255,32,32,32) : Color.FromArgb(255,243,243,243);
        Color foreground = highContrast ? system.GetColorValue(Windows.UI.ViewManagement.UIColorType.Foreground) :
            dark ? Microsoft.UI.Colors.White : Microsoft.UI.Colors.Black;
        Root.Background = _prefs.Acrylic && !highContrast
            ? AcrylicTint(dark) : new SolidColorBrush(background);
        var bar = AppWindow.TitleBar;
        bar.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
        bar.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
        bar.ButtonForegroundColor = bar.ButtonHoverForegroundColor = bar.ButtonPressedForegroundColor = foreground;
        bar.ButtonInactiveForegroundColor = highContrast ? foreground :
            dark ? Color.FromArgb(255,184,184,184) : Color.FromArgb(255,96,96,96);
        bar.ButtonHoverBackgroundColor = highContrast ? background :
            dark ? Color.FromArgb(28,255,255,255) : Color.FromArgb(19,0,0,0);
        bar.ButtonPressedBackgroundColor = highContrast ? background :
            dark ? Color.FromArgb(42,255,255,255) : Color.FromArgb(32,0,0,0);
        if (_last != null) Paint(_last);
    }

    // A translucent wash over desktop acrylic. Only the window surface is
    // tinted. Cards, text and controls retain their WinUI theme resources.
    private static LinearGradientBrush AcrylicTint(bool dark)
    {
        var wash = new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0.03, 0.14),
            EndPoint = new Windows.Foundation.Point(0.93, 0.92)
        };
        void Add(double offset, Color color) => wash.GradientStops.Add(
            new GradientStop { Offset = offset, Color = color });
        if (dark)
        {
            Add(0, Color.FromArgb(76, 25, 65, 124));
            Add(.38, Color.FromArgb(52, 25, 39, 67));
            Add(.70, Color.FromArgb(50, 78, 56, 123));
            Add(1, Color.FromArgb(62, 31, 52, 96));
        }
        else
        {
            Add(0, Color.FromArgb(76, 217, 234, 255));
            Add(.48, Color.FromArgb(62, 250, 251, 255));
            Add(1, Color.FromArgb(60, 235, 229, 255));
        }
        return wash;
    }

    internal static Style Indicator(bool? state) => (Style)Application.Current.Resources[
        state switch { true => "StatusActive", false => "StatusPending", null => "StatusOffline" }];

    private async Task RefreshAsync()
    {
        if (_closed || _reading) return;
        _reading = true;
        try
        {
            var (next, hub, mapping, installed) = _demo ? (_simulated ?? Demo.Snapshot, false, false, false) :
                await Task.Run(() => (_monitor.Read(), TrackerRuntime.HubRunning,
                    TrackerRuntime.MapSetupRunning, TrackerRuntime.MapSetupInstalled));
            if (_closed) return;
            bool changed = _hub != hub || _mapping != mapping || _setupInstalled != installed;
            if (_pairing != null && !_busy)
            {
                if (!_hub && !hub && !mapping && _pairing.IsComplete(next))
                {
                    Paired(next);
                    ResetPairing();
                    changed = true;
                }
                else if (hub || mapping || next.HubRunning || !next.ServerRunning || next.DongleConnected == false)
                    await StopPairingAsync("Pairing stopped because the connection changed.");
                if (_closed) return;
            }
            if (mapping && !_mapping) LivePanel.ClearFloor();
            _mapping = mapping;
            _setupInstalled = installed;
            _hub = hub;
            _lastStatusRead = Environment.TickCount64;
            if (changed || _last == null || _last with { Trackers = next.Trackers } != next ||
                !_last.Trackers.SequenceEqual(next.Trackers))
                Paint(next);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!_closed)
            {
                _last = null;
                ActionButton.IsEnabled = false;
                Cards.Children.Clear();
                _rows.Clear();
                Count.Text = "—";
                ServerState.Text = DongleState.Text = "Unknown";
                ServerLight.Style = DongleLight.Style = Indicator(null);
                Warning.Text = "Couldn't read the device status. Orbit UT will try again automatically.";
                Warning.Visibility = Visibility.Visible;
                MasterStatus.Text = "Unknown";
                MapList.Children.Clear();
                PairState.Text = "Waiting for tracker status.";
                SetButtons();
            }
        }
        finally
        {
            _reading = false;
            if (!_closed) UpdatePoseSource();
            PublishDashboard();
        }
    }

    private void Paint(TrackerSnapshot data)
    {
        _last = data;
        int online = data.Trackers.Count(d => d.Connected);
        Count.Text = data.ServerRunning ? $"{online} of {data.Trackers.Count} connected" : $"{data.Trackers.Count} paired";
        ServerState.Text = !data.ServerRunning ? "Stopped" :
            _hub || data.HubRunning ? "Hub detected" : _runtime.OwnsServer || _demo ? "Standalone" : "External server";
        ServerLight.Style = Indicator(data.ServerRunning ? true : null);
        DongleState.Text = data.DongleConnected switch { true => "Connected", false => "Disconnected", null => "Unknown" };
        DongleLight.Style = Indicator(data.DongleConnected);
        while (_rows.Count > data.Trackers.Count)
        {
            var item = _rows[^1];
            _rows.RemoveAt(_rows.Count - 1);
            item.Selected -= ShowDetails;
            item.FindRequested -= FindDevice;
            item.PowerOffRequested -= PowerOffDevice;
            Cards.Children.Remove(item);
        }
        for (int i = 0; i < data.Trackers.Count; i++)
        {
            if (_rows.Count == i)
            {
                var item = new TrackerRow();
                item.Selected += ShowDetails;
                item.FindRequested += FindDevice;
                item.PowerOffRequested += PowerOffDevice;
                _rows.Add(item);
                Cards.Children.Add(item);
            }
            _rows[i].Render(data.Trackers[i], _prefs, data.ServerRunning);
        }
        Empty.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        string? note = data.Warning;
        if (_hub || data.HubRunning)
            note = "VIVE Hub is running. For standalone mode, close VIVE Hub and start the server in Orbit UT.";
        else if (note == null && data.DongleConnected == false) note = "Check the dongle’s USB connection.";
        else if (note == null && online == 0 && data.Trackers.Any(t => t.Searching))
            note = "Waiting for a wireless signal. If a tracker is already on, turn it off for a moment and turn it back on.";
        else if (note == null && !_demo && data.Trackers.Any(t => t.Connected && !TrackerActions.CanControl(data, t)))
            note = "Waiting for a verified wireless address. Controls stay disabled until the tracker is identified.";
        else if (note == null && data.ServerRunning && !_runtime.OwnsServer && !_demo)
            note = "Another app started this server. Keep that app open to stay connected.";
        else if (note == null && online > 0 && data.Trackers.All(t => t.Tracking != true))
            note = "Connected. Waiting for the tracker server to report a valid pose.";
        if (_mapping) note = "HTC map setup is open. Keep Orbit UT running. Device controls resume when you close setup.";
        Warning.Text = note ?? "";
        Warning.Visibility = string.IsNullOrEmpty(note) ? Visibility.Collapsed : Visibility.Visible;
        PaintMap(data);
        SetButtons();
    }

    private void SetButtons()
    {
        bool running = _last?.ServerRunning == true;
        bool enabled = !_demo && !_busy && !_mapping && _pairing == null && _last != null && !_hub && !_last.HubRunning;
        ActionButton.Content = running ? "Power off all" : _busy ? "Starting…" : "Start server";
        ActionButton.IsEnabled = enabled && (!running || TrackerActions.CanPowerOffAll(_last));
        ExitButton.IsEnabled = !_busy && !_mapping;
        PaintSetup();
        Nav.IsEnabled = !_busy || _transfer != null;
        TrackersTab.IsEnabled = LiveTab.IsEnabled = OscTab.IsEnabled = PairingTab.IsEnabled = _transfer == null;
        if (Nav.SettingsItem is NavigationViewItem settingsTab) settingsTab.IsEnabled = _transfer == null;
        PaintPairing();
        foreach (var row in _rows)
            row.SetActionsEnabled(enabled && row.Device != null && TrackerActions.CanControl(_last, row.Device));
        PublishDashboard();
    }

    private void Notify(string message, InfoBarSeverity severity = InfoBarSeverity.Warning)
    {
        Banner.Message = message;
        Banner.Severity = severity;
        Banner.IsOpen = true;
    }

    private async Task StartAsync(bool initial)
    {
        if (_busy || _demo || _closed) return;
        _busy = true;
        Banner.IsOpen = false;
        SetButtons();
        try
        {
            var error = await Task.Run(() => initial && TrackerRuntime.HubRunning ? null : _runtime.Start());
            if (error != null && !_closed) Notify(error);
        }
        catch (Exception) { if (!_closed) Notify("Couldn't check whether the tracker server started."); }
        finally
        {
            _busy = false;
            if (!_closed) SetButtons();
        }
        await RefreshAsync();
    }

    private async void OnAction(object sender, RoutedEventArgs e)
    {
        if (_busy || _demo || _closed || _last == null) return;
        if (!_last.ServerRunning) { await StartAsync(false); return; }
        if (!TrackerActions.CanPowerOffAll(_last)) return;
        await RequestAsync(TrackerAction.PowerOff, _last.Trackers.Where(t => t.Connected).ToArray(), true);
    }

    private async void FindDevice(TrackerState device) =>
        await RequestAsync(TrackerAction.Find, [device], false);

    private async void PowerOffDevice(TrackerState device) =>
        await RequestAsync(TrackerAction.PowerOff, [device], false);

    private async Task<bool> RequestAsync(TrackerAction action, TrackerState[] targets, bool all,
        bool confirmedInDashboard = false)
    {
        if (_demo || _closed || _busy || _mapping || _pairing != null || _inDialog || _last == null || _hub || targets.Length == 0) return false;
        var shown = _last;
        if (!targets.All(t => TrackerActions.CanControl(shown, t))) return false;
        var names = targets.Select(t => TrackerRow.NameFor(t)).ToArray();
        if (action == TrackerAction.PowerOff && !confirmedInDashboard)
        {
            string title = all ? "Power off all trackers?" : "Power off this tracker?";
            string caption = all ? "Power off all" : "Power off";
            string devices = string.Join("\n", names.Select(name => $"•  {name}"));
            if (!await AskAsync(title, $"Tracking will stop for the following devices.\n\n{devices}\n\nTurn them back on with their power buttons.", caption, true))
                return false;
        }
        if (_closed || _busy) return false;
        bool completed = false;
        _busy = true;
        Banner.IsOpen = false;
        SetButtons();
        try
        {
            await Task.Run(() =>
            {
                if (all)
                {
                    var current = _monitor.Read();
                    if (current.Trackers.Count(t => t.Connected) != targets.Length ||
                        !targets.All(t => TrackerActions.CanControl(current, t)))
                        throw new InvalidOperationException("The list of connected trackers changed. Check it and try again.");
                }
                TrackerActions.Send(_monitor, shown, targets, action, () => TrackerRuntime.DeviceBusy);
            });
            if (_closed) return false;
            if (action == TrackerAction.Find)
            {
                completed = true;
                Notify($"Find signal sent to {names[0]}. Look for the flashing LED.", InfoBarSeverity.Informational);
                await Task.Delay(1100);
            }
            else
            {
                Notify("Power off requested. Checking the connection…", InfoBarSeverity.Informational);
                var pending = targets.Select(t => t.Serial).ToHashSet(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < 12 && !_closed && pending.Count > 0; i++)
                {
                    await Task.Delay(500);
                    var status = await Task.Run(_monitor.Read);
                    if (status.ServerRunning && status.Warning == null && status.DongleConnected == true &&
                        status.DongleSerial == shown.DongleSerial)
                        foreach (var t in status.Trackers)
                            if (!t.Connected && t.RadioConnected != true) pending.Remove(t.Serial);
                }
                if (!_closed)
                {
                    completed = pending.Count == 0;
                    if (pending.Count == 0) Notify(targets.Length == 1 ? $"{names[0]} disconnected." :
                        $"{targets.Length} trackers disconnected.", InfoBarSeverity.Success);
                    else Notify($"Could not confirm disconnection for {pending.Count} of {targets.Length}. Check the LEDs.");
                }
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or InvalidOperationException)
        {
            if (!_closed) Notify(ex.Message);
        }
        catch (Exception)
        {
            if (!_closed) Notify("Could not complete the request. Check the dongle and tracker connections.");
        }
        finally
        {
            _busy = false;
            if (!_closed) SetButtons();
        }
        await RefreshAsync();
        return completed;
    }

    private async Task<bool> AskAsync(string title, object content, string? accept, bool safeDefault = false)
    {
        if (_inDialog || _closed) return false;
        _inDialog = true;
        PublishDashboard();
        try
        {
            _question = new ContentDialog
            {
                Title = title,
                XamlRoot = Root.XamlRoot,
                RequestedTheme = Root.RequestedTheme,
                Content = content,
                PrimaryButtonText = accept ?? "",
                CloseButtonText = accept == null ? "Close" : "Cancel",
                DefaultButton = safeDefault || accept == null ? ContentDialogButton.Close : ContentDialogButton.Primary
            };
            return await _question.ShowAsync() == ContentDialogResult.Primary;
        }
        catch (COMException)
        {
            if (!_closed) Notify("Couldn't open the dialog. Please try again.");
            return false;
        }
        finally { _question = null; _inDialog = false; PublishDashboard(); }
    }

    private static TextBlock Hint(string value) => new()
    {
        Text = value, TextWrapping = TextWrapping.Wrap, FontSize = 13,
        IsTextSelectionEnabled = true
    };

    private async void ShowDetails(TrackerState device)
    {
        if (_inDialog || _busy || string.IsNullOrWhiteSpace(device.Serial)) return;
        var details = new StackPanel { Spacing = 12, MinWidth = 244 };
        string wireless = device.RadioConnected == true ? "Linked" : device.Searching ? "Searching" :
            device.RadioConnected == false ? "No signal" : "Unknown";
        details.Children.Add(Hint($"Serial number    {device.Serial}"));
        details.Children.Add(Hint($"Wireless link    {wireless}"));
        details.Children.Add(Hint($"Tracker server    {(device.Connected ? "Connected" : "No data")}"));
        details.Children.Add(Hint($"Tracking    {device.Tracking switch { true => "Active", false => "No valid pose", null => "Unknown" }}"));
        details.Children.Add(Hint($"Firmware    {device.Firmware ?? "Unknown"}"));
        details.Children.Add(Hint($"Map    {device.MapLabel}"));
        details.Children.Add(Hint($"Role    {device.IsHost switch { true => "Master", false => "Follower", null => "Unknown" }}"));
        details.Children.Add(Hint($"Map status    {device.MapStatus?.ToString() ?? "—"}      Sync state    {device.MapState?.ToString() ?? "—"}"));
        await AskAsync(TrackerRow.NameFor(device), details, null);
    }
}
