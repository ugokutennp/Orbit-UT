using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Orbit.Core;

namespace Orbit;

public sealed partial class MainWindow
{
    private PairingSession? _pairing;
    private DispatcherQueueTimer? _pairTimer;
    private long _pairDeadline;
    private string? _justPaired;
    private readonly List<PairingTile> _tiles = [];
    private IReadOnlyList<PairingSlot>? _previousSlots;
    private int _slotColumns;
    private bool _lastSerialHidden;
    private string? _lastHighlight;
    private bool _lastRunning;

    private async void OnNavigate(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        var selected = args.SelectedItem as NavigationViewItem;
        bool pair = selected == PairingTab;
        if (!pair && _pairing != null) await StopPairingAsync();
        if (!pair) _justPaired = null;
        if (_closed) return;
        bool dashboard = selected == TrackersTab;
        Dashboard.Visibility = Commands.Visibility = dashboard ? Visibility.Visible : Visibility.Collapsed;
        PairPanel.Visibility = pair ? Visibility.Visible : Visibility.Collapsed;
        LivePanel.Visibility = selected == LiveTab ? Visibility.Visible : Visibility.Collapsed;
        OscPanel.Visibility = selected == OscTab ? Visibility.Visible : Visibility.Collapsed;
        Pages.MaxWidth = selected == LiveTab ? double.PositiveInfinity : 924;
        MapPanel.Visibility = selected == MapTab ? Visibility.Visible : Visibility.Collapsed;
        UpdateMapActivity();
        SettingsView.Visibility = args.IsSettingsSelected ? Visibility.Visible : Visibility.Collapsed;
        if (args.IsSettingsSelected) SettingsView.LoadSettings(_prefs, _demo, _hub || _last?.HubRunning == true);
        if (pair) PaintPairing();
    }

    private void OnSlotGridSizeChanged(object sender, SizeChangedEventArgs args) => LayoutSlots();

    private void LayoutSlots(bool rebuild = false)
    {
        int columns = SlotGrid.ActualWidth switch { <= 0 => 5, < 335 => 2, < 515 => 3, _ => 5 };
        if (!rebuild && _slotColumns == columns) return;
        _slotColumns = columns;
        SlotGrid.ColumnDefinitions.Clear();
        SlotGrid.RowDefinitions.Clear();
        for (int i = 0; i < columns; i++) SlotGrid.ColumnDefinitions.Add(new ColumnDefinition());
        for (int i = 0; i < _tiles.Count; i++)
        {
            if (i % columns == 0) SlotGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetColumn(_tiles[i], i % columns);
            Grid.SetRow(_tiles[i], i / columns);
        }
    }

    private void PaintSlots(TrackerSnapshot? data)
    {
        var slots = data == null ? Array.Empty<PairingSlot>() : PairingSlot.Describe(data, _pairing?.TargetSlot);
        int paired = data?.Trackers.Count ?? 0;
        int connected = data?.Trackers.Count(t => t.Connected) ?? 0;
        int free = slots.Count(slot => slot.Kind == PairingSlotKind.Empty);
        DeviceCount.Text = data == null ? "Checking trackers…" : $"{paired} paired   ·   {connected} connected";
        SlotsLabel.Text = slots.Count != 5 || slots.Any(slot => slot.Index == null || slot.Kind == PairingSlotKind.Unknown)
            ? "Checking slots" : free == 1 ? "1 slot available" : $"{free} slots available";
        bool running = data?.ServerRunning == true;
        if (_previousSlots != null && slots.SequenceEqual(_previousSlots) &&
            _lastSerialHidden == _prefs.HideSerial && _lastHighlight == _justPaired && _lastRunning == running) return;
        _previousSlots = slots;
        _lastSerialHidden = _prefs.HideSerial;
        _lastHighlight = _justPaired;
        _lastRunning = running;
        bool rebuild = _tiles.Count != slots.Count;
        while (_tiles.Count > slots.Count)
        {
            var tile = _tiles[^1];
            tile.Selected -= ShowDetails;
            SlotGrid.Children.Remove(tile);
            _tiles.RemoveAt(_tiles.Count - 1);
        }
        for (int i = 0; i < slots.Count; i++)
        {
            if (_tiles.Count == i)
            {
                var tile = new PairingTile();
                tile.Selected += ShowDetails;
                _tiles.Add(tile);
                SlotGrid.Children.Add(tile);
            }
            var slot = slots[i];
            _tiles[i].Render(slot, _prefs.HideSerial, running,
                _justPaired != null && slot.Device?.Serial == _justPaired);
        }
        LayoutSlots(rebuild);
    }

