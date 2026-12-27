using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Orbit.Core;

namespace Orbit;

public sealed partial class SettingsPage : UserControl
{
    private Preferences? _prefs;
    private TrackerConfig? _config;
    private bool _demo;
    private readonly SteamVrStartup _startup = new();
    private enum StartupAction { Read, Register, Remove }
    private StartupAction? _startupAction;
    internal bool ChangingStartup => _startupAction is StartupAction.Register or StartupAction.Remove;
    internal event Action? Saved;

    public SettingsPage() => InitializeComponent();

    internal void LoadSettings(Preferences prefs, bool demo, bool hubRunning)
    {
        _prefs = prefs;
        _demo = demo;
        _config = null;
        ThemeBox.SelectedIndex = prefs.Theme;
        AcrylicBox.IsChecked = prefs.Acrylic;
        PinBox.IsChecked = prefs.Pin;
        StartBox.IsChecked = prefs.StartServer;
        TrayBox.IsChecked = prefs.TrayOnClose;
        PowerOffBox.IsChecked = prefs.PowerOffOnExit;
        SerialBox.IsChecked = !prefs.HideSerial;
        Feedback.Text = "";
        RefreshStartup();

        if (!demo)
        {
            try { _config = TrackerConfig.Load(); }
            catch (Exception ex) when (IsConfigError(ex)) { }
        }
        FrequencyBox.IsEnabled = SleepBox.IsEnabled = !demo && !hubRunning && _config != null;
        FrequencyBox.SelectedIndex = _config?.Frequency switch { 50 => 0, 60 => 1, _ => demo ? 0 : -1 };
        SleepBox.IsChecked = _config?.AutoSleep ?? false;
        ServerHint.Text = demo ? "Tracker settings are read-only in demo mode."
            : hubRunning ? "Close VIVE Hub and reopen Settings to edit tracker settings."
            : _config == null ? "Couldn't read the tracker server settings. Orbit UT settings are still available."
            : "Tracker settings take effect the next time the tracker server starts.";
    }

    internal void RefreshStartup() => UpdateStartup(StartupAction.Read);
    private void OnRegisterStartup(object sender, RoutedEventArgs e) => UpdateStartup(StartupAction.Register);
    private void OnRemoveStartup(object sender, RoutedEventArgs e) => UpdateStartup(StartupAction.Remove);

    // These buttons take effect immediately, separately from the settings saved below.
    private async void UpdateStartup(StartupAction action)
    {
        if (_startupAction != null || _prefs == null) return;
        RegisterStartup.IsEnabled = RemoveStartup.IsEnabled = false;
        if (_demo)
        {
            StartupHint.Text = "SteamVR startup is unavailable in demo mode.";
            return;
        }

        _startupAction = action;
        StartupHint.Text = action switch
        {
            StartupAction.Register => "Registering Orbit UT…",
            StartupAction.Remove => "Removing the SteamVR startup entry…",
            _ => "Checking SteamVR startup…"
        };
        try
        {
            var state = await Task.Run(() => action switch
            {
                StartupAction.Register => _startup.Register(),
                StartupAction.Remove => _startup.Remove(),
                _ => _startup.Read()
            });
            RegisterStartup.IsEnabled = state == SteamVrStartupState.NotRegistered;
            RemoveStartup.IsEnabled = state is SteamVrStartupState.Enabled or SteamVrStartupState.Disabled;
            StartupHint.Text = state switch
            {
                SteamVrStartupState.Enabled => "Registered. Orbit UT will start with SteamVR.",
                SteamVrStartupState.Disabled => "Registered. Automatic startup is turned off in SteamVR.",
                SteamVrStartupState.NotRegistered => action == StartupAction.Remove
                    ? "Removed from SteamVR startup. Windows startup is unchanged."
                    : "Register Orbit UT to start it automatically with SteamVR.",
                SteamVrStartupState.Conflict => "Another app uses this SteamVR entry. No changes were made.",
                _ => "SteamVR unavailable. Install and run SteamVR once, then reopen Settings."
            };
        }
        catch (Exception ex)
        {
            // Each operation rechecks ownership. A transient failure can be retried safely.
            RegisterStartup.IsEnabled = action == StartupAction.Register;
            RemoveStartup.IsEnabled = action == StartupAction.Remove;
            StartupHint.Text = ex is InvalidOperationException ? ex.Message :
                "Couldn't access SteamVR startup. Check the installation and reopen Settings.";
        }
        finally
        {
            _startupAction = null;
        }
    }

    private static bool IsConfigError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException
            or InvalidOperationException or System.ComponentModel.Win32Exception;

    private void OnSave(object sender, RoutedEventArgs e)
    {
        if (_prefs == null) return;
        var changed = false;
        if (!_demo && FrequencyBox.IsEnabled && _config != null && FrequencyBox.SelectedIndex >= 0)
        {
            var hz = FrequencyBox.SelectedIndex == 0 ? 50 : 60;
            var sleep = SleepBox.IsChecked == true;
            changed = _config.Frequency != hz || _config.AutoSleep != sleep;
            if (changed)
            {
                try
                {
                    if (TrackerRuntime.HubRunning)
                    {
                        Feedback.Text = "Close VIVE Hub before saving tracker settings.";
                        return;
                    }
                    if (!_config.TrySave(hz, sleep))
                    {
                        Feedback.Text = "Tracker settings changed elsewhere. Reopen Settings and try again.";
                        return;
                    }
                }
                catch (Exception ex) when (IsConfigError(ex))
                {
                    Feedback.Text = "Couldn't save tracker settings. Check access to Config.ini.";
                    return;
                }
            }
        }
        _prefs.Theme = ThemeBox.SelectedIndex;
        _prefs.Acrylic = AcrylicBox.IsChecked == true;
        _prefs.Pin = PinBox.IsChecked == true;
        _prefs.StartServer = StartBox.IsChecked == true;
        _prefs.TrayOnClose = TrayBox.IsChecked == true;
        _prefs.PowerOffOnExit = PowerOffBox.IsChecked == true;
        _prefs.HideSerial = SerialBox.IsChecked != true;
        Feedback.Text = changed ? "Saved. Restart the tracker server to apply changes." : "Settings saved.";
        Saved?.Invoke();
    }

    internal void ReportSaveFailed() => Feedback.Text = "Couldn't save Orbit UT preferences.";
}
