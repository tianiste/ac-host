using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;

namespace AcHost;

/// <summary>Updates: looked for at the start and every few hours, installed when AC Host exits (see Updater.cs).</summary>
public partial class MainWindow
{
    private readonly Updater _updater = new();
    private readonly DispatcherTimer _updateTimer = new() { Interval = TimeSpan.FromHours(6) };
    private bool _checkingUpdate, _restartForUpdate;

    private async Task StartUpdatesAsync()
    {
        if (!_updater.IsSupported) return;
        _updateTimer.Tick += async (_, _) => await CheckForUpdateAsync();
        _updateTimer.Start();
        await Task.Run(_updater.CleanUpAsync); // before the check: both use the same files
        await CheckForUpdateAsync();
    }

    private async Task CheckForUpdateAsync()
    {
        if (!_updater.IsSupported || !_saved.AutoUpdate || _checkingUpdate) return;
        _checkingUpdate = true;
        try
        {
            var log = new Progress<string>(line => AppendLog(line));
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(30));
            await Task.Run(() => _updater.CheckAsync(log, timeout.Token));
        }
        catch (Exception ex)
        {
            AppendLog("Could not update AC Host: " + ex.Message); // e.g. offline; the timer tries again
        }
        finally { _checkingUpdate = false; }
        ShowUpdate();
    }

    private void ShowUpdate()
    {
        UpdateButton.Visibility = _saved.AutoUpdate && _updater.Available is not null ? Visibility.Visible : Visibility.Collapsed;
        UpdateButtonText.Text = _updater.IsReady ? "Restart to update" : "Get update";
        UpdateButton.ToolTip = _updater.IsReady
            ? $"AC Host {_updater.Available} is downloaded. It is also installed when you close AC Host."
            : $"AC Host {_updater.Available} is available. Opens the download page.";
    }

    private void Update_Click(object sender, RoutedEventArgs e)
    {
        if (!_updater.IsReady)
        {
            Process.Start(new ProcessStartInfo(Updater.ReleasesPage) { UseShellExecute = true });
            return;
        }
        _restartForUpdate = true;
        _quitting = true; // don't hide to the tray
        Close(); // asks first if a server is running
    }

    private async void AutoUpdate_Changed(object sender, RoutedEventArgs e)
    {
        if (!_settingsShown) return;
        _saved.AutoUpdate = AutoUpdateCheck.IsChecked == true;
        SetupChanged();
        ShowUpdate();
        await CheckForUpdateAsync();
    }

    /// <summary>Called when the app exits, after the server and the tunnel have stopped.</summary>
    /// <returns>True when AC Host should be started again.</returns>
    internal bool InstallUpdate()
    {
        if (_saved.AutoUpdate && _updater.IsReady) _updater.Apply();
        return _restartForUpdate; // also when it failed: the user expects AC Host back
    }
}
