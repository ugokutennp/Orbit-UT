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
        SerialBox.IsChecked = !prefs.HideSerial;
        Feedback.Text = "";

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
        _prefs.HideSerial = SerialBox.IsChecked != true;
        Feedback.Text = changed ? "Saved. Restart the tracker server to apply changes." : "Settings saved.";
        Saved?.Invoke();
    }

    internal void ReportSaveFailed() => Feedback.Text = "Couldn't save Orbit UT preferences.";
}
