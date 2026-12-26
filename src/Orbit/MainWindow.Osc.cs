using Microsoft.UI.Xaml;
using Orbit.Core;

namespace Orbit;

public sealed partial class MainWindow
{
    private TrackerPoseFeed? _poses;
    private OscOutput? _output;
    private bool _liveVisible;
    private string? _oscError;
    private int _sentMask;

    // The window owns the single HTC subscription. The renderer and transmitter
    // have independent lifetimes and neither needs to start the other.
    private void UpdatePoseSource()
    {
        var state = _last;
        bool reset = LivePanel.ObserveServer(state);
        bool needed = !_closed && !_demo && (_liveVisible || _output != null) &&
            !_mapping && _transfer == null && state?.ServerRunning == true &&
            state.Trackers.Any(t => t.Connected);
        if (!needed || reset)
        {
            _output?.Update(null, null, 0);
            _poses?.Dispose();
            _poses = null;
        }
        if (needed) _poses ??= new TrackerPoseFeed();
        _output?.Update(_poses, state, LivePanel.FloorHeight ?? 0f);
        RefreshOsc();
    }

    private void RefreshOsc()
    {
        if (!_closed && OscPanel.Visibility == Visibility.Visible)
            OscPanel.Update(_demo, _output != null, _poses == null ? 0 : _sentMask, LivePanel.FloorHeight.HasValue, _oscError);
    }

    private void StartOsc(string address, int port)
    {
        if (_closed || _demo || _output != null) return;
        var dispatcher = DispatcherQueue;
        try
        {
            _oscError = null;
            _output = new OscOutput(address, port, (owner, mask, error) =>
                dispatcher.TryEnqueue(() =>
                {
                    if (_closed || owner != _output) return;
                    _sentMask = mask;
                    if (error == null) RefreshOsc();
                    else
                    {
                        StopOsc();
                        _oscError = error;
                        RefreshOsc();
                        if (OscPanel.Visibility != Visibility.Visible) Notify(error);
                    }
                }));
            _timer.Start();
            UpdatePoseSource();
        }
        catch (Exception e) when (e is ArgumentException or System.Net.Sockets.SocketException)
        {
            _oscError = "Could not start OSC. Check the destination address and port.";
            RefreshOsc();
        }
    }

    private void StopOsc()
    {
        _output?.Dispose();
        _output = null;
        _sentMask = 0;
        _oscError = null;
        if (_hidden) _timer.Stop();
        UpdatePoseSource();
    }
}
