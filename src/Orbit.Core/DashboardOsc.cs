namespace Orbit.Core;

internal sealed record OscDestination(string Address, int Port)
{
    internal static readonly OscDestination Default = new("127.0.0.1", 9000);
    internal bool IsValid() => OscSender.IsValidDestination(Address, Port);
}

// The panel can display the validated destination, but only the desktop
// can change it. The mask uses the same tracker numbers as the OSC routes.
internal sealed class DashboardOsc
{
    private enum Mode { Unavailable, Off, On, Error, Blocked }
    private Mode _mode;
    private OscDestination? _target;
    private int _epoch, _mask;
    private bool _fresh;

    internal void Reset() => _fresh = false;

    internal bool Update(OscDestination? saved, bool matches, bool running, int sentMask, bool error, bool locked)
    {
        var target = saved?.IsValid() == true ? saved : null;
        var mode = target == null ? Mode.Unavailable : running ? Mode.On :
            !matches || locked ? Mode.Blocked : error ? Mode.Error : Mode.Off;
        bool changed = !_fresh || mode != _mode || target != _target;
        if (changed) _epoch = _epoch == int.MaxValue ? 1 : _epoch + 1;
        _fresh = true;
        _mode = mode;
        _target = target;
        int sent = mode == Mode.On ? sentMask & 31 : 0;
        changed |= sent != _mask;
        _mask = sent;
        return changed;
    }

    internal string Encode() => FormattableString.Invariant(
        $"osc {_epoch} {(int)_mode} {_mask} {_target?.Address ?? "-"} {_target?.Port ?? 0}");

    // Re-read the UI state before checking the command. A late click must
    // neither restart a stopped sender nor start one with a new destination.
    internal bool Accepts(int epoch, int requested) => _fresh && epoch == _epoch && (requested switch
    {
        1 => _mode is Mode.Off or Mode.Error,
        0 => _mode == Mode.On,
        _ => false
    });
}
