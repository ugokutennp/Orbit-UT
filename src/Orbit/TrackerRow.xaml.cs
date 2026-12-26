using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Orbit;

public sealed partial class TrackerRow : UserControl
{
    internal Orbit.Core.TrackerState? Device { get; private set; }
    internal event Action<Orbit.Core.TrackerState>? Selected;
    internal event Action<Orbit.Core.TrackerState>? FindRequested;
    internal event Action<Orbit.Core.TrackerState>? PowerOffRequested;
    public TrackerRow()
    {
        InitializeComponent();
        SizeChanged += (_, args) =>
        {
            FindText.Visibility = OffText.Visibility =
                args.NewSize.Width < 580 ? Visibility.Collapsed : Visibility.Visible;
            Thumbnail.Visibility = args.NewSize.Width < 480 ? Visibility.Collapsed : Visibility.Visible;
        };
    }

    internal static string NameFor(Orbit.Core.TrackerState device) => $"Tracker {device.DisplayIndex + 1}";

    internal static string SerialFor(Orbit.Core.TrackerState device, bool hidden) =>
        hidden || device.Serial.Length < 4 ? "" : device.Serial[^4..];

    internal void SetActionsEnabled(bool enabled)
    {
        FindButton.IsEnabled = PowerOffButton.IsEnabled = enabled;
    }

    internal void Render(Orbit.Core.TrackerState device, Preferences prefs, bool running)
    {
        Device = device;
        Thumbnail.Render(device);
        DeviceName.Text = NameFor(device);
        MasterLabel.Visibility = device.IsHost == true ? Visibility.Visible : Visibility.Collapsed;
        string status = !running ? "Paired" :
            device.Connected ? device.Tracking is true ? "Tracking" :
            device.Tracking is false ? "Connected · No pose" : "Connected" :
            device.RadioConnected == true ? "Linked · Waiting for data" :
            device.Searching ? "Searching" : "Offline";
        if (device.Connected && device.MapLabel is "Synced" or "Syncing" or "No map")
            status += " · " + device.MapLabel;
        DeviceStatus.Text = status;
        string serial = SerialFor(device, prefs.HideSerial);
        SerialSuffix.Text = serial == "" ? "" : $"…{serial}";
        SerialSuffix.Visibility = serial == "" ? Visibility.Collapsed : Visibility.Visible;
        StatusLight.Style = MainWindow.Indicator(device.Connected ? device.Tracking != false :
            device.RadioConnected == true ? false : null);
        int? charge = device.Connected ? device.Battery : null;
        Battery.Text = (device.Connected && device.Charging ? "Charging " : "") +
            (charge.HasValue ? $"{charge}%" : "—");
        Level.Visibility = charge.HasValue ? Visibility.Visible : Visibility.Collapsed;
        // The paused-state animation retains its original color across theme changes.
        Level.Style = charge <= 20 && !device.Charging
            ? (Style)Application.Current.Resources["LowBattery"] : null;
        Level.Value = charge ?? 0;
        string role = device.IsHost == true ? ", Master" : "";
        string identity = serial == "" ? "" : $", serial ending in {serial}";
        AutomationProperties.SetName(Card, $"{DeviceName.Text}{identity}{role}, {DeviceStatus.Text}, {Battery.Text}. View details");
        AutomationProperties.SetName(FindButton, $"Find {DeviceName.Text}");
        AutomationProperties.SetName(PowerOffButton, $"Power off {DeviceName.Text}");
    }

    private void CardClick(object sender, RoutedEventArgs e)
    {
        if (Device != null) Selected?.Invoke(Device);
    }

    private void FindClick(object sender, RoutedEventArgs e)
    {
        if (Device != null && FindButton.IsEnabled) FindRequested?.Invoke(Device);
    }

    private void PowerOffClick(object sender, RoutedEventArgs e)
    {
        if (Device != null && PowerOffButton.IsEnabled) PowerOffRequested?.Invoke(Device);
    }
}