    private void Paired(TrackerSnapshot snapshot)
    {
        var device = snapshot.Trackers.FirstOrDefault(t => t.Slot == _pairing?.TargetSlot);
        _justPaired = device?.Serial;
        string label = device == null ? "A new tracker" : TrackerRow.NameFor(device);
        Notify($"{label} is paired and connected.", InfoBarSeverity.Success);
    }

    private void PaintPairing()
    {
        var data = _last;
        bool looking = _pairing != null;
        bool ready = data != null && PairingSession.CanStart(data);
        bool hub = _hub || data?.HubRunning == true;
        PairButton.Content = looking ? "Cancel pairing" : "Start pairing";
        PairButton.IsEnabled = !_demo && !_busy && (looking || (!_mapping && !hub && ready));
        PairProgress.Visibility = looking ? Visibility.Visible : Visibility.Collapsed;
        PairProgress.IsIndeterminate = looking;
        PaintSlots(data);
        if (looking)
        {
            long left = Math.Max(0, (_pairDeadline - Environment.TickCount64 + 999) / 1000);
            PairState.Text = $"Pairing in slot {_pairing!.TargetSlot + 1}…  {left} s remaining";
        }
        else PairState.Text = _demo ? "Pairing is unavailable in demo mode."
            : _mapping ? "Close HTC map setup before pairing a tracker."
            : hub ? "Close VIVE Hub to pair with Orbit UT."
            : data == null ? "Checking the dongle…"
            : !data.ServerRunning ? "Start the server on the Trackers page first."
            : data.DongleConnected != true ? "Connect one VIVE Wireless Dongle."
            : data.PairingMask > 0 ? "The dongle is already in pairing mode."
            : data.FreeSlotMask == 0 ? "All slots are in use. Orbit UT won't replace an existing pairing."
            : !ready ? "Waiting for the server to confirm a free slot."
            : "Ready to pair one tracker.";
    }

    private async void OnPair(object sender, RoutedEventArgs e)
    {
        if (_busy || _demo || _closed || _inDialog) return;
        if (_pairing != null) { await StopPairingAsync(); return; }
        if (_hub || _mapping || _last == null || !PairingSession.CanStart(_last)) return;
        _busy = true;
        _justPaired = null;
        Banner.IsOpen = false;
        SetButtons();
        try
        {
            _pairing = await Task.Run(() => PairingSession.Start(_monitor, () => TrackerRuntime.DeviceBusy));
            _pairDeadline = Environment.TickCount64 + 60000;
            if (_pairTimer == null)
            {
                _pairTimer = DispatcherQueue.CreateTimer();
                _pairTimer.Interval = TimeSpan.FromSeconds(1);
                _pairTimer.Tick += async (_, _) =>
                {
                    if (_pairing == null || _busy || _closed) return;
                    if (Environment.TickCount64 >= _pairDeadline)
                        await StopPairingAsync("Pairing timed out. Check the tracker list before trying again.");
                    else PaintPairing();
                };
            }
            _pairTimer.Start();
        }
        catch (Exception ex)
        {
            Notify(ex is InvalidOperationException or InvalidDataException or IOException ? ex.Message :
                "Could not start pairing. Check the dongle and try again.");
        }
        finally { _busy = false; SetButtons(); }
        await RefreshAsync();
    }

