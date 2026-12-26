using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Orbit.Core;
using Microsoft.Windows.Storage.Pickers;

namespace Orbit;

public sealed partial class MainWindow
{
    private CancellationTokenSource? _transfer;
    private bool _mapActive, _pcLoading, _demoLoaded;

    private void UpdateMapActivity()
    {
        bool visible = !_closed && !_hidden && AppWindow.IsVisible &&
            AppWindow.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Minimized };
        _liveVisible = visible && LivePanel.Visibility == Visibility.Visible;
        UpdatePoseSource();
        if (_liveVisible)
            LivePanel.Start(_demo, () => _last, () => _mapping || _transfer != null, () => _poses?.Sample());
        else LivePanel.Stop();
        bool map = visible && MapPanel.Visibility == Visibility.Visible;
        if (map == _mapActive) return;
        _mapActive = map;
        if (!map) return;
        if (_demo && !_demoLoaded)
        {
            _demoLoaded = true;
            ShowMap(Demo.Map(), "Sample room · Simulated data");
        }
        _ = RefreshPcAsync();
    }

    private void StopMapActivity()
    {
        _mapActive = false;
        _liveVisible = false;
        LivePanel.Stop();
        UpdatePoseSource();
    }

    private async void ReadUsb(object sender, RoutedEventArgs e) => await ImportAsync(false);
    private async void CreateReport(object sender, RoutedEventArgs e)
    {
        if (_busy || _closed || _demo || _mapping || _inDialog || _hub || _last?.HubRunning == true) return;
        if (!await AskAsync("Create a fresh USB report?",
            "Connect one powered tracker by USB. HTC diagnostics may interrupt tracking for several minutes, replace the previous report and change the debug log setting. They do not start room setup.\n\n" +
            "The report can contain room images. Orbit UT reads only map geometry, then removes its temporary PC copy. If you cancel, HTC may still finish the report on the tracker.",
            "Create report", true)) return;
        await ImportAsync(true);
    }

    private void ShowMap(MapGeometry? map, string description)
    {
        Viewer.Show(map);
        SourceLabel.Text = description;
        ClearButton.IsEnabled = SaveMapButton.IsEnabled = Viewer.Geometry != null;
    }

    private async void SaveMap(object sender, RoutedEventArgs e)
    {
        if (_busy || _closed || _inDialog || Viewer.Geometry is not { } map) return;
        string? path;
        _inDialog = true;
        try
        {
            var picker = new FileSavePicker(AppWindow.Id)
            {
                Title = "Save map",
                SuggestedFileName = $"Orbit-Map-{DateTime.Now:yyyy-MM-dd-HHmmss}",
                DefaultFileExtension = MapSnapshot.Extension,
                ShowOverwritePrompt = true
            };
            picker.FileTypeChoices.Add("Orbit UT map", [MapSnapshot.Extension]);
            path = (await picker.PickSaveFileAsync())?.Path;
        }
        catch (Exception)
        {
            if (!_closed) Notify("Could not open the save dialog.");
            return;
        }
        finally { _inDialog = false; }
        if (_closed || string.IsNullOrWhiteSpace(path)) return;

        // This uses the full in-memory geometry. There is no device transfer
        // and no reason to interrupt the OSC feed while writing a local file.
        _busy = true;
        SetButtons();
        Banner.IsOpen = false;
        try
        {
            await Task.Run(() => MapSnapshot.Save(path, map));
            if (!_closed)
                Notify($"Saved {Path.GetFileName(path)}. Open it again from More → Open local map.", InfoBarSeverity.Success);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (!_closed) Notify(error is InvalidDataException ? error.Message :
                "Could not save the map. Choose a writable folder and use the .orbitmap extension.");
        }
        finally
        {
            _busy = false;
            if (!_closed) SetButtons();
        }
    }

    private async void OpenFile(object sender, RoutedEventArgs e)
    {
        if (_busy || _closed || _inDialog) return;
        string? path = null;
        _inDialog = true;
        try
        {
            var picker = new FileOpenPicker(AppWindow.Id) { Title = "Open local map" };
            picker.FileTypeFilter.Add(MapSnapshot.Extension);
            picker.FileTypeFilter.Add(".tgz");
            picker.FileTypeFilter.Add(".db");
            path = (await picker.PickSingleFileAsync())?.Path;
        }
        catch (Exception) { if (!_closed) Notify("Could not open the file picker."); }
        finally { _inDialog = false; }
        if (!string.IsNullOrWhiteSpace(path)) await ImportAsync(false, path);
    }

    private async Task ImportAsync(bool fresh, string? file = null)
    {
        if (_busy || _inDialog || _closed || _transfer != null ||
            (file == null && (_demo || _mapping || _pairing != null || (fresh && (_hub || _last?.HubRunning == true))))) return;
        using var source = new CancellationTokenSource();
        _transfer = source;
        UpdatePoseSource();
        _busy = true;
        SetButtons();

        CancelButton.IsEnabled = true;
        Banner.IsOpen = false;
        TransferBox.Visibility = Visibility.Visible;
        TransferBar.IsIndeterminate = true;
        TransferStatus.Text = file == null ? "Looking for a USB tracker…" : "Reading map…";
        var progress = new Progress<string>(message =>
        {
            if (!_closed && _transfer == source && !source.IsCancellationRequested)
                TransferStatus.Text = message;
        });
        try
        {
            var token = source.Token;
            (MapGeometry Map, DateTimeOffset? Modified) Decode(string path, DateTimeOffset? stamp, CancellationToken cancellation)
                => (MapArchive.Read(path,cancellation),stamp);
            var result = file != null
                ? await Task.Run(() => Decode(file, File.GetLastWriteTimeUtc(file),token),token)
                : await UsbMapReader.ReadAsync(fresh,Decode,progress,token);
            token.ThrowIfCancellationRequested();
            if (_closed) return;
            string date = result.Modified is { } m ? $" {m.ToLocalTime():yyyy-MM-dd HH:mm}" : "";
            bool snapshot = file != null && Path.GetExtension(file).Equals(MapSnapshot.Extension, StringComparison.OrdinalIgnoreCase);
            ShowMap(result.Map, snapshot ? $"{Path.GetFileName(file)}  ·  Modified{date}" :
                (file != null ? "Local file modified" : "USB report") + date + "  ·  Use More → Save map to keep a copy.");
            _ = RefreshPcAsync();
        }
        catch (OperationCanceledException)
        {
            if (!_closed) Notify(fresh ? "Stopped waiting. HTC may continue creating the report." : "Read canceled.", InfoBarSeverity.Informational);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (!_closed) Notify(error is InvalidDataException or InvalidOperationException or TimeoutException or NotSupportedException
                ? error.Message : "Could not read this map. Check the connection or choose another map file.");
        }
        finally
        {
            _busy = false;
            _transfer = null;
            UpdatePoseSource();
            if (!_closed)
            {
                TransferBox.Visibility = Visibility.Collapsed;
                TransferBar.IsIndeterminate = false;
                SetButtons();
            }
        }
    }

    private void CancelTransfer(object sender, RoutedEventArgs e)
    {
        CancelButton.IsEnabled = false;
        TransferStatus.Text = "Canceling…";
        _transfer?.Cancel();
    }

    private void ForgetMap(object sender, RoutedEventArgs e)
    {
        if (_busy || _inDialog) return;
        Banner.IsOpen = false;
        ShowMap(null, "Scan USB reads a saved report. For a new snapshot, use More.");
    }

    private async void OnReloadPc(object sender, RoutedEventArgs e) => await RefreshPcAsync();

    private async Task RefreshPcAsync()
    {
        if (_pcLoading || _closed) return;
        _pcLoading = true;
        ReloadPc.IsEnabled = false;
        try
        {
            var pc = _demo ? new PcMapAnalysis([78,72,55,60,76,80,76,71],DateTimeOffset.Now.AddDays(-3),
                DateTimeOffset.Now.AddMinutes(-40),DateTimeOffset.Now, 2, [8.3,10.2,7.8]) :
                await Task.Run(PcMapAnalysis.Read);
            if (_closed) return;
            var q = pc.Quality;
            Sectors.Children.Clear();
            Sectors.Visibility = q.Length == 8 ? Visibility.Visible : Visibility.Collapsed;
            QualityInfo.Text = pc.Created is { } date ? $"Last room setup  ·  {date:yyyy-MM-dd HH:mm}" : "Last room setup";
            if (q.Length == 8)
            {
                int min = q.Min(), max = q.Max();
                for (int i=0;i<8;i++)
                {
                    var column = new StackPanel { Spacing = 4 };
                    Grid.SetColumn(column, i);
                    bool weakest = q[i]==min && min<max;
                    column.Children.Add(new TextBlock {Text=q[i].ToString(), HorizontalAlignment=HorizontalAlignment.Center,
                        FontWeight=Microsoft.UI.Text.FontWeights.SemiBold});
                    var track = new Grid { Height=48, CornerRadius=new CornerRadius(3),Style=(Style)Application.Current.Resources["SectorTrack"] };
                    var bar = new Border { Height=48*q[i]/100d, VerticalAlignment=VerticalAlignment.Bottom, CornerRadius=new CornerRadius(3),
                        Style=(Style)Application.Current.Resources[weakest ? "SectorLow" : "SectorScore"] };
                    track.Children.Add(bar);
                    column.Children.Add(track);
                    column.Children.Add(new TextBlock { Text=$"S{i+1}",HorizontalAlignment=HorizontalAlignment.Center,Style=(Style)Application.Current.Resources["SecondaryCaption"] });
                    Sectors.Children.Add(column);
                }
                string weakestNames = string.Join(", ", Enumerable.Range(0,8).Where(i=>q[i]==min).Select(i=>$"S{i+1}"));
                SectorNote.Text = (min == max ? $"All sectors scored {max}/100." :
                    $"Lowest {min}/100 in {weakestNames}. Spread {max-min} points.") +
                    " HTC scan order, not compass directions. The PC record may be for another map.";
            }
            else SectorNote.Text = "No eight-sector scan scores saved on this PC.";
            History.Visibility = pc.SessionStart.HasValue ? Visibility.Visible : Visibility.Collapsed;
            if (pc.SessionStart is { } start)
            {
                SessionHeading.Text = $"Latest tracking session  ·  {start:yyyy-MM-dd HH:mm}";
                string counts = pc.LossReports is int n ? $"{n} tracking loss report{(n==1?"":"s")}" : "Loss count unavailable";
                if (pc.SyncSeconds.Length>0)
                {
                    double[] sorted=pc.SyncSeconds.Order().ToArray();
                    double median=(sorted[(sorted.Length-1)/2]+sorted[sorted.Length/2])/2;
                    counts += $"    ·    Median sync {median:0.0} s ({sorted.Length} completed)";
                }
                SessionInfo.Text = counts;
                SessionNote.Text = "Counts include losses after tracking started. Only completed syncs in the PC log are timed.";
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            if (!_closed) { Sectors.Children.Clear(); QualityInfo.Text="PC data unavailable"; SectorNote.Text="Refresh to try again."; History.Visibility=Visibility.Collapsed; }
        }
        finally { _pcLoading = false; if (!_closed) ReloadPc.IsEnabled = true; }
    }
}
