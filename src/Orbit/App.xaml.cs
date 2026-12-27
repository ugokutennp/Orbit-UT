using Microsoft.UI.Xaml;
using Orbit.Core;
using System.Threading;

namespace Orbit;

public partial class App : Application
{
    private MainWindow? _window;
    private EventWaitHandle? _activate;
    private RegisteredWaitHandle? _listener;

    public App() => InitializeComponent();

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var arguments = Environment.GetCommandLineArgs();
        bool demo = arguments.Contains("--demo");
        // Let the updated UI observe an existing 0.1.0 session without stopping its server.
        var signal = !demo ? @"Local\OrbitTracker.Desktop.Window"
            : arguments.Contains("--dashboard-preview") ? @"Local\OrbitTracker.DashboardPreview.Window"
            : @"Local\OrbitTracker.DashboardDemo.Window";
        _activate = new EventWaitHandle(false, EventResetMode.AutoReset, signal, out var first);
        if (!first)
        {
            // Another launch may have won the race after OrbitLatest checked the event.
            if (!arguments.Contains("--startup")) _activate.Set();
            _activate.Dispose();
            Exit();
            return;
        }
        // Only the winning launch owns the lifetime of this instance.
        _window = new MainWindow(demo, SteamVrLifetime.IsSteamStartup(arguments));
        if (!demo) _ = Task.Run(() => new SteamVrStartup().UpgradeLauncherIfRegistered());
        var dispatcher = _window.DispatcherQueue;
        _listener = ThreadPool.RegisterWaitForSingleObject(_activate,
            (_, _) => dispatcher.TryEnqueue(() => _window.ShowMain()), null, Timeout.Infinite, false);
        _window.Closed += (_, _) =>
        {
            _listener.Unregister(null);
            _activate.Dispose();
        };
        _window.Activate();
    }
}
