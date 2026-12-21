using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using AcHost.Content;
using AcHost.Network;
using AcHost.Server;
using AcHost.Tunnel;
using Microsoft.Win32;

namespace AcHost;

public partial class MainWindow : Window
{
    private enum Mode { Host, Join }

    private readonly ObservableCollection<CarItem> _cars = new();
    private readonly ObservableCollection<object> _share = new();
    private readonly ObservableCollection<LogLine> _log = new();
    private readonly ServerProcess _server = new();
    private readonly PortMapper _ports = new();
    private readonly DispatcherTimer _joinTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private SavedSettings _saved = new();
    private ICollectionView? _carView;
    private Mode _mode = Mode.Host;
    private bool _busy, _stopRequested, _hosting, _joined, _starting;
    private bool _confirmingClose, _sessionEnding;
    private CancellationTokenSource? _cancel; // set while a start or a connect can be cancelled
    private long _cancelSince;
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(700) };
    // Until these are true, the fields don't show the saved values yet and must not overwrite them.
    private bool _settingsShown, _contentShown, _carsChanged;
    private readonly TunnelProcess _tunnel = new();
    private ContentServer? _contentServer;
    private int _joinTicks;
    private string? _joinPasswordCode; // join code the typed password belongs to

    public MainWindow()
    {
        InitializeComponent();
        ShareList.ItemsSource = _share;
        OtherShareList.ItemsSource = _otherShare;
        LogList.ItemsSource = _log;
        JoinSteps.ItemsSource = new[]
        {
            new JoinStep("01", "Your friend presses Start in AC Host (with the built-in tunnel on) and sends you their join code."),
            new JoinStep("02", "Paste the code above, add the password if they gave you one, and press Connect."),
            new JoinStep("03", "Press Open in Content Manager, pick a car and drive. Missing a mod? Press Install there if the host shares it."),
        };
        _server.Output += line => Dispatcher.BeginInvoke(() => AppendLog(line, fromServer: true));
        _server.Exited += code => Dispatcher.BeginInvoke(() => OnServerExited(code));
        _ports.Log += line => Dispatcher.BeginInvoke(() => AppendLog(line));
        _tunnel.Log += line => Dispatcher.BeginInvoke(() => AppendLog(line));
        _tunnel.FriendsChanged += _ => Dispatcher.BeginInvoke(RefreshRunning); // also when the tunnel dies
        _tunnel.Started += () => Dispatcher.BeginInvoke(() =>
        {
            ShowFriendsProblem(_tunnel.FriendsProblem);
            RefreshRunning();
        });
        _tunnel.PresenceChanged += (id, p) => Dispatcher.BeginInvoke(() => OnPresence(id, p));
        _tunnel.PlayedWith += (id, name) => Dispatcher.BeginInvoke(() => OnPlayedWith(id, name));
        _tunnel.InviteReceived += (id, name, host) => Dispatcher.BeginInvoke(() => OnInvite(id, name, host));
        _joinTimer.Tick += async (_, _) => await JoinTickAsync();
        _saveTimer.Tick += (_, _) => SaveSetup();
        // Windows is shutting down or logging off: close without asking anything.
        Application.Current.SessionEnding += (_, _) => _sessionEnding = true;
    }

    // ---------- window ----------

    private void Window_SourceInitialized(object? sender, EventArgs e)
    {
        // Dark title bar to match the theme (Windows 10 20H1+ / 11).
        var hwnd = new WindowInteropHelper(this).Handle;
        var on = 1;
        DwmSetWindowAttribute(hwnd, 20, ref on, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        _saved = SettingsStore.Load();
        ServerNameBox.Text = _saved.Host.ServerName;
        PasswordInput.Text = _saved.Host.Password;
        SlotsBox.Text = _saved.Host.Slots.ToString();
        MinutesBox.Text = _saved.Host.SessionMinutes.ToString();
        TunnelCheck.IsChecked = _saved.TunnelEnabled;
        JoinCodeBox.Text = _saved.LastJoinCode ?? "";
        JoinPasswordBox.Text = _saved.LastJoinPassword ?? ""; // after the code: it belongs to that code
        AutoUpdateCheck.IsChecked = _saved.AutoUpdate;
        _settingsShown = true;
        ShowPresetBadge(_saved.ActivePreset);
        RefreshPresets();
        _mode = _saved.JoinMode ? Mode.Join : Mode.Host;
        ApplyMode();
        UpdateTray();
        _ = StartFriendsAsync();
        _ = StartUpdatesAsync();
        _ = _ports.CleanUpLeftoversAsync(TimeSpan.FromSeconds(6));

        var acPath = AcInstall.IsAcFolder(_saved.AcPath) ? _saved.AcPath : AcInstall.Find();
        if (acPath is null)
        {
            AppendLog("Assetto Corsa was not found automatically. Use Browse to pick its folder.");
            _loadingContent = false;
            CheckSetup(); // opens Advanced, where Browse is
            return;
        }
        await LoadContentAsync(acPath);
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (HideToTray()) { e.Cancel = true; return; }
        if (!ConfirmClose())
        {
            e.Cancel = true;
            _quitting = false; // the next X hides to the tray again
            _restartForUpdate = false;
            return;
        }
        if (_saveTimer.IsEnabled) SaveSetup(); // a change still waiting to be saved
        _joinTimer.Stop();
        _updateTimer.Stop();
        _stopRequested = true;
        _server.Stop();
        // Off the UI thread so awaits inside cannot deadlock on this blocked thread.
        try
        {
            // At the same time, so a slow tunnel can't use up the time for closing the router ports.
            Task.WaitAll([
                Task.Run(() => { _tunnel.Dispose(); _contentServer?.Dispose(); }), // tells friends we went offline
                Task.Run(_ports.UnmapAsync),
            ], TimeSpan.FromSeconds(5));
        }
        catch (Exception) { }
        _ports.Dispose();
        _tray?.Dispose();
    }

    /// <returns>False when the user wants to keep the server they are hosting.</returns>
    private bool ConfirmClose()
    {
        if (_sessionEnding || !(_hosting || _starting)) return true;
        var friends = _tunnel.FriendCount;
        var text = _starting ? "Your server is still starting." : "Your server is running.";
        if (friends > 0) text += $" {friends} friend{(friends == 1 ? " is" : "s are")} connected and will be disconnected.";
        text += "\n\nClose AC Host and stop the server?";

        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        _confirmingClose = true;
        try
        {
            return MessageBox.Show(this, text, "AC Host", MessageBoxButton.YesNo, MessageBoxImage.Warning,
                MessageBoxResult.No) == MessageBoxResult.Yes;
        }
        finally { _confirmingClose = false; }
    }

    /// <summary>
    /// Last-chance cleanup when AC Host is about to die from an unhandled error: stop the server
    /// and release the router ports. Must not throw and must not need the UI thread.
    /// </summary>
    internal void EmergencyCleanup()
    {
        try { _server.Stop(); } catch (Exception) { }
        try
        {
            Task.WaitAll([
                Task.Run(_tunnel.Dispose), // tells friends we went offline
                Task.Run(_ports.UnmapAsync),
            ], TimeSpan.FromSeconds(4));
        }
        catch (Exception) { }
    }

    // ---------- saving the setup ----------

    private void Setup_Changed(object sender, TextChangedEventArgs e)
    {
        SetupChanged();
        CheckSetup();
    }

    /// <summary>Saves shortly after the last change, not on every key press.</summary>
    private void SetupChanged()
    {
        if (!_settingsShown) return;
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void SaveSetup()
    {
        _saveTimer.Stop();
        if (!_settingsShown) return;

        var host = _saved.Host;
        host.ServerName = ServerNameBox.Text;
        host.Password = PasswordInput.Text.Trim();
        // A number that is half typed or out of range keeps the last good one.
        if (int.TryParse(SlotsBox.Text, out var slots) && slots >= 1) host.Slots = slots;
        if (int.TryParse(MinutesBox.Text, out var minutes) && minutes >= 5) host.SessionMinutes = minutes;
        _saved.TunnelEnabled = TunnelCheck.IsChecked == true;

        if (_contentShown)
        {
            _saved.AcPath = AcPathBox.Text;
            // No selection means the saved track isn't installed here: keep it.
            if (TrackCombo.SelectedItem is TrackInfo track)
            {
                _saved.TrackId = track.Id;
                _saved.TrackLayout = track.Layout;
            }
            // Only once the user picks cars: saved cars that aren't installed here are not forgotten before that.
            if (_carsChanged) _saved.CarIds = _cars.Where(c => c.IsSelected).Select(c => c.Id).ToList();
        }

        try { SettingsStore.Save(_saved); }
        catch (Exception ex) { AppendLog("Could not save your settings: " + ex.Message); }
    }

    // ---------- setup layout ----------

    private const double MinCarListHeight = 160; // about three cars

    /// <summary>
    /// The car list gets whatever the Setup card has left. When that is too little (small window,
    /// Advanced open) the list keeps its minimum and the card scrolls instead.
    /// </summary>
    private void SetupLayout_SizeChanged(object sender, SizeChangedEventArgs e) =>
        SetupPanel.Height = Math.Max(SetupScroll.ActualHeight, SetupTop.ActualHeight + MinCarListHeight);

    // ---------- what's missing before Start ----------

    private bool _loadingContent = true; // until the first read of the game folder ends
    private bool _advancedInvalid;

    /// <summary>
    /// Says under the status what still has to be done before Start, and highlights those fields.
    /// </summary>
    /// <returns>The first field to fix, or null when the server can start.</returns>
    private FrameworkElement? CheckSetup()
    {
        if (!_settingsShown) return null; // the fields don't show the saved setup yet

        var noFolder = !_loadingContent && !_contentShown;
        var noTrack = !_loadingContent && _contentShown && TrackCombo.SelectedItem is not TrackInfo;
        var noCars = !_loadingContent && _contentShown && !_cars.Any(c => c.IsSelected);
        var badSlots = !int.TryParse(SlotsBox.Text, out var slots) || slots < 1;
        var badMinutes = !int.TryParse(MinutesBox.Text, out var minutes) || minutes < 5;

        Highlight(AcPathBox, noFolder);
        TrackFrame.BorderBrush = noTrack ? (Brush)FindResource("Error") : Brushes.Transparent;
        CarListFrame.BorderBrush = (Brush)FindResource(noCars ? "Error" : "OutlineVariant");
        Highlight(SlotsBox, badSlots);
        Highlight(MinutesBox, badMinutes);

        // Opens when something in there goes wrong; the user can close it again.
        var advancedInvalid = noFolder || badSlots || badMinutes;
        if (advancedInvalid && !_advancedInvalid) AdvancedToggle.IsChecked = true;
        _advancedInvalid = advancedInvalid;

        var missing = new List<string>();
        if (noFolder) missing.Add("pick your Assetto Corsa folder under Advanced");
        if (noTrack) missing.Add("pick a track");
        if (noCars) missing.Add("pick at least one car");
        if (badSlots) missing.Add("set player slots to 1 or more");
        if (badMinutes) missing.Add("set the session length to 5 minutes or more");

        StartHint.Text = _loadingContent ? "Reading your cars and tracks..."
            : missing.Count > 0 ? $"Before you can start: {string.Join(", ", missing)}."
            : "";
        StartHint.Visibility = _mode == Mode.Host && !_hosting && !_starting && StartHint.Text.Length > 0
            ? Visibility.Visible
            : Visibility.Collapsed;

        if (_loadingContent) return SetupPanel;
        if (noFolder) return AcPathBox;
        if (noTrack) return TrackCombo;
        if (noCars) return CarSearchBox;
        if (badSlots) return SlotsBox;
        return badMinutes ? MinutesBox : null;
    }

    private void Highlight(Control field, bool wrong)
    {
        if (wrong) field.BorderBrush = (Brush)FindResource("Error");
        else field.ClearValue(Control.BorderBrushProperty);
    }

    private void ShowField(FrameworkElement field)
    {
        if (field == AcPathBox || field == SlotsBox || field == MinutesBox) AdvancedToggle.IsChecked = true;
        UpdateLayout(); // a section that just opened has no position to scroll to before this
        field.BringIntoView();
        // Not the others: the focus colour of a text box would hide its red border.
        if (field == TrackCombo || field == CarSearchBox) field.Focus();
    }

    // ---------- content ----------

    private async Task LoadContentAsync(string acPath)
    {
        if (_saveTimer.IsEnabled) SaveSetup(); // the new list is ticked from the saved cars and track
        _contentShown = false;
        _loadingContent = true;
        AcPathBox.Text = acPath;
        SetupPanel.IsEnabled = false;
        CheckSetup();
        AppendLog($"Reading cars and tracks from {acPath}...");
        try
        {
            var (cars, tracks) = await Task.Run(() =>
                (ContentScanner.ScanCars(acPath), ContentScanner.ScanTracks(acPath)));

            _cars.Clear();
            var wanted = new HashSet<string>(_saved.CarIds, StringComparer.OrdinalIgnoreCase);
            foreach (var c in cars)
            {
                var item = new CarItem(c) { IsSelected = wanted.Contains(c.Id) };
                item.PropertyChanged += (_, _) => { _carsChanged = true; SetupChanged(); };
                _cars.Add(item);
            }
            _carsChanged = false;
            _carView = CollectionViewSource.GetDefaultView(_cars);
            _carView.Filter = FilterCar;
            CarList.ItemsSource = _carView;

            TrackCombo.ItemsSource = tracks;
            SelectTrack(_saved.TrackId, _saved.TrackLayout);

            AppendLog($"Found {cars.Count} cars and {tracks.Count} track layouts.");
            UpdateCarCount();
            _contentShown = true;
            SaveSetup(); // remembers the folder
        }
        catch (Exception ex)
        {
            AppendLog("Could not read the game content: " + ex.Message);
        }
        finally
        {
            _loadingContent = false;
            SetupPanel.IsEnabled = !_hosting;
            CheckSetup();
        }
    }

    private void SelectTrack(string? id, string? layout)
    {
        if (TrackCombo.ItemsSource is not IEnumerable<TrackInfo> tracks) return;
        TrackCombo.SelectedItem = tracks.FirstOrDefault(t => t.Id == id && t.Layout == (layout ?? ""));
    }

    private async void BrowseAc_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Pick your assettocorsa folder" };
        if (dialog.ShowDialog(this) != true) return;
        if (!AcInstall.IsAcFolder(dialog.FolderName))
        {
            Warn("That folder has no content\\cars and content\\tracks. Pick the assettocorsa folder.");
            return;
        }
        await LoadContentAsync(dialog.FolderName);
    }

    private bool FilterCar(object o)
    {
        var c = (CarItem)o;
        if (SelectedOnlyCheck.IsChecked == true && !c.IsSelected) return false;
        var q = CarSearchBox.Text.Trim();
        if (q.Length == 0) return true;
        return c.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || c.Id.Contains(q, StringComparison.OrdinalIgnoreCase);
    }

    private void CarSearchBox_TextChanged(object sender, TextChangedEventArgs e) => _carView?.Refresh();
    // A car unticked while only selected ones are shown stays until the filter changes, so it can be ticked again.
    private void SelectedOnly_Changed(object sender, RoutedEventArgs e) => _carView?.Refresh();
    private void Car_Toggled(object sender, RoutedEventArgs e) => UpdateCarCount();

    private void ClearCars_Click(object sender, RoutedEventArgs e)
    {
        foreach (var c in _cars.Where(c => c.IsSelected).ToList()) c.IsSelected = false;
        UpdateCarCount(); // rows scrolled out of sight don't raise Car_Toggled
        _carView?.Refresh();
    }

    private void UpdateCarCount()
    {
        var n = _cars.Count(c => c.IsSelected);
        CarCountText.Text = n == 0 ? "none selected" : $"{n} selected";
        UpdateHeader();
        CheckSetup();
    }

    private void TrackCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        SlotsLabel.Text = TrackCombo.SelectedItem is TrackInfo { Pitboxes: { } p }
            ? $"Player slots (track max {p})"
            : "Player slots";
        UpdateHeader();
        SetupChanged();
        CheckSetup();
    }

    private void Header_Changed(object sender, TextChangedEventArgs e)
    {
        UpdateHeader();
        SetupChanged();
    }

    private void UpdateHeader()
    {
        if (_mode == Mode.Join)
        {
            HeaderTitle.Text = "JOIN A FRIEND";
            HeaderTag.Text = "VIA BUILT-IN TUNNEL";
            return;
        }
        var name = ServerNameBox.Text.Trim();
        HeaderTitle.Text = (name.Length > 0 ? name : "My Server").ToUpperInvariant();
        var track = TrackCombo.SelectedItem is TrackInfo t ? t.Name.ToUpperInvariant() : "NO TRACK";
        var cars = _cars.Count(c => c.IsSelected);
        HeaderTag.Text = $"{track} // {cars} CAR{(cars == 1 ? "" : "S")}";
        UpdateModShareSummary();
    }

    // ---------- modes ----------

    private void Mode_Click(object sender, RoutedEventArgs e)
    {
        _mode = sender == JoinModeButton ? Mode.Join : Mode.Host;
        ApplyMode();
    }

    private void ApplyMode()
    {
        var host = _mode == Mode.Host;
        if (_saved.JoinMode == host) // changed since it was saved
        {
            _saved.JoinMode = !host;
            SetupChanged();
        }
        HostModeButton.IsChecked = host;
        JoinModeButton.IsChecked = !host;
        SetupCard.Visibility = host ? Visibility.Visible : Visibility.Collapsed;
        JoinCard.Visibility = host ? Visibility.Collapsed : Visibility.Visible;
        ShareCard.Visibility = host ? Visibility.Visible : Visibility.Collapsed;
        ServerCard.Visibility = host ? Visibility.Collapsed : Visibility.Visible;
        PresetsButton.Visibility = host ? Visibility.Visible : Visibility.Collapsed;
        OpenFolderButton.Visibility = host ? Visibility.Visible : Visibility.Collapsed;
        LogTitle.Text = host ? "SERVER LOG" : "TUNNEL LOG";
        LogEmptyText.Text = host
            ? "AssettoServer is not running. Console output will stream here once started."
            : "Not connected. Tunnel messages will stream here.";
        UpdateHeader();
        if (host) SetHostState(_hosting ? HostState.Running : HostState.Offline);
        else SetJoinState(_joined ? JoinState.Connected : JoinState.Idle);
    }

    private void UpdateModeSwitch() => ModeSwitch.IsEnabled = !_busy && !_hosting && !_joined;

    private async void MainButton_Click(object sender, RoutedEventArgs e)
    {
        if (_cancel is not null)
        {
            if (sender == MainButton) CancelInProgress();
            return;
        }
        if (_busy) return;
        if (_mode == Mode.Host)
        {
            if (_hosting) await StopHostingAsync();
            else await StartHostingAsync();
        }
        else
        {
            if (_joined) await DisconnectAsync();
            else await ConnectAsync();
        }
    }

    // ---------- cancel ----------

    /// <summary>Turns the main button into Cancel (once the state is set to Starting or Connecting).</summary>
    private CancellationTokenSource BeginCancellable()
    {
        _cancelSince = Environment.TickCount64;
        return _cancel = new CancellationTokenSource();
    }

    private void ShowCancelButton(bool cancelling = false) =>
        SetMainButton(true, "", cancelling ? "Cancelling..." : "Cancel", enabled: !cancelling);

    private void CancelInProgress()
    {
        if (_cancel is not { IsCancellationRequested: false } cancel) return;
        // The second half of a double-click on Start or Connect is not a request to cancel.
        if (Environment.TickCount64 - _cancelSince < System.Windows.Forms.SystemInformation.DoubleClickTime) return;
        ShowCancelButton(cancelling: true);
        StatusDetail.Text = "Cancelling...";
        AppendLog("Cancelling...");
        cancel.Cancel(); // last: the cancelled work may resume right inside this call
    }

    // ---------- status bar ----------

    private enum HostState { Offline, Starting, Running }
    private enum JoinState { Idle, Connecting, Connected }

    private void SetStatus(string dot, string title, string tag, string tagBrush, string detail)
    {
        StatusDot.Fill = (Brush)FindResource(dot);
        StatusText.Text = title;
        StatusTag.Text = tag;
        StatusTag.Foreground = (Brush)FindResource(tagBrush);
        StatusDetail.Text = detail;
    }

    private void SetMainButton(bool danger, string icon, string text, bool enabled = true)
    {
        MainButton.Style = (Style)FindResource(danger ? "DangerButton" : "PrimaryButton");
        MainButtonIcon.Text = icon;
        MainButtonText.Text = text;
        MainButton.IsEnabled = enabled;
    }

    private void SetHostState(HostState state, string? detail = null)
    {
        UpdateDrivers(state);
        switch (state)
        {
            case HostState.Offline:
                SetStatus("Outline", "SERVER OFFLINE", "IDLE", "OnSurfaceVariant",
                    detail ?? "Set up your server on the left, then press Start.");
                SetMainButton(false, "", "Start");
                ShareRunning.Visibility = Visibility.Collapsed;
                ShareEmpty.Visibility = Visibility.Visible;
                JoinSelfButton.Visibility = Visibility.Collapsed;
                LogBadge.Text = "OFFLINE";
                LogBadge.Foreground = (Brush)FindResource("OnSurfaceVariant");
                break;
            case HostState.Starting:
                SetStatus("Primary", "STARTING", "BOOT", "Primary", detail ?? "Starting...");
                SetMainButton(false, "", "Start", enabled: false);
                LogBadge.Text = "LIVE";
                LogBadge.Foreground = (Brush)FindResource("Secondary");
                break;
            case HostState.Running:
                var friends = _tunnel.FriendCount;
                SetStatus("Secondary", "SERVER RUNNING", "ONLINE", "Secondary", detail ?? (_tunnel.IsHosting && !_tunnel.IsReady
                    ? "The join code isn't working right now. Starting the built-in tunnel again..."
                    : friends > 0
                    ? $"{friends} friend{(friends == 1 ? "" : "s")} connected through the tunnel."
                    : "Share your join code or a link below."));
                SetMainButton(true, "", "Stop");
                ShareRunning.Visibility = Visibility.Visible;
                ShareEmpty.Visibility = Visibility.Collapsed;
                JoinSelfButton.Visibility = Visibility.Visible;
                LogBadge.Text = "LIVE";
                LogBadge.Foreground = (Brush)FindResource("Secondary");
                break;
        }
        if (state == HostState.Starting && _cancel is not null) ShowCancelButton();
        ShareStartButton.IsEnabled = state == HostState.Offline;
        CheckSetup();
    }

    private void RefreshRunning()
    {
        if (_hosting && !_busy && _mode == Mode.Host) SetHostState(HostState.Running);
    }

    private void SetJoinState(JoinState state, string? detail = null)
    {
        switch (state)
        {
            case JoinState.Idle:
                SetStatus("Outline", "NOT CONNECTED", "IDLE", "OnSurfaceVariant",
                    detail ?? "Paste a join code, then press Connect.");
                SetMainButton(false, "", "Connect");
                ServerInfoPanel.Visibility = Visibility.Collapsed;
                ServerEmpty.Visibility = Visibility.Visible;
                OpenCmButton.Visibility = Visibility.Collapsed;
                LogBadge.Text = "OFFLINE";
                LogBadge.Foreground = (Brush)FindResource("OnSurfaceVariant");
                break;
            case JoinState.Connecting:
                SetStatus("Primary", "CONNECTING", "TUNNEL", "Primary", detail ?? "Connecting...");
                SetMainButton(false, "", "Connect", enabled: false);
                LogBadge.Text = "LIVE";
                LogBadge.Foreground = (Brush)FindResource("Secondary");
                break;
            case JoinState.Connected:
                SetStatus("Secondary", "CONNECTED", "ONLINE", "Secondary",
                    detail ?? "Connected through the built-in tunnel.");
                SetMainButton(true, "", "Disconnect");
                ServerInfoPanel.Visibility = Visibility.Visible;
                ServerEmpty.Visibility = Visibility.Collapsed;
                OpenCmButton.Visibility = Visibility.Visible;
                LogBadge.Text = "LIVE";
                LogBadge.Foreground = (Brush)FindResource("Secondary");
                break;
        }
        if (state == JoinState.Connecting && _cancel is not null) ShowCancelButton();
        CheckSetup(); // hides the hint about hosting
    }

    // ---------- hosting ----------

    private async Task StartHostingAsync()
    {
        if (CheckSetup() is { } unfinished) { ShowField(unfinished); return; }
        if (AskAboutUnpackedCars() is not { } allowUnpacked) return;
        if (CheckSetup() is { } noCarsLeft) { ShowField(noCarsLeft); return; }
        var track = (TrackInfo)TrackCombo.SelectedItem;
        var cars = _cars.Where(c => c.IsSelected).Select(c => c.Car).ToList();
        var slots = int.Parse(SlotsBox.Text);
        var minutes = int.Parse(MinutesBox.Text);

        var host = _saved.Host;
        host.ServerName = ServerNameBox.Text;
        host.Password = PasswordInput.Text.Trim();
        host.Slots = slots;
        host.SessionMinutes = minutes;
        _saved.AcPath = AcPathBox.Text;
        _saved.TrackId = track.Id;
        _saved.TrackLayout = track.Layout;
        _saved.CarIds = cars.Select(c => c.Id).ToList();
        _saved.TunnelEnabled = TunnelCheck.IsChecked == true;
        SettingsStore.Save(_saved);

        SetBusy(true);
        _starting = true;
        using var cancel = BeginCancellable();
        var ct = cancel.Token;
        SetupPanel.IsEnabled = false;
        SetHostState(HostState.Starting, "Preparing the server...");
        _share.Clear();
        var log = new Progress<string>(s => AppendLog(s));
        Task<PortMapResult>? mapTask = null;
        Task<string?>? tunnelTask = null;
        try
        {
            await Task.Run(() => ServerInstall.InstallAsync(log, ct), ct);
            ct.ThrowIfCancellationRequested();
            ServerInstall.LinkContent(_saved.AcPath);
            ConfigWriter.Write(ServerInstall.CfgDir, host, track, cars);
            ConfigWriter.AllowMissingCarData(ServerInstall.CfgDir, allowUnpacked);
            if (allowUnpacked)
                AppendLog("Cars without data.acd are allowed this time. The server can't check their physics.");
            var shared = ContentShare.WriteManifest(ServerInstall.CfgDir, _saved.AcPath, track, cars, _saved.ModShares,
                host.ContentPort, servedFromPc: _saved.TunnelEnabled);
            StartContentServer(host, shared);
            if (track.Pitboxes is { } pits && slots > pits)
                AppendLog($"The track has only {pits} pit boxes, so the server uses {pits} slots.");

            var ruleExists = await Task.Run(Firewall.RuleExists).WaitAsync(ct);
            ct.ThrowIfCancellationRequested();
            if (!ruleExists)
            {
                SetHostState(HostState.Starting, "Asking Windows to allow the server through the firewall...");
                AppendLog("Adding a Windows Firewall rule (Windows will ask for permission).");
                // Cancel only stops waiting: the Windows prompt can't be taken back.
                var added = await Task.Run(() => Firewall.AddRule(ServerInstall.ExePath)).WaitAsync(ct);
                ct.ThrowIfCancellationRequested();
                AppendLog(added
                    ? "Firewall rule added."
                    : "No firewall rule was added. Friends using the internet link may not be able to connect.");
            }

            AppendLog("Starting AssettoServer...");
            _stopRequested = false;
            _server.Start();
            _hosting = true;

            SetHostState(HostState.Starting, "Opening router ports (UPnP) and the built-in tunnel...");
            // Off the UI thread, so closing the window can wait for it and then remove the ports.
            mapTask = Task.Run(() => _ports.MapAsync(host.TcpUdpPort, host.HttpPort, TimeSpan.FromSeconds(6)));
            tunnelTask = _saved.TunnelEnabled ? StartTunnelHostAsync(host, ct) : Task.FromResult<string?>(null);
            await Task.WhenAll(mapTask, tunnelTask).WaitAsync(ct);
            // Cancel may have been pressed just as both finished. Nothing awaits between here and
            // Running, so after this check it can't be pressed any more.
            ct.ThrowIfCancellationRequested();
            var map = await mapTask;
            var tunnelError = await tunnelTask;
            AppendLog(map.Message);

            if (_server.IsRunning)
            {
                _cancel = null;
                ShowShareInfo(map, host, tunnelError);
                SetHostState(HostState.Running);
                HostingChanged();
            }
            else
            {
                _cancel = null;
                SetHostState(HostState.Starting, "Stopping...");
                AppendLog("AssettoServer stopped while starting. Check the log above for the reason.");
                await AbortStartAsync(mapTask, tunnelTask);
                SetHostState(HostState.Offline, "The server stopped on its own. The log shows why.");
            }
        }
        catch (Exception) when (ct.IsCancellationRequested)
        {
            await AbortStartAsync(mapTask, tunnelTask);
            AppendLog("Start cancelled.");
            SetHostState(HostState.Offline);
        }
        catch (Exception ex)
        {
            _cancel = null;
            SetHostState(HostState.Starting, "Stopping...");
            AppendLog("Error: " + ex.Message);
            OpenLogOnFailure();
            Warn(ex.Message);
            await AbortStartAsync(mapTask, tunnelTask);
            SetHostState(HostState.Offline);
        }
        finally
        {
            _cancel = null;
            _starting = false;
            SetBusy(false);
            CheckSetup();
        }
    }

    /// <summary>
    /// AssettoServer stops at startup when a car has no data.acd, so ask first what to do with such cars.
    /// </summary>
    /// <returns>Whether to allow them, or null when the user cancelled.</returns>
    private bool? AskAboutUnpackedCars()
    {
        var unpacked = _cars.Where(c => c.IsSelected && !ContentScanner.HasPackedData(AcPathBox.Text, c.Id)).ToList();
        if (unpacked.Count == 0) return false;

        var names = string.Join("\n", unpacked.Take(10).Select(c => $"  \u2022 {c.Name} ({c.Id})"));
        if (unpacked.Count > 10) names += $"\n  and {unpacked.Count - 10} more";
        var one = unpacked.Count == 1;
        var text = $"{(one ? "This car has" : "These cars have")} no data.acd file, so the server can't check that " +
            $"everyone uses the same physics:\n\n{names}\n\n" +
            $"Allow {(one ? "it" : "them")} anyway? Players could then drive {(one ? "it" : "them")} with changed physics. " +
            "That is usually fine with friends.\n\n" +
            $"Yes: start with {(one ? "this car" : "these cars")}\n" +
            $"No: take {(one ? "it" : "them")} off the list and start without {(one ? "it" : "them")}\n" +
            "Cancel: don't start";

        SetBusy(true); // an invite must not switch to Join meanwhile
        MessageBoxResult answer;
        try
        {
            answer = MessageBox.Show(this, text, "AC Host", MessageBoxButton.YesNoCancel, MessageBoxImage.Warning,
                MessageBoxResult.Cancel);
        }
        finally { SetBusy(false); }

        if (answer == MessageBoxResult.Yes) return true;
        if (answer != MessageBoxResult.No) return null;
        foreach (var c in unpacked) c.IsSelected = false;
        UpdateCarCount();
        _carView?.Refresh();
        AppendLog($"Taken off the car list (no data.acd): {string.Join(", ", unpacked.Select(c => c.Name))}.");
        return false;
    }

    /// <summary>Undoes a start that failed or was cancelled, however far it got.</summary>
    private async Task AbortStartAsync(Task? mapTask, Task? tunnelTask)
    {
        _stopRequested = true;
        _server.Stop();
        // Neither can be interrupted halfway: let them finish, so everything they opened gets closed.
        await Task.WhenAll(mapTask ?? Task.CompletedTask, tunnelTask ?? Task.CompletedTask)
            .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
        await StopTunnelHostAsync();
        if (mapTask is not null) await _ports.UnmapAsync();
        _hosting = false;
        SetupPanel.IsEnabled = true;
        _share.Clear();
    }

    /// <returns>null when the tunnel is up, otherwise the reason it isn't.</returns>
    private async Task<string?> StartTunnelHostAsync(HostSettings host, CancellationToken ct)
    {
        try
        {
            await _tunnel.StartAsync(ct);
            ct.ThrowIfCancellationRequested();
            await _tunnel.StartHostAsync(host.HttpPort, host.TcpUdpPort, _contentServer is null ? 0 : host.ContentPort);
            return null;
        }
        catch (Exception ex) when (ct.IsCancellationRequested)
        {
            return ex.Message;
        }
        catch (Exception ex)
        {
            AppendLog("Built-in tunnel unavailable: " + ex.Message);
            return ex.Message;
        }
    }

    private async Task StopTunnelHostAsync()
    {
        await _tunnel.StopHostAsync();
        _contentServer?.Dispose();
        _contentServer = null;
    }

    /// <summary>Serves the mods the host chose to share from this PC (friends download them through the tunnel).</summary>
    private void StartContentServer(HostSettings host, List<SharedItem> shared)
    {
        _contentServer?.Dispose();
        _contentServer = null;
        if (shared.Count == 0) return;
        var server = new ContentServer(host.ContentPort, shared);
        server.Log += s => Dispatcher.BeginInvoke(() => AppendLog(s));
        try
        {
            server.Start();
        }
        catch (Exception ex)
        {
            AppendLog(ex.Message);
            return;
        }
        _contentServer = server;
        AppendLog($"Sharing {shared.Count} mod{(shared.Count == 1 ? "" : "s")} from this PC. " +
                  "Friends who join with the code and miss them get Install in Content Manager.");
        server.PrepareInBackground();
    }

    private async Task StopHostingAsync()
    {
        SetBusy(true);
        SetHostState(HostState.Starting, "Stopping...");
        _stopRequested = true;
        _server.Stop();
        await StopTunnelHostAsync();
        await _ports.UnmapAsync();
        AppendLog("Server stopped, tunnel closed and router ports released.");
        _hosting = false;
        SetupPanel.IsEnabled = true;
        _share.Clear();
        PasswordNote.Visibility = Visibility.Collapsed;
        SetBusy(false);
        SetHostState(HostState.Offline);
        HostingChanged();
    }

    private async void OnServerExited(int code)
    {
        if (_stopRequested) return;
        AppendLog($"AssettoServer exited (code {code}). Check the log above for the reason.");
        OpenLogOnFailure();
        if (_starting) return; // StartHostingAsync notices and cleans up
        _hosting = false;
        await StopTunnelHostAsync();
        _ = _ports.UnmapAsync();
        SetupPanel.IsEnabled = true;
        _share.Clear();
        UpdateModeSwitch();
        HostingChanged();
        if (_mode == Mode.Host) SetHostState(HostState.Offline, "The server stopped on its own. The log shows why.");
    }

    private void ShowShareInfo(PortMapResult map, HostSettings host, string? tunnelError)
    {
        _share.Clear();
        _otherShare.Clear();
        var port = host.HttpPort;
        var pw = host.Password.Length > 0 ? $" Password: {host.Password}" : "";

        if (_tunnel.IsHosting)
        {
            var code = ZtService.FormatCode(_tunnel.NodeId);
            _share.Add(new CodeEntry(code,
                $"Join my Assetto Corsa server: open AC Host, choose JOIN and paste the code {code}.{pw}",
                "Friends open AC Host, choose JOIN and paste this code. Works even when your ports are closed."));
        }
        else if (_saved.TunnelEnabled)
        {
            _share.Add(new ProblemEntry("Join code", "not available", "The built-in tunnel could not start: " + tunnelError,
                "Friends can still use the internet or VPN address below."));
        }

        if (map.Success && map.ExternalIp is { } ext)
            _otherShare.Add(Address("Internet", ext, port, host.Password, "Works for friends anywhere. Ports were opened with UPnP."));
        else
            _otherShare.Add(new ProblemEntry("Internet", "not available", map.Message,
                $"Fix: use the join code above, or all of you join the same Radmin VPN network (free) and use the VPN " +
                $"address, or forward TCP+UDP {host.TcpUdpPort} and TCP {port} to this PC on your router."));

        var locals = LocalAddresses.Get();
        foreach (var vpn in locals.Where(a => a.Kind == AddressKind.Vpn))
            _otherShare.Add(Address(vpn.Label, vpn.Ip, port, host.Password, "For friends in the same VPN network."));
        foreach (var lan in locals.Where(a => a.Kind == AddressKind.Lan))
            _otherShare.Add(Address(lan.Label, lan.Ip, port, host.Password, "Only for people on your own Wi-Fi or LAN."));
        // Without a join code these are the only way in, so don't hide them.
        ShowOtherWays(!_tunnel.IsHosting);

        PasswordNote.Visibility = host.Password.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        PasswordNote.Text = $"Password: {host.Password}. It's already in the links and the invite text; friends who type the address by hand need it.";
    }

    private static AddressEntry Address(string label, IPAddress ip, int port, string password, string note) =>
        new(label, $"{ip}:{port}", LocalAddresses.ShareLink(ip, port, password), note);

    // ---------- joining ----------

    private void JoinCodeBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && !_joined && !_busy) MainButton_Click(sender, e);
    }

    private void JoinPasswordBox_TextChanged(object sender, TextChangedEventArgs e) =>
        _joinPasswordCode = ZtService.TryParseCode(JoinCodeBox.Text, out var id) ? ZtService.FormatCode(id) : null;

    private async Task ConnectAsync()
    {
        if (!ZtService.TryParseCode(JoinCodeBox.Text, out var hostId))
        {
            Warn("A join code looks like 8FDDB-95969 (10 letters and digits). Ask your friend to copy it again.");
            return;
        }
        var code = ZtService.FormatCode(hostId);
        // A password typed for another host must not reach this one.
        if (_joinPasswordCode is not null && _joinPasswordCode != code) JoinPasswordBox.Clear();
        _saved.LastJoinCode = code;
        _saved.LastJoinPassword = JoinPasswordBox.Text.Trim();
        SettingsStore.Save(_saved);

        SetBusy(true);
        using var cancel = BeginCancellable();
        var ct = cancel.Token;
        JoinCodeBox.IsEnabled = false;
        try
        {
            SetJoinState(JoinState.Connecting, "Starting the built-in tunnel...");
            await _tunnel.StartAsync(ct);
            ct.ThrowIfCancellationRequested();
            if (hostId == _tunnel.NodeId)
                throw new InvalidOperationException("That's this PC's own join code. Use Join myself in Host mode instead.");

            var defaults = new HostSettings();
            await _tunnel.StartJoinAsync(hostId, defaults.HttpPort, defaults.TcpUdpPort, defaults.ContentPort);

            SetJoinState(JoinState.Connecting, $"Looking for {ZtService.FormatCode(hostId)}. This can take up to a minute the first time...");
            AppendLog($"Connecting to {ZtService.FormatCode(hostId)} through the tunnel...");
            var info = await TunnelJoin.ProbeAsync(defaults.HttpPort, TimeSpan.FromSeconds(75), ct);
            ct.ThrowIfCancellationRequested(); // Cancel pressed just as the host answered
            _cancel = null;
            ShowServerInfo(info);
            AppendLog($"Connected: {info.Name} on {info.Track}.");
            _joined = true;
            SetJoinState(JoinState.Connected, $"Connected to {CleanName(info.Name)} through the built-in tunnel.");
            _joinTicks = 0;
            _joinTimer.Start();
            // Let the host know who joined, so both can add each other as friends.
            _tunnel.SayHi(hostId);
        }
        catch (Exception) when (ct.IsCancellationRequested)
        {
            await _tunnel.StopJoinAsync();
            AppendLog("Connecting cancelled.");
            SetJoinState(JoinState.Idle);
        }
        catch (Exception ex)
        {
            _cancel = null;
            AppendLog("Could not connect: " + ex.Message);
            OpenLogOnFailure();
            await _tunnel.StopJoinAsync();
            SetJoinState(JoinState.Idle, ex.Message);
        }
        finally
        {
            _cancel = null;
            JoinCodeBox.IsEnabled = !_joined;
            SetBusy(false);
        }
    }

    private async Task DisconnectAsync()
    {
        SetBusy(true);
        _joinTimer.Stop();
        await _tunnel.StopJoinAsync();
        _joined = false;
        AppendLog("Disconnected.");
        JoinCodeBox.IsEnabled = true;
        SetBusy(false);
        SetJoinState(JoinState.Idle);
    }

    private void ShowServerInfo(ServerInfo info)
    {
        ServerNameText.Text = CleanName(info.Name);
        ServerTrackText.Text = info.Track.ToUpperInvariant();
        ServerPlayersText.Text = $"{info.Clients}/{info.MaxClients} DRIVERS";
    }

    /// <summary>AssettoServer appends "ℹ8081" (its details port) to the name.</summary>
    private static string CleanName(string name)
    {
        var i = name.IndexOf('ℹ');
        return (i > 0 ? name[..i] : name).Trim();
    }

    /// <summary>Every 2 s: lobby ping through the tunnel; every 10 s: refresh player count.</summary>
    private async Task JoinTickAsync()
    {
        if (!_joined) return;
        var defaults = new HostSettings();
        var ms = await Task.Run(() => LobbyPing(defaults.TcpUdpPort));
        ServerPingText.Text = ms is { } v ? $"PING {v:F0} MS" : "PING —";

        if (++_joinTicks % 5 == 0)
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                ShowServerInfo(await TunnelJoin.ProbeAsync(defaults.HttpPort, TimeSpan.FromSeconds(6), cts.Token));
            }
            catch (Exception) { ServerPlayersText.Text = "NO ANSWER"; }
        }
    }

    /// <summary>AC lobby check (0xC8) over UDP through the tunnel; the server answers with its HTTP port.</summary>
    private static double? LobbyPing(int port)
    {
        try
        {
            using var udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            udp.Client.ReceiveTimeout = 1500;
            // The tunnel takes about 250 ms extra for the first packet of each new sender, which
            // says nothing about the connection while driving. So only the second one counts.
            double? ms = null;
            for (var i = 0; i < 2; i++)
            {
                var sw = Stopwatch.StartNew();
                udp.Send(new byte[] { 0xC8 }, 1, new IPEndPoint(IPAddress.Loopback, port));
                IPEndPoint? from = null;
                var reply = udp.Receive(ref from);
                ms = reply.Length > 0 && reply[0] == 0xC8 ? sw.Elapsed.TotalMilliseconds : null;
            }
            return ms;
        }
        catch (Exception) { return null; }
    }

    private void OpenCm_Click(object sender, RoutedEventArgs e)
    {
        // Read now, so a password typed after connecting counts too.
        var password = JoinPasswordBox.Text.Trim();
        _saved.LastJoinPassword = password;
        SettingsStore.Save(_saved);
        OpenShell(LocalAddresses.CmLink(IPAddress.Loopback, new HostSettings().HttpPort, password));
    }

    // ---------- share mods ----------

    /// <summary>The picked track and cars that are mods (Kunos content is never shared), and how many were left out.</summary>
    private (List<ModShareItem> Mods, int Kunos) PickedMods()
    {
        var mods = new List<ModShareItem>();
        var kunos = 0;
        if (TrackCombo.SelectedItem is TrackInfo t)
        {
            if (KunosContent.IsKunosTrack(t.Id)) kunos++;
            else mods.Add(ShareRow(ContentShare.Tracks, t.Id, t.Name));
        }
        foreach (var c in _cars.Where(c => c.IsSelected))
        {
            if (KunosContent.IsKunosCar(c.Id)) kunos++;
            else mods.Add(ShareRow(ContentShare.Cars, c.Id, c.Name));
        }
        return (mods, kunos);
    }

    private ModShareItem ShareRow(string kind, string id, string name)
    {
        var key = ContentShare.Key(kind, id);
        // A new row's ModShare is only kept if the host fills it in (see PruneModShares).
        if (!_saved.ModShares.TryGetValue(key, out var share)) _saved.ModShares[key] = share = new ModShare();
        return new ModShareItem(kind, id, name, share);
    }

    private void PruneModShares()
    {
        foreach (var key in _saved.ModShares.Where(kv => !kv.Value.FromPc && kv.Value.Url.Length == 0).Select(kv => kv.Key).ToList())
            _saved.ModShares.Remove(key);
    }

    private void UpdateModShareSummary()
    {
        // Not built yet (text events fire during InitializeComponent), or rows are being edited.
        if (ModShareSummary is null || ModShareOverlay is null || ModShareOverlay.Visibility == Visibility.Visible) return;
        var (mods, _) = PickedMods();
        PruneModShares();
        var shared = mods.Count(m => ContentShare.IsLink(m.Url) ||
                                     (ContentShare.PcSharingAvailable && m.FromPc && TunnelCheck.IsChecked == true));
        ModShareSummary.Text = mods.Count == 0
            ? "No mods picked. Kunos cars and tracks come from Steam."
            : shared == 0
                ? $"Friends missing one of your {mods.Count} mod{(mods.Count == 1 ? "" : "s")} can't install it from here yet."
                : $"{shared} of {mods.Count} mod{(mods.Count == 1 ? "" : "s")} can be installed by friends who miss them.";
    }

    private void TunnelCheck_Changed(object sender, RoutedEventArgs e)
    {
        UpdateModShareSummary();
        SetupChanged();
    }

    private void OpenModShare_Click(object sender, RoutedEventArgs e)
    {
        var (mods, kunos) = PickedMods();
        ModShareList.ItemsSource = mods;
        ModShareEmpty.Visibility = mods.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ModShareAllButton.Visibility = ContentShare.PcSharingAvailable && mods.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        ModShareHint.Margin = new Thickness(0, 0, ModShareAllButton.Visibility == Visibility.Visible ? 140 : 0, 0);
        ModShareHint.Text = !ContentShare.PcSharingAvailable
            ? "Make one pack for all the mods, or paste a link for each. Sharing straight from your PC is off for now: it crashed AC Host."
            : TunnelCheck.IsChecked == true
                ? "From my PC: friends download through the tunnel, at your upload speed. A link wins when both are set."
                : "Share from my PC needs the built-in tunnel, which is off. Only download links are used.";
        ModPackCard.Visibility = mods.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (!_packing) ModPackStatus.Text = "";
        var urls = mods.Select(m => m.Url).Distinct().ToList();
        ModPackLinkBox.Text = mods.Count > 1 && urls.Count == 1 ? urls[0] : "";
        ModShareKunos.Text = kunos == 0 ? ""
            : $"{kunos} Kunos {(kunos == 1 ? "item is" : "items are")} not listed: friends need {(kunos == 1 ? "it" : "them")} from Steam.";
        ModShareOverlay.Visibility = Visibility.Visible;
    }

    private void ModShareAll_Click(object sender, RoutedEventArgs e)
    {
        if (ModShareList.ItemsSource is not List<ModShareItem> mods) return;
        var on = !mods.All(m => m.FromPc);
        foreach (var m in mods) m.FromPc = on;
        ModShareList.ItemsSource = null; // rows don't raise change events; rebind to show the ticks
        ModShareList.ItemsSource = mods;
    }

    private bool _packing;

    private async void MakeModPack_Click(object sender, RoutedEventArgs e)
    {
        if (_packing || ModShareList.ItemsSource is not List<ModShareItem> { Count: > 0 } mods) return;
        var track = TrackCombo.SelectedItem as TrackInfo;
        var dialog = new SaveFileDialog
        {
            Title = "Save the mod pack",
            Filter = "Zip file (*.zip)|*.zip",
            FileName = ModPack.DefaultFileName(track?.Name ?? ""),
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
        };
        if (dialog.ShowDialog(this) != true) return;

        var items = mods.Select(m => (m.Kind, m.Id, m.Name)).ToList();
        if (_saved.AcPath is not { } acPath) { Warn("Pick your assettocorsa folder first."); return; }
        var path = dialog.FileName;
        var done = 0;
        var progress = new Progress<string>(name =>
            ModPackStatus.Text = $"Packing {name} ({++done} of {items.Count})...");
        _packing = true;
        ModPackButton.IsEnabled = false;
        try
        {
            var size = await Task.Run(() => ModPack.Create(path, acPath, items, progress));
            ModPackStatus.Text = $"Saved {Path.GetFileName(path)} ({size / (double)(1L << 20):F0} MB). Upload it, then paste its link below.";
            AppendLog($"Mod pack saved to {path}.");
            try { Process.Start("explorer.exe", $"/select,\"{path}\""); } catch (Exception) { }
        }
        catch (Exception ex)
        {
            ModPackStatus.Text = "";
            Warn($"Couldn't make the pack: {ex.Message}");
        }
        finally
        {
            _packing = false;
            ModPackButton.IsEnabled = true;
        }
    }

    private void UseModPackLink_Click(object sender, RoutedEventArgs e)
    {
        if (ModShareList.ItemsSource is not List<ModShareItem> mods) return;
        var link = ModPackLinkBox.Text.Trim();
        if (!ContentShare.IsLink(link)) { Warn("Paste a link that starts with http:// or https://."); return; }
        foreach (var m in mods) m.Url = link;
        ModShareList.ItemsSource = null; // rows don't raise change events; rebind to show the links
        ModShareList.ItemsSource = mods;
        ModPackStatus.Text = $"All {mods.Count} mod{(mods.Count == 1 ? "" : "s")} use the pack's link.";
    }

    private void CloseModShare_Click(object sender, RoutedEventArgs e)
    {
        // Push a link that is still being typed into its row before reading the rows.
        if (Keyboard.FocusedElement is TextBox box) box.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        var bad = (ModShareList.ItemsSource as List<ModShareItem> ?? new())
            .Where(m => m.Url.Length > 0 && !ContentShare.IsLink(m.Url)).Select(m => m.Name).ToList();
        ModShareOverlay.Visibility = Visibility.Collapsed;
        PruneModShares();
        SettingsStore.Save(_saved);
        UpdateModShareSummary();
        if (bad.Count > 0)
            Warn($"These links don't start with http:// or https://, so they're ignored: {string.Join(", ", bad)}.");
    }

    // ---------- presets ----------

    private void OpenPresets_Click(object sender, RoutedEventArgs e)
    {
        // Also while starting: a preset would change the settings the start is using.
        if (_hosting || _starting) { Warn("Stop the server before loading a preset."); return; }
        RefreshPresets();
        PresetNameBox.Text = _saved.ActivePreset ?? "";
        PresetsOverlay.Visibility = Visibility.Visible;
    }

    private void ClosePresets_Click(object sender, RoutedEventArgs e) => PresetsOverlay.Visibility = Visibility.Collapsed;

    private void RefreshPresets()
    {
        PresetList.ItemsSource = _saved.Presets.Select(p => new PresetView(p, p.Name == _saved.ActivePreset)).ToList();
        PresetsEmpty.Visibility = _saved.Presets.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void PresetNameBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) SavePreset_Click(sender, e);
    }

    private void SavePreset_Click(object sender, RoutedEventArgs e)
    {
        var name = PresetNameBox.Text.Trim();
        if (name.Length == 0) { Warn("Give the preset a name."); return; }
        if (TrackCombo.SelectedItem is not TrackInfo track) { Warn("Pick a track first."); return; }
        var cars = _cars.Where(c => c.IsSelected).ToList();
        if (cars.Count == 0) { Warn("Pick at least one car."); return; }

        var preset = new Preset
        {
            Name = name,
            ServerName = ServerNameBox.Text,
            Password = PasswordInput.Text.Trim(),
            TrackId = track.Id,
            TrackLayout = track.Layout,
            TrackName = track.Name,
            CarIds = cars.Select(c => c.Id).ToList(),
            CarNames = cars.Select(c => c.Name).ToList(),
            Slots = int.TryParse(SlotsBox.Text, out var s) ? s : 8,
            SessionMinutes = int.TryParse(MinutesBox.Text, out var m) ? m : 120,
        };
        _saved.Presets.RemoveAll(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        _saved.Presets.Insert(0, preset);
        _saved.ActivePreset = name;
        SettingsStore.Save(_saved);
        ShowPresetBadge(name);
        RefreshPresets();
        AppendLog($"Saved preset \"{name}\".");
    }

    private void Preset_Click(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not PresetView view) return;
        var p = view.Preset;
        ServerNameBox.Text = p.ServerName;
        PasswordInput.Text = p.Password;
        SlotsBox.Text = p.Slots.ToString();
        MinutesBox.Text = p.SessionMinutes.ToString();
        SelectTrack(p.TrackId, p.TrackLayout);
        var wanted = new HashSet<string>(p.CarIds, StringComparer.OrdinalIgnoreCase);
        foreach (var c in _cars) c.IsSelected = wanted.Contains(c.Id);
        _carView?.Refresh(); // for "Selected only"
        var missing = p.CarIds.Count(id => _cars.All(c => !string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase)));
        if (missing > 0) AppendLog($"{missing} car(s) from this preset are not installed any more.");
        if (TrackCombo.SelectedItem is null) AppendLog($"The preset's track ({p.TrackName}) is not installed.");
        UpdateCarCount();
        _saved.ActivePreset = p.Name;
        SettingsStore.Save(_saved);
        ShowPresetBadge(p.Name);
        PresetsOverlay.Visibility = Visibility.Collapsed;
    }

    private void DeletePreset_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not PresetView view) return;
        if (MessageBox.Show(this, $"Delete the preset \"{view.Preset.Name}\"?", "AC Host",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _saved.Presets.Remove(view.Preset);
        if (_saved.ActivePreset == view.Preset.Name)
        {
            _saved.ActivePreset = null;
            ShowPresetBadge(null);
        }
        SettingsStore.Save(_saved);
        RefreshPresets();
    }

    private void ShowPresetBadge(string? name)
    {
        PresetBadge.Visibility = string.IsNullOrEmpty(name) ? Visibility.Collapsed : Visibility.Visible;
        PresetBadgeText.Text = name ?? "";
    }

    // ---------- buttons ----------

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string text } button || text.Length == 0) return;
        Clipboard.SetText(text);
        AppendLog("Copied: " + HidePassword(text));
        // "Copied" feedback like the design: swap the label for a moment.
        if (button.Content is StackPanel { Children.Count: 2 } sp && sp.Children[1] is TextBlock label)
        {
            var original = label.Text;
            label.Text = "Copied";
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1400) };
            timer.Tick += (_, _) => { label.Text = original; timer.Stop(); };
            timer.Start();
        }
    }

    private void JoinSelf_Click(object sender, RoutedEventArgs e) =>
        OpenShell(LocalAddresses.CmLink(IPAddress.Loopback, _saved.Host.HttpPort, _saved.Host.Password));

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (Directory.Exists(ServerInstall.ServerDir)) OpenShell(ServerInstall.ServerDir);
        else AppendLog("The server is not installed yet; it is downloaded the first time you press Start.");
    }

    private void OpenShell(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
        // The exception message repeats the target, so hide the password in the whole line.
        catch (Exception ex) { AppendLog(HidePassword($"Could not open {target}: {ex.Message}")); }
    }

    /// <summary>For the log: masks the password in invite links (plainPassword=) and in the invite text.</summary>
    private static string HidePassword(string text) =>
        System.Text.RegularExpressions.Regex.Replace(text, @"(plainPassword=)[^&\s:'""]+|( Password: ).+", "$1$2***");

    // ---------- helpers ----------

    private void SetBusy(bool busy)
    {
        _busy = busy;
        UpdateModeSwitch();
    }

    private void AppendLog(string line, bool fromServer = false)
    {
        _log.Add(LogLine.Parse(line, fromServer));
        while (_log.Count > 1500) _log.RemoveAt(0);
        LogEmpty.Visibility = Visibility.Collapsed;
        LogList.ScrollIntoView(_log[^1]);
    }

    private void Warn(string message) =>
        MessageBox.Show(this, message, "AC Host", MessageBoxButton.OK, MessageBoxImage.Warning);
}
