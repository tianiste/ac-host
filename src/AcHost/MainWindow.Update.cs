using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;

namespace AcHost;

/// <summary>
/// Updates: looked for at the start, every few hours and with the button at the top. Installed when
/// AC Host exits (see Updater.cs).
/// </summary>
public partial class MainWindow
{
    private readonly Updater _updater = new();
    private readonly DispatcherTimer _updateTimer = new() { Interval = TimeSpan.FromHours(6) };
    private readonly DispatcherTimer _upToDateTimer = new() { Interval = TimeSpan.FromSeconds(4) };
    private Task _updateCleanUp = Task.CompletedTask;
    private bool _checkingUpdate, _restartForUpdate;

    private async Task StartUpdatesAsync()
    {
        VersionText.Text = Updater.Current.ToString();
        _upToDateTimer.Tick += (_, _) => { _upToDateTimer.Stop(); ShowUpdate(); };
        ShowUpdate();
        if (!_updater.IsSupported) return; // a build from source only checks when asked to
        _updateTimer.Tick += async (_, _) => await CheckForUpdateAsync();
        _updateTimer.Start();
        _updateCleanUp = Task.Run(_updater.CleanUpAsync);
        await CheckForUpdateAsync();
    }

    /// <param name="asked">The user pressed the button: also with automatic updates off, and say how it went.</param>
    private async Task CheckForUpdateAsync(bool asked = false)
    {
        if (_checkingUpdate || !(asked || (_updater.IsSupported && _saved.AutoUpdate))) return;
        _checkingUpdate = true;
        _upToDateTimer.Stop();
        string? error = null;
        ShowUpdate();
        try
        {
            await _updateCleanUp; // before the check: both use the same files
            var log = new Progress<string>(line => AppendLog(line));
            var progress = new Progress<double>(done =>
            {
                if (_checkingUpdate) UpdateButtonText.Text = $"Downloading {done:P0}";
            });
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(30));
            await Task.Run(() => _updater.CheckAsync(log, progress, timeout.Token));
        }
        catch (Exception ex)
        {
            error = ex.Message;
            AppendLog("Could not update AC Host: " + ex.Message); // e.g. offline; the timer tries again
        }
        finally { _checkingUpdate = false; }

        ShowUpdate();
        if (!asked) return;
        if (error is not null)
        {
            // Not over an invite that is still waiting for an answer.
            if (NoticePanel.Visibility != Visibility.Visible)
                ShowNotice("Couldn't check for updates", error, "Try again", () => _ = CheckForUpdateAsync(asked: true));
        }
        else if (_updater.Available is null)
        {
            UpdateButtonText.Text = "Up to date";
            UpdateButtonIcon.Text = "\ue5ca"; // check
            _upToDateTimer.Start();
        }
    }

    private void ShowUpdate()
    {
        var found = _updater.Available is not null && !_checkingUpdate;
        UpdateButton.Style = (Style)FindResource(found ? "PrimaryButton" : "SecondaryButton");
        UpdateButton.IsEnabled = !_checkingUpdate;
        UpdateButtonIcon.Text = found && !_updater.IsReady ? "\ue2c4" : "\ue5d5"; // file_download / refresh
        UpdateButtonText.Text = _checkingUpdate ? "Checking..."
            : !found ? "Check for updates"
            : _updater.IsReady ? "Restart to update"
            : "Get update";
        UpdateButton.ToolTip = !found ? $"You have AC Host {Updater.Current}."
            : !_updater.IsReady ? $"AC Host {_updater.Available} is available. Opens the download page."
            : $"AC Host {_updater.Available} is downloaded." +
              (_saved.AutoUpdate ? " It is also installed when you close AC Host." : "");
    }

    private async void Update_Click(object sender, RoutedEventArgs e)
    {
        if (_updater.Available is null)
        {
            await CheckForUpdateAsync(asked: true);
            return;
        }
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
        if (!_checkingUpdate) ShowUpdate();
        await CheckForUpdateAsync();
    }

    /// <summary>Called when the app exits, after the server and the tunnel have stopped.</summary>
    /// <returns>True when AC Host should be started again.</returns>
    internal bool InstallUpdate()
    {
        if ((_saved.AutoUpdate || _restartForUpdate) && _updater.IsReady) _updater.Apply();
        return _restartForUpdate; // also when it failed: the user expects AC Host back
    }
}
