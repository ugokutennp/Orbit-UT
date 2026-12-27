namespace Orbit.Core;

// The dashboard and compositor can both restart while a VR session is still running.
// Only follow the registered vrserver in this Windows session.
internal sealed class SteamVrLifetime
{
    private const int GraceMs = 5000;
    private string? _server;
    private bool _seen;
    private long? _missingSince;

    internal static bool IsSteamStartup(string[] args) =>
        args.Contains("--startup") && args.Contains("--steamvr-startup") && !args.Contains("--demo");

    internal bool? Probe()
    {
        try
        {
            _server ??= SteamVrLibrary.Locate().Server;
            return SteamVrLibrary.CheckInstallation(_server);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Access errors or an unexpected installation are not evidence of shutdown.
            _server = null;
            return null;
        }
    }

    // A manual exit can overlap the grace period or a deferred automatic exit.
    // After a cancelled shutdown warning require a fresh observation of SteamVR
    // running before another stop can trigger a power request.
    internal void DismissExit()
    {
        _seen = false;
        _missingSince = null;
    }

    internal bool HasStopped(bool? running, long now)
    {
        if (running == true) _seen = true;
        if (!_seen || running != false)
        {
            _missingSince = null;
            return false;
        }
        _missingSince ??= now;
        return now - _missingSince.Value >= GraceMs;
    }
}
