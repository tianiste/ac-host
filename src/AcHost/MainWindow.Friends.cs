using System.Windows;
using System.Windows.Media;
using AcHost.Content;
using AcHost.Tunnel;

namespace AcHost;

/// <summary>Friends: presence, invites and "played with" over the built-in tunnel (see Tunnel/FriendLink.cs).</summary>
public partial class MainWindow
{
    private FriendLink? _friendLink;
    private string _myName = "Player";
    private volatile HostingInfo? _myHosting;
    private readonly Dictionary<ulong, string> _playedWith = new();
    private TrayIcon? _tray;
    private bool _quitting, _trayHintShown;
    private Action? _noticeAction;

    private async Task StartFriendsAsync()
    {
        _myName = await Task.Run(PlayerName.Read);
        UpdateMyName();
        try
        {
            await ZtService.EnsureStartedAsync(new Progress<string>(_ => { }));
            var link = new FriendLink(() => _myName, () => _myHosting);
            link.Log += s => Dispatcher.BeginInvoke(() => AppendLog(s));
            link.PresenceChanged += (id, p) => Dispatcher.BeginInvoke(() => OnPresence(id, p));
            link.PlayedWith += (id, name) => Dispatcher.BeginInvoke(() => OnPlayedWith(id, name));
            link.InviteReceived += (id, name, host) => Dispatcher.BeginInvoke(() => OnInvite(id, name, host));
            link.Start();
            _friendLink = link;
            foreach (var f in _saved.Friends)
                if (ZtService.TryParseCode(f.Code, out var id)) link.SetFriend(id, f.Name);
            FriendsStatusText.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            FriendsStatusText.Text = "Friends are unavailable because the built-in tunnel could not start: " + ex.Message;
            FriendsStatusText.Visibility = Visibility.Visible;
        }
        RefreshFriends();
    }

    private void UpdateMyName() =>
        MyNameText.Text = $"You appear as {_myName} (your Assetto Corsa online name). " +
                          "Friends are remembered on this PC; there's no account.";

    // ---------- events from the link ----------

    private void OnPresence(ulong id, Presence p)
    {
        var rec = FindFriend(id);
        if (rec is null) return;
        var changed = rec.Name != p.Name && p.Name.Length > 0;
        if (changed) rec.Name = p.Name;
        if (p.LastSeenUtc is { } seen && (rec.LastSeenUtc is null || seen - rec.LastSeenUtc.Value > TimeSpan.FromMinutes(5)))
        {
            rec.LastSeenUtc = seen;
            changed = true;
        }
        if (changed) SettingsStore.Save(_saved);
        RefreshFriends();
    }

    private void OnPlayedWith(ulong id, string name)
    {
        if (FindFriend(id) is not null) return;
        _playedWith[id] = name;
        RefreshFriends();
        ShowNotice($"You played with {name}", "Add them as a friend to see when they're online and invite them in one click.",
            "Add friend", () => AddFriend(id, name));
    }

    private void OnInvite(ulong id, string name, HostingInfo host)
    {
        var where = host.Track.Length > 0 ? $"{host.Server} on {host.Track}" : host.Server;
        AppendLog($"{name} invites you to {where}.");
        ShowNotice($"{name} invites you", where, "Join", () => _ = JoinFriendAsync(id));
        if (!IsVisible || WindowState == WindowState.Minimized)
            _tray?.Notify($"{name} invites you", $"{where}. Click to open AC Host.", ShowFromTray);
    }

    // ---------- drawer ----------

    private void OpenFriends_Click(object sender, RoutedEventArgs e)
    {
        StayInTrayCheck.IsChecked = _saved.StayInTray;
        RefreshFriends();
        FriendsOverlay.Visibility = Visibility.Visible;
    }

    private void CloseFriends_Click(object sender, RoutedEventArgs e) => FriendsOverlay.Visibility = Visibility.Collapsed;