    private async Task StopPairingAsync(string? warning = null)
    {
        var session = _pairing;
        if (session == null || _busy) return;
        _busy = true;
        _pairTimer?.Stop();
        SetButtons();
        try
        {
            var complete = await Task.Run(() =>
            {
                try
                {
                    var snapshot = _monitor.Read();
                    return !TrackerRuntime.DeviceBusy && session.IsComplete(snapshot) ? snapshot : null;
                }
                finally { session.Stop(); }
            });
            if (complete != null) Paired(complete);
            else if (warning != null) Notify(warning);
            else Notify("Search ended. Existing pairings are unchanged.", InfoBarSeverity.Informational);
        }
        catch (Exception)
        {
            Notify("Couldn't confirm the end of pairing. Check the dongle before trying again.");
        }
        finally
        {
            ResetPairing();
            _busy = false;
            if (!_closed) SetButtons();
        }
    }

    private void ResetPairing()
    {
        _pairTimer?.Stop();
        _pairing = null;
    }

    private void PaintMap(TrackerSnapshot data)
    {
        var master = data.Trackers.FirstOrDefault(t => t.Connected && t.IsHost == true);
        MasterStatus.Text = master == null ? "Master unknown" : $"Master  ·  {TrackerRow.NameFor(master)}";
        MapList.Children.Clear();
        if (data.Trackers.Count == 0)
            MapList.Children.Add(Hint("Pair a tracker to see its map status."));
        foreach (var device in data.Trackers)
        {
            var row = new Grid { ColumnSpacing = 10 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse
            {
                Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center,
                Style = Indicator(!device.Connected ? null : device.MapLabel is "Ready" or "Synced")
            });
            var name = new TextBlock
            {
                Text = TrackerRow.NameFor(device) + (device.IsHost == true ? "   ·   Master" : ""),
                TextWrapping = TextWrapping.Wrap
            };
            Grid.SetColumn(name, 1);
            row.Children.Add(name);
            var status = new TextBlock { Text = device.MapLabel };
            Grid.SetColumn(status, 2);
            row.Children.Add(status);
            MapList.Children.Add(new Border { Style = (Style)Application.Current.Resources["OrbitCard"], Child = row });
        }
    }

    private void PaintSetup()
    {
        string? blocked = _demo ? "Map setup is unavailable in demo mode." :
            MapSetupPolicy.BlockReason(_last, _hub, _mapping, _pairing != null, _setupInstalled);
        SetupButton.IsEnabled = !_busy && blocked == null;
        ScanButton.IsEnabled = !_demo && !_busy && !_mapping && _pairing == null;
        SourceMenu.IsEnabled = !_busy;
        FreshButton.IsEnabled = ScanButton.IsEnabled && !_hub && _last?.HubRunning != true;
        SetupButton.Content = _mapping ? "Setup open" : "Open setup";
        SetupHint.Text = blocked ?? "Opens HTC’s setup window without VIVE Hub. Creating a map can replace the current one.";
    }

    private async void OnMapSetup(object sender, RoutedEventArgs e)
    {
        if (_demo || _closed || _busy || _inDialog || !SetupButton.IsEnabled) return;
        if (!await AskAsync("Open tracking map setup?",
            "HTC’s setup window will open and a tracker LED may flash. Tracking may pause.\n\n" +
            "Pressing the flashing tracker’s power button can replace your current map. To keep it, close setup before pressing the button.\n\n" +
            "Leave Orbit UT running until you close HTC setup.", "Open setup", true)) return;
        if (_closed || _busy || _pairing != null) return;
        _busy = true;
        Banner.IsOpen = false;
        SetButtons();
        try
        {
            var problem = await Task.Run(() => TrackerRuntime.OpenMapSetup(_monitor));
            if (_closed) return;
            if (problem != null) Notify(problem);
            else
            {
                _mapping = true;
                LivePanel.ClearFloor();
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!_closed) Notify("Couldn't open HTC setup. Check the Ultimate Tracker installation and permissions.");
        }
        finally
        {
            _busy = false;
            if (!_closed) SetButtons();
        }
        await RefreshAsync();
    }
}
