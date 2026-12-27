using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Orbit.Core;
using System.Globalization;
using System.Numerics;
using System.Text;

namespace Orbit;

public sealed partial class OscPage : UserControl
{
    internal event Action<string, int>? StartRequested;
    internal event Action? StopRequested;
    internal event Action? DestinationChanged;

    private (bool Demo, bool Running, int Mask, bool HasFloor, string? Error)? _last;
    private string? _validation;

    public OscPage()
    {
        InitializeComponent();
        OscAddress.TextChanged += (_, _) => DestinationChanged?.Invoke();
        OscPort.TextChanged += (_, _) => DestinationChanged?.Invoke();
    }

    internal void Restore(OscDestination saved)
    {
        OscAddress.Text = saved.Address;
        OscPort.Text = saved.Port.ToString(CultureInfo.InvariantCulture);
    }

    // Use the text currently being edited, including edits made before focus leaves the field.
    private int TypedPort => int.TryParse(OscPort.Text.Trim(), NumberStyles.None,
        CultureInfo.InvariantCulture, out int port) ? port : 0;

    internal bool Matches(OscDestination saved) =>
        saved.Address == OscAddress.Text.Trim() && saved.Port == TypedPort;

    internal void Update(bool demo, bool running, int sentMask, bool hasFloor, string? error)
    {
        int mask = running && !demo ? sentMask & 31 : 0;
        var previous = _last;
        var current = (demo, running, mask, hasFloor, error);
        if (previous.HasValue && previous.Value == current) return;
        _last = current;

        bool modeChanged = previous?.Demo != demo || previous?.Running != running;
        if (modeChanged)
        {
            _validation = null;
            OscAddress.IsEnabled = OscPort.IsEnabled = !running && !demo;
            OscToggle.IsEnabled = !demo;
            OscToggle.Content = running ? "Stop sending" : "Start sending";
            OscHint.Text = demo ? "Sending is disabled in demo mode."
                : running ? "Sending continues while minimized. UDP delivery is unconfirmed."
                : "Start sending to save this destination for SteamVR. Sending is off at launch.";
        }
        if (modeChanged || previous?.Mask != mask)
        {
            int count = BitOperations.PopCount((uint)mask);
            OscStatus.Text = demo ? "Demo" : !running ? "Stopped"
                : count == 0 ? "Waiting for tracking"
                : count == 1 ? "Sending 1 tracker" : $"Sending {count} trackers";
            OscRoutes.Visibility = mask == 0 ? Visibility.Collapsed : Visibility.Visible;
            OscRoutes.Text = Routes(mask);
        }
        if (previous?.HasFloor != hasFloor)
            OscFloor.Text = hasFloor ? "Heights use the floor set in Live."
                : "Heights use the tracker origin. Select Set floor in Live to change it.";
        if (modeChanged || previous?.Error != error) ShowError(_validation ?? error);
    }

    private static string Routes(int mask)
    {
        if (mask == 0) return "";
        var lines = new StringBuilder();
        for (int i = 0; i < 5; i++)
        {
            if ((mask & (1 << i)) == 0) continue;
            if (lines.Length > 0) lines.AppendLine();
            lines.Append($"Tracker {i + 1}  →  /tracking/trackers/{i + 1}");
        }
        return lines.ToString();
    }

    private void OnToggle(object sender, RoutedEventArgs e)
    {
        if (_last is not { } state || state.Demo) return;
        if (state.Running)
        {
            StopRequested?.Invoke();
            return;
        }

        // Validate the typed text, so a malformed edit cannot silently reuse the previous port.
        string address = OscAddress.Text.Trim();
        int port = TypedPort;
        _validation = port is < 1 or > 65535 ? "Enter a whole UDP port number from 1 to 65535."
            : !OscSender.IsValidDestination(address, port) ? "Enter a loopback or private LAN IPv4 address."
            : null;
        ShowError(_validation ?? state.Error);
        if (_validation == null) StartRequested?.Invoke(address, port);
    }

    private void ShowError(string? message)
    {
        OscError.Message = message ?? "";
        OscError.IsOpen = !string.IsNullOrWhiteSpace(message);
    }
}
