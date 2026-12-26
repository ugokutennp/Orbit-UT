namespace Orbit.Core;

/// <summary>Background OSC delivery independent of the window's frame rate.</summary>
public sealed class OscOutput : IDisposable
{
    private readonly OscSender _sender;
    private readonly PeriodicTimer _timer;
    private readonly Action<OscOutput, int, string?> _changed;
    private readonly object _gate = new();
    private TrackerPoseFeed? _feed;
    private TrackerSnapshot? _state;
    private float _floorY;
    private bool _disposed;

    public OscOutput(string address, int port, Action<OscOutput, int, string?> changed)
    {
        _sender = new OscSender(address, port);
        _timer = new PeriodicTimer(TimeSpan.FromMilliseconds(17));
        _changed = changed;
        _ = Task.Run(RunAsync);
    }

    public void Update(TrackerPoseFeed? feed, TrackerSnapshot? state, float floorY)
    {
        lock (_gate)
        {
            _feed = feed;
            _state = state;
            _floorY = floorY;
        }
    }

    private async Task RunAsync()
    {
        int previous = 0;
        try
        {
            while (await _timer.WaitForNextTickAsync().ConfigureAwait(false))
            {
                int mask = 0;
                lock (_gate)
                {
                    if (_disposed) return;
                    if (_feed != null && _state != null)
                    {
                        _sender.Send(_feed.Sample(), _state, _floorY);
                        mask = _sender.SentMask;
                    }
                }
                if (mask == previous) continue;
                previous = mask;
                _changed(this, mask, null);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _changed(this, 0, "OSC stopped. Check the network connection and destination, then start again.");
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _timer.Dispose();
            _sender.Dispose();
            _feed = null;
            _state = null;
        }
    }
}
