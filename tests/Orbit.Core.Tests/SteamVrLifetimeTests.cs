using System.Runtime.CompilerServices;
using System.Text.Json;
using Orbit;
using Orbit.Core;

internal static class SteamVrLifetimeTests
{
    internal static void Run()
    {
        static void Check(bool ok, [CallerLineNumber] int line = 0)
        {
            if (!ok) throw new Exception($"SteamVrLifetimeTests failed on line {line}");
        }

        // Windows sign-in, manual launches and demo instances are independent.
        Check(!SteamVrLifetime.IsSteamStartup(["Orbit.exe"]));
        Check(!SteamVrLifetime.IsSteamStartup(["Orbit.exe", "--startup"]));
        Check(!SteamVrLifetime.IsSteamStartup(["Orbit.exe", "--steamvr-startup"]));
        Check(!SteamVrLifetime.IsSteamStartup(["--startup", "--steamvr-startup", "--demo"]));
        Check(SteamVrLifetime.IsSteamStartup(["Orbit.exe", "--startup", "--steamvr-startup"]));

        // Old preference files keep the previous behavior. Tray-on-close and
        // actual exit are separate even after a settings save and restart.
        var prefs = JsonSerializer.Deserialize<Preferences>("""{"TrayOnClose":true}""")!;
        Check(prefs.TrayOnClose && prefs.PowerOffOnExit);
        prefs.PowerOffOnExit = false;
        prefs = JsonSerializer.Deserialize<Preferences>(JsonSerializer.Serialize(prefs))!;
        Check(prefs.TrayOnClose && !prefs.PowerOffOnExit);

        var session = new SteamVrLifetime();
        Check(!session.HasStopped(false, 0));
        Check(!session.HasStopped(false, 30000)); // no verified runtime yet
        Check(!session.HasStopped(true, 31000));
        Check(!session.HasStopped(false, 32000));
        Check(!session.HasStopped(false, 36999));
        Check(!session.HasStopped(true, 37000)); // restart
        Check(!session.HasStopped(false, 38000));
        Check(!session.HasStopped(null, 43000)); // inaccessible process
        Check(!session.HasStopped(false, 44000));
        Check(!session.HasStopped(false, 48999));
        Check(session.HasStopped(false, 49000));
        Check(session.HasStopped(false, 50000)); // deferral for map setup
        Check(!session.HasStopped(true, 51000)); // restarted while deferred
        Check(!session.HasStopped(false, 52000));
        session.DismissExit(); // manual exit warning cancelled during the grace period
        Check(!session.HasStopped(false, 60000));
        Check(!session.HasStopped(null, 61000));
        Check(!session.HasStopped(false, 72000));
        Check(!session.HasStopped(true, 73000));
        Check(!session.HasStopped(false, 74000));
        Check(session.HasStopped(false, 79000));
        session.DismissExit(); // cancellation while automatic exit is already due
        Check(!session.HasStopped(false, 80000));
    }
}
