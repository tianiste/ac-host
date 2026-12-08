using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using AcHost.Content;
using AcHost.Network;
using AcHost.Server;
using Microsoft.Win32;

namespace AcHost;

public sealed class CarItem : INotifyPropertyChanged
{
    private bool _isSelected;
    public CarItem(CarInfo car) => Car = car;
    public CarInfo Car { get; }
    public string Id => Car.Id;
    public string Name => Car.Name;

    public bool IsSelected
    {
        get => _isSelected;
        set { _isSelected = value; PropertyChanged?.Invoke(this, new(nameof(IsSelected))); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed record ShareEntry(string Label, string Address, string Link, string Note, Brush Dot)
{
    public Visibility ButtonsVisibility => Link.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
}

public partial class MainWindow : Window
{
    private readonly ObservableCollection<CarItem> _cars = new();
    private readonly ObservableCollection<ShareEntry> _share = new();
    private readonly ServerProcess _server = new();
    private readonly PortMapper _ports = new();
    private SavedSettings _saved = new();
    private ICollectionView? _carView;
    private bool _busy;
    private bool _stopRequested;

    public MainWindow()
    {
        InitializeComponent();
        ShareList.ItemsSource = _share;
        _server.Output += line => Dispatcher.BeginInvoke(() => AppendLog(line));
        _server.Exited += code => Dispatcher.BeginInvoke(() => OnServerExited(code));
    }

    // ---------- loading ----------

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        _saved = SettingsStore.Load();
        ServerNameBox.Text = _saved.Host.ServerName;
        PasswordInput.Text = _saved.Host.Password;
        SlotsBox.Text = _saved.Host.Slots.ToString();
        MinutesBox.Text = _saved.Host.SessionMinutes.ToString();

        var acPath = AcInstall.IsAcFolder(_saved.AcPath) ? _saved.AcPath : AcInstall.Find();
        if (acPath is null)
        {
            AppendLog("Assetto Corsa was not found automatically. Use Browse to pick its folder.");
            return;
        }
        await LoadContentAsync(acPath);
    }

    private async Task LoadContentAsync(string acPath)
    {
        AcPathBox.Text = acPath;
        SetupPanel.IsEnabled = false;
        AppendLog($"Reading cars and tracks from {acPath}...");
        try
        {
            var (cars, tracks) = await Task.Run(() =>
                (ContentScanner.ScanCars(acPath), ContentScanner.ScanTracks(acPath)));

            _cars.Clear();
            var wanted = new HashSet<string>(_saved.CarIds, StringComparer.OrdinalIgnoreCase);
            foreach (var c in cars) _cars.Add(new CarItem(c) { IsSelected = wanted.Contains(c.Id) });
            _carView = CollectionViewSource.GetDefaultView(_cars);
            _carView.Filter = FilterCar;
            CarList.ItemsSource = _carView;

            TrackCombo.ItemsSource = tracks;
            TrackCombo.SelectedItem = tracks.FirstOrDefault(t =>
                t.Id == _saved.TrackId && t.Layout == (_saved.TrackLayout ?? ""));

            AppendLog($"Found {cars.Count} cars and {tracks.Count} track layouts.");
            UpdateCarCount();
        }
        catch (Exception ex)
        {
            AppendLog("Could not read the game content: " + ex.Message);
        }
        finally
        {
            SetupPanel.IsEnabled = true;
        }
    }

    private async void BrowseAc_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Pick your assettocorsa folder" };
        if (dialog.ShowDialog(this) != true) return;
        if (!AcInstall.IsAcFolder(dialog.FolderName))
        {
            MessageBox.Show(this, "That folder has no content\\cars and content\\tracks. Pick the assettocorsa folder.",
                "AC Host", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        _saved.AcPath = dialog.FolderName;
        await LoadContentAsync(dialog.FolderName);
    }

    // ---------- car list ----------

    private bool FilterCar(object o)
    {
        var q = CarSearchBox.Text.Trim();
        if (q.Length == 0) return true;
        var c = (CarItem)o;
        return c.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || c.Id.Contains(q, StringComparison.OrdinalIgnoreCase);
    }

    private void CarSearchBox_TextChanged(object sender, TextChangedEventArgs e) => _carView?.Refresh();
    private void Car_Toggled(object sender, RoutedEventArgs e) => UpdateCarCount();

    private void UpdateCarCount()
    {
        var n = _cars.Count(c => c.IsSelected);
        CarCountText.Text = n == 0 ? "none selected" : $"{n} selected";
    }

    private void TrackCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        SlotsLabel.Text = TrackCombo.SelectedItem is TrackInfo { Pitboxes: { } p }
            ? $"Player slots (track max {p})"
            : "Player slots";
    }

    // ---------- hosting ----------

    private async void HostButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (_server.IsRunning) await StopAsync();
        else await StartAsync();
    }

    private async Task StartAsync()
    {
        if (TrackCombo.SelectedItem is not TrackInfo track)
        {
            Warn("Pick a track first.");
            return;
        }
        var cars = _cars.Where(c => c.IsSelected).Select(c => c.Car).ToList();
        if (cars.Count == 0)
        {
            Warn("Pick at least one car.");
            return;
        }
        if (!int.TryParse(SlotsBox.Text, out var slots) || slots < 1)
        {
            Warn("Player slots must be a number of 1 or more.");
            return;
        }
        if (!int.TryParse(MinutesBox.Text, out var minutes) || minutes < 5)
        {
            Warn("Session length must be at least 5 minutes.");
            return;
        }

        var host = _saved.Host;
        host.ServerName = ServerNameBox.Text;
        host.Password = PasswordInput.Text.Trim();
        host.Slots = slots;
        host.SessionMinutes = minutes;
        _saved.AcPath = AcPathBox.Text;
        _saved.TrackId = track.Id;
        _saved.TrackLayout = track.Layout;
        _saved.CarIds = cars.Select(c => c.Id).ToList();
        SettingsStore.Save(_saved);

        SetBusy(true, "Starting...");
        _share.Clear();
        var log = new Progress<string>(AppendLog);
        try
        {
            await ServerInstall.InstallAsync(log);
            ServerInstall.LinkContent(_saved.AcPath);
            ConfigWriter.Write(ServerInstall.CfgDir, host, track, cars);
            if (track.Pitboxes is { } pits && slots > pits)
                AppendLog($"The track has only {pits} pit boxes, so the server uses {pits} slots.");

            if (!Firewall.RuleExists())
            {
                StatusDetail.Text = "Asking Windows to allow the server through the firewall...";
                AppendLog("Adding a Windows Firewall rule (Windows will ask for permission).");
                if (Firewall.AddRule(ServerInstall.ExePath)) AppendLog("Firewall rule added.");
                else AppendLog("No firewall rule was added. Friends may not be able to connect.");
            }

            AppendLog("Starting AssettoServer...");
            _stopRequested = false;
            _server.Start();
            SetRunning(true);
            JoinSelfButton.IsEnabled = true;

            StatusDetail.Text = "Opening ports on your router (UPnP)...";
            var map = await _ports.MapAsync(host.TcpUdpPort, host.HttpPort, TimeSpan.FromSeconds(6));
            AppendLog(map.Message);
            if (_server.IsRunning) ShowShareInfo(map, host);
            else await _ports.UnmapAsync(); // it crashed while we were opening ports
        }
        catch (Exception ex)
        {
            AppendLog("Error: " + ex.Message);
            Warn(ex.Message);
            _stopRequested = true;
            _server.Stop();
            SetRunning(false);
        }
        finally
        {
            SetBusy(false, null);
        }
    }

    private async Task StopAsync()
    {
        SetBusy(true, "Stopping...");
        _stopRequested = true;
        _server.Stop();
        await _ports.UnmapAsync();
        AppendLog("Server stopped and router ports closed.");
        SetRunning(false);
        SetBusy(false, null);
    }

    private void OnServerExited(int code)
    {
        if (_stopRequested) return;
        AppendLog($"AssettoServer exited (code {code}). Check the log above for the reason.");
        _ = _ports.UnmapAsync();
        SetRunning(false);
        StatusDetail.Text = "The server stopped on its own. The log shows why.";
    }

    private void ShowShareInfo(PortMapResult map, HostSettings host)
    {
        _share.Clear();
        var port = host.HttpPort;
        var good = (Brush)FindResource("Good");
        var warn = (Brush)FindResource("Warn");

        if (map.Success && map.ExternalIp is { } ext)
            _share.Add(Entry("Internet", ext, port, "Works for friends anywhere. Ports were opened with UPnP.", good));
        else
            _share.Add(new ShareEntry("Internet", "not available", "",
                map.Message + " Fix: all of you join the same Radmin VPN network (free) and use the VPN address, " +
                $"or forward TCP+UDP {host.TcpUdpPort} and TCP {port} to this PC on your router.", warn));

        var locals = LocalAddresses.Get();
        foreach (var vpn in locals.Where(a => a.Kind == AddressKind.Vpn))
            _share.Add(Entry(vpn.Label, vpn.Ip, port, "For friends in the same VPN network.", good));
        foreach (var lan in locals.Where(a => a.Kind == AddressKind.Lan))
            _share.Add(Entry(lan.Label, lan.Ip, port, "Only for people on your own Wi-Fi or LAN.", good));

        PasswordNote.Visibility = host.Password.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        PasswordNote.Text = $"Password: {host.Password}. Send it to your friends separately; it is not in the link.";
    }

    private static ShareEntry Entry(string label, IPAddress ip, int port, string note, Brush dot) =>
        new(label, $"{ip}:{port}", LocalAddresses.ShareLink(ip, port), note, dot);

    // ---------- buttons ----------

    private void CopyLink_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string text } && text.Length > 0)
        {
            Clipboard.SetText(text);
            AppendLog("Copied: " + text);
        }
    }

    private void JoinSelf_Click(object sender, RoutedEventArgs e) =>
        OpenShell(LocalAddresses.CmLink(IPAddress.Loopback, _saved.Host.HttpPort));

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (Directory.Exists(ServerInstall.ServerDir)) OpenShell(ServerInstall.ServerDir);
        else AppendLog("The server is not installed yet; it is downloaded the first time you press Host.");
    }

    private void OpenShell(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
        catch (Exception ex) { AppendLog($"Could not open {target}: {ex.Message}"); }
    }

    // ---------- state ----------

    private void SetBusy(bool busy, string? detail)
    {
        _busy = busy;
        HostButton.IsEnabled = !busy;
        if (detail is not null) StatusDetail.Text = detail;
    }

    private void SetRunning(bool running)
    {
        SetupPanel.IsEnabled = !running;
        JoinSelfButton.IsEnabled = running;
        HostButton.Content = running ? "Stop" : "Host";
        StatusDot.Fill = (Brush)FindResource(running ? "Good" : "Muted");
        StatusText.Text = running ? "Server running" : "Not running";
        StatusDetail.Text = running
            ? "Share one of the links below with your friends."
            : "Pick a track and cars, then press Host.";
        if (!running)
        {
            _share.Clear();
            PasswordNote.Visibility = Visibility.Collapsed;
        }
    }

    private void AppendLog(string line)
    {
        LogBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {line}{Environment.NewLine}");
        if (LogBox.LineCount > 2000) LogBox.Text = LogBox.Text[(LogBox.Text.Length / 2)..];
        LogBox.ScrollToEnd();
    }

    private void Warn(string message) =>
        MessageBox.Show(this, message, "AC Host", MessageBoxButton.OK, MessageBoxImage.Warning);

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        _stopRequested = true;
        _server.Stop();
        // Run off the UI thread so the awaits inside cannot deadlock on this blocked thread.
        try { Task.Run(_ports.UnmapAsync).Wait(TimeSpan.FromSeconds(3)); } catch (Exception) { }
    }
}
