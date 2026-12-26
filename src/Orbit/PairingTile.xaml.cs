using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Orbit.Core;

namespace Orbit;

public sealed partial class PairingTile : UserControl
{
    private TrackerState? _tracker;
    internal event Action<TrackerState>? Selected;

    public PairingTile() => InitializeComponent();

    internal void Render(PairingSlot slot, bool hideSerial, bool running, bool added)
    {
        var t = _tracker = slot.Device;
        bool searching = slot.Kind == PairingSlotKind.Searching;
        Picture.Render(t, slot.Kind);
        Highlight.Visibility = added || searching ? Visibility.Visible : Visibility.Collapsed;
        Details.Visibility = t == null ? Visibility.Collapsed : Visibility.Visible;
        Light.Visibility = t == null ? Visibility.Collapsed : Visibility.Visible;
        Label.Text = t == null ? $"Slot {slot.Index + 1}" : TrackerRow.NameFor(t);
        string serial = t == null ? "" : TrackerRow.SerialFor(t, hideSerial);
        SerialSuffix.Text = serial == "" ? "" : $"…{serial}";
        SerialSuffix.Visibility = hideSerial ? Visibility.Collapsed : Visibility.Visible;
        if (t == null)
        {
            (Status.Text, Info.Text) = slot.Kind switch
            {
                PairingSlotKind.Empty => ("Available", ""),
                PairingSlotKind.Searching => ("Pairing…", "Listening"),
                PairingSlotKind.Reserved => ("Occupied", "No details"),
                _ => ("Unknown", "")
            };
        }
        else
        {
            Status.Text = t.Connected ? "Connected" : !running ? "Paired"
                : t.RadioConnected == true ? "Linked" : "Offline";
            Light.Fill = MainWindow.Indicator(t.Connected ? true : t.RadioConnected == true ? false : null);
            string battery = t.Connected && t.Battery is int level ? $"{level}%" : "";
            Info.Text = added ? "Just paired" : battery;
            string identity = serial == "" ? "" : $", serial ending in {serial}";
            string info = Info.Text == "" ? "" : $" {Info.Text}.";
            string description = $"{Label.Text}{identity}, {Status.Text}.{info} View tracker details";
            AutomationProperties.SetName(Details, description);
            ToolTipService.SetToolTip(Details, $"View details for {Label.Text}");
        }
        Status.Opacity = t?.Connected == true || searching ? 1 : 0.78;
    }

    private void OpenDetails(object sender, RoutedEventArgs e)
    {
        if (_tracker != null) Selected?.Invoke(_tracker);
    }
}