    private void RefreshFriends()
    {
        Brush B(string key) => (Brush)FindResource(key);
        var canInvite = _hosting && _myHosting is not null;
        var views = new List<FriendView>();
        var online = 0;
        foreach (var f in _saved.Friends)
        {
            if (!ZtService.TryParseCode(f.Code, out var id)) continue;
            var p = _friendLink?.Get(id);
            if (p is { Online: true }) online++;
            var (status, dot) = p switch
            {
                { Online: true, Hosting: { } h } => ($"Hosting {h.Server}{(h.Track.Length > 0 ? " · " + h.Track : "")}", B("Primary")),
                { Online: true } => ("Online", B("Secondary")),
                _ when f.LastSeenUtc is { } seen => ($"Offline · last seen {Ago(seen)}", B("Outline")),
                _ => ("Offline, or hasn't added you back yet", B("Outline")),
            };
            views.Add(new FriendView(id, f.Name, f.Code, status, dot,
                CanInvite: canInvite && p is { Online: true, Hosting: null },
                CanJoin: p is { Online: true, Hosting: not null } && !_hosting));
        }
        FriendList.ItemsSource = views.OrderByDescending(v => v.CanJoin).ThenByDescending(v => v.Dot == B("Secondary"))
            .ThenBy(v => v.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        FriendsEmpty.Visibility = views.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        PlayedList.ItemsSource = _playedWith.Select(kv => new PlayedView(kv.Key, kv.Value)).ToList();
        PlayedSection.Visibility = _playedWith.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        FriendsBadge.Visibility = online > 0 ? Visibility.Visible : Visibility.Collapsed;
        FriendsBadgeText.Text = online.ToString();
        FriendsButton.ToolTip = online > 0 ? $"{online} friend{(online == 1 ? "" : "s")} online" : "Friends";
    }

    private static string Ago(DateTime utc)
    {
        var d = DateTime.UtcNow - utc;
        if (d < TimeSpan.FromMinutes(2)) return "just now";
        if (d < TimeSpan.FromHours(1)) return $"{(int)d.TotalMinutes} min ago";
        if (d < TimeSpan.FromDays(1)) return $"{(int)d.TotalHours} h ago";
        return $"{(int)d.TotalDays} d ago";
    }

    private FriendRecord? FindFriend(ulong id) => _saved.Friends.FirstOrDefault(f =>
        ZtService.TryParseCode(f.Code, out var fid) && fid == id);

    private void AddFriend_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is PlayedView p) AddFriend(p.Id, p.Name);
    }

    private void AddFriend(ulong id, string name)
    {
        if (FindFriend(id) is null)
        {
            _saved.Friends.Add(new FriendRecord { Code = ZtService.FormatCode(id), Name = name });
            SettingsStore.Save(_saved);
            _friendLink?.SetFriend(id, name);
            AppendLog($"Added {name} as a friend. They show as online once they add you too.");
        }
        _playedWith.Remove(id);
        RefreshFriends();
    }

    private void RemoveFriend_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not FriendView v) return;
        if (MessageBox.Show(this, $"Remove {v.Name} from your friends?", "AC Host",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _saved.Friends.RemoveAll(f => f.Code == v.Code);
        SettingsStore.Save(_saved);
        _friendLink?.RemoveFriend(v.Id);
        RefreshFriends();
    }

    private async void InviteFriend_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not FriendView v || _friendLink is null) return;
        if (sender is UIElement button) button.IsEnabled = false;
        AppendLog($"Inviting {v.Name}...");
        var ok = await _friendLink.InviteAsync(v.Id);
        AppendLog(ok ? $"{v.Name} got your invite." : $"{v.Name} didn't answer. They may have just gone offline.");
        if (sender is UIElement b) b.IsEnabled = true;
    }

    private async void JoinFriend_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is FriendView v) await JoinFriendAsync(v.Id);
    }

    private async Task JoinFriendAsync(ulong id)
    {
        ShowFromTray();
        FriendsOverlay.Visibility = Visibility.Collapsed;
        if (_busy) return;
        if (_hosting) { Warn("Stop your own server first, then join your friend."); return; }
        if (_joined) await DisconnectAsync();
        _mode = Mode.Join;
        ApplyMode();
        JoinCodeBox.Text = ZtService.FormatCode(id);
        await ConnectAsync();
    }

    /// <summary>Called when hosting starts or stops: tell friends and update the Invite buttons.</summary>
    private void HostingChanged()
    {
        _myHosting = _hosting && _tunnelHost is not null
            ? new HostingInfo(ServerNameBox.Text.Trim() is { Length: > 0 } n ? n : "AC Host server",
                TrackCombo.SelectedItem is TrackInfo t ? t.Name : "")
            : null;
        _friendLink?.Announce();
        RefreshFriends();
    }

    // ---------- notice ----------

    private void ShowNotice(string title, string text, string action, Action onAction)
    {
        NoticeTitle.Text = title;
        NoticeText.Text = text;
        NoticeActionText.Text = action;
        _noticeAction = onAction;
        NoticePanel.Visibility = Visibility.Visible;
    }

    private void NoticeAction_Click(object sender, RoutedEventArgs e)
    {
        NoticePanel.Visibility = Visibility.Collapsed;
        var action = _noticeAction;
        _noticeAction = null;
        action?.Invoke();
    }

    private void NoticeDismiss_Click(object sender, RoutedEventArgs e)
    {
        NoticePanel.Visibility = Visibility.Collapsed;
        _noticeAction = null;
    }

    // ---------- tray ----------

    private void StayInTray_Changed(object sender, RoutedEventArgs e)
    {
        _saved.StayInTray = StayInTrayCheck.IsChecked == true;
        SettingsStore.Save(_saved);
        UpdateTray();
    }

    private void UpdateTray()
    {
        if (_saved.StayInTray)
        {
            _tray ??= new TrayIcon(ShowFromTray, QuitFromTray);
            _tray.Visible = true;
        }
        else if (_tray is not null)
        {
            _tray.Dispose();
            _tray = null;
        }
    }

    public void ShowFromTray()
    {
        // WPF throws on Show() while the window is closing; it is already up for the question.
        if (_confirmingClose) { Activate(); return; }
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    private void QuitFromTray()
    {
        // Bring the window up first so the "stop the server?" question has somewhere to show.
        if (_hosting || _starting) ShowFromTray();
        _quitting = true;
        Close();
    }

    /// <returns>True when the window was hidden to the tray instead of closing.</returns>
    private bool HideToTray()
    {
        if (!_saved.StayInTray || _quitting || _sessionEnding || _tray is null) return false;
        Hide();
        if (!_trayHintShown)
        {
            _trayHintShown = true;
            _tray.Notify("AC Host is still running",
                _hosting ? "Your server keeps running. Use Quit in the tray menu to stop everything."
                         : "Friends can see you online and invite you. Use Quit in the tray menu to exit.");
        }
        return true;
    }
}
