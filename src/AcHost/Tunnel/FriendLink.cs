using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AcHost.Tunnel;

/// <summary>What a hosting friend is running, sent with presence and invites.</summary>
public sealed record HostingInfo(string Server, string Track);

/// <summary>A friend's last known state. Online means we heard from them recently.</summary>
public sealed record Presence(string Name, bool Online, HostingInfo? Hosting, DateTime? LastSeenUtc);

/// <summary>
/// Friends without accounts: a friend is a ZeroTier node id (the join code), shown with their AC name.
/// Small JSON datagrams on one tunnel port carry presence ("hello"), "played together" ("hi"),
/// invites and "bye". The sender is taken from the tunnel address, which ZeroTier authenticates, never
/// from the message. Presence and invites are only answered/accepted for friends in our own list,
/// so a friend shows online only once both sides added each other.
/// </summary>
public sealed class FriendLink : IDisposable
{
    public const int Port = 9613;
    private static readonly TimeSpan HelloEvery = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan OnlineFor = TimeSpan.FromSeconds(50);

    private readonly Func<string> _myName;
    private readonly Func<HostingInfo?> _myHosting;
    private readonly ConcurrentDictionary<ulong, State> _friends = new();
    private readonly CancellationTokenSource _stop = new();
    private ZtSocket? _socket;
    private Thread? _thread;

    private sealed class State
    {
        public string Name = "";
        public DateTime? LastSeenUtc;
        public HostingInfo? Hosting;
        public bool WasOnline;
    }

    public FriendLink(Func<string> myName, Func<HostingInfo?> myHosting)
    {
        _myName = myName;
        _myHosting = myHosting;
    }

    /// <summary>Presence of a friend changed (online, offline, hosting, name).</summary>
    public event Action<ulong, Presence>? PresenceChanged;
    /// <summary>Someone joined our server, or we joined theirs: offer to add them.</summary>
    public event Action<ulong, string>? PlayedWith;
    /// <summary>A friend invites us to the server they are hosting.</summary>
    public event Action<ulong, string, HostingInfo>? InviteReceived;
    public event Action<string>? Log;

    /// <summary>Opens the port. ZtService must be started.</summary>
    public void Start()
    {
        var s = ZtSocket.Udp();
        s.Bind(Port);
        _socket = s;
        _thread = new Thread(Loop) { IsBackground = true, Name = "friends" };
        _thread.Start();
    }

    public void SetFriend(ulong id, string name)
    {
        var st = _friends.GetOrAdd(id, _ => new State());
        if (st.Name.Length == 0) st.Name = name;
        Send(id, Hello(ack: false));
    }

    public void RemoveFriend(ulong id) => _friends.TryRemove(id, out _);

    public Presence? Get(ulong id) => _friends.TryGetValue(id, out var st) ? ToPresence(st) : null;

    /// <summary>Tell all friends right away, e.g. after starting or stopping a server.</summary>
    public void Announce()
    {
        foreach (var id in _friends.Keys) Send(id, Hello(ack: false));
    }

    /// <summary>After joining a friend's server through the tunnel: let them know who we are.</summary>
    public async Task SayHiAsync(ulong hostId)
    {
        var reply = await SendReliableAsync(hostId, new Msg { T = "hi", Name = _myName() }, TimeSpan.FromSeconds(60));
        if (reply is not null && Clean(reply.Name) is { } name)
        {
            if (_friends.TryGetValue(hostId, out var friend)) Seen(hostId, friend, name, friend.Hosting);
            else PlayedWith?.Invoke(hostId, name);
        }
    }

    /// <summary>Invites a friend to our server. False if we aren't hosting or they didn't answer.</summary>
    public async Task<bool> InviteAsync(ulong id)
    {
        var hosting = _myHosting();
        if (hosting is null || !_friends.ContainsKey(id)) return false;
        return await SendReliableAsync(id, new Msg { T = "invite", Name = _myName(), Host = hosting }, TimeSpan.FromSeconds(15)) is not null;
    }

    // The first datagram to a peer is often dropped while ZeroTier finds the path, so "hi" and
    // invites are repeated until the other side acknowledges them.
    private readonly ConcurrentDictionary<int, (ulong To, TaskCompletionSource<Msg> Reply)> _pending = new();
    private readonly Queue<(ulong, int)> _recentIds = new();
    private readonly HashSet<(ulong, int)> _seenIds = new();

    private async Task<Msg?> SendReliableAsync(ulong to, Msg msg, TimeSpan timeout)
    {
        msg.Id = Random.Shared.Next(1, int.MaxValue);
        var tcs = new TaskCompletionSource<Msg>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[msg.Id] = (to, tcs);
        try
        {
            var deadline = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < deadline && !_stop.IsCancellationRequested)
            {
                Send(to, msg);
                if (await Task.WhenAny(tcs.Task, Task.Delay(1500)) == tcs.Task) return tcs.Task.Result;
            }
            return null;
        }
        finally
        {
            _pending.TryRemove(msg.Id, out _);
        }
    }

    /// <summary>True the first time a message id from this sender is seen (retries repeat it).</summary>
    private bool FirstTime(ulong from, int id)
    {
        lock (_seenIds)
        {
            if (!_seenIds.Add((from, id))) return false;
            _recentIds.Enqueue((from, id));
            if (_recentIds.Count > 256) _seenIds.Remove(_recentIds.Dequeue());
            return true;
        }
    }

    // ---------- loop ----------

    private void Loop()
    {
        var buf = new byte[2048];
        var nextHello = DateTime.UtcNow;
        while (!_stop.IsCancellationRequested && _socket is { IsClosed: false } s)
        {
            try
            {
                if (DateTime.UtcNow >= nextHello)
                {
                    nextHello = DateTime.UtcNow + HelloEvery;
                    Announce();
                    CheckTimeouts();
                }
                if (!s.WaitReadable(500)) continue;
                while (true)
                {
                    var n = s.TryReceiveFrom(buf, out var from);
                    if (n <= 0 || from is null) break;
                    if (NodeOf(from.Address) is { } id && id != ZtService.NodeId) Handle(id, buf.AsSpan(0, n));
                }
            }
            catch (Exception ex) when (!_stop.IsCancellationRequested)
            {
                Log?.Invoke("Friends: " + ex.Message);
                Thread.Sleep(1000);
            }
        }
    }

    private void Handle(ulong id, ReadOnlySpan<byte> data)
    {
        Msg? msg;
        try { msg = JsonSerializer.Deserialize<Msg>(data, Json); }
        catch (JsonException) { return; }
        if (msg is null || msg.V != 1) return;
        var name = Clean(msg.Name);
        _friends.TryGetValue(id, out var friend);

        switch (msg.T)
        {
            case "ack":
                if (_pending.TryGetValue(msg.Id, out var p) && p.To == id) p.Reply.TrySetResult(msg);
                break;
            case "hi":
                // Played together: the ack carries our name back, so both sides can add each other.
                Send(id, new Msg { T = "ack", Id = msg.Id, Name = _myName() });
                if (!FirstTime(id, msg.Id)) break;
                if (friend is null && name is not null) PlayedWith?.Invoke(id, name);
                if (friend is not null) Seen(id, friend, name, friend.Hosting);
                break;
            case "hello" when friend is not null:
                if (!msg.Ack) Send(id, Hello(ack: true));
                Seen(id, friend, name, msg.Host);
                break;
            case "invite" when friend is not null && msg.Host is not null:
                Send(id, new Msg { T = "ack", Id = msg.Id, Name = _myName() });
                if (!FirstTime(id, msg.Id)) break;
                Seen(id, friend, name, msg.Host);
                InviteReceived?.Invoke(id, friend.Name, msg.Host);
                break;
            case "bye" when friend is not null:
                friend.LastSeenUtc = DateTime.UtcNow - OnlineFor;
                friend.Hosting = null;
                Notify(id, friend);
                break;
        }
    }

    private void Seen(ulong id, State st, string? name, HostingInfo? hosting)
    {
        st.LastSeenUtc = DateTime.UtcNow;
        if (name is not null) st.Name = name;
        st.Hosting = hosting;
        Notify(id, st);
    }

    private void CheckTimeouts()
    {
        foreach (var (id, st) in _friends)
            if (st.WasOnline && !IsOnline(st)) { st.Hosting = null; Notify(id, st); }
    }

    private void Notify(ulong id, State st)
    {
        st.WasOnline = IsOnline(st);
        PresenceChanged?.Invoke(id, ToPresence(st));
    }

    private static bool IsOnline(State st) => st.LastSeenUtc is { } t && DateTime.UtcNow - t < OnlineFor;
    private static Presence ToPresence(State st) => new(st.Name, IsOnline(st), IsOnline(st) ? st.Hosting : null, st.LastSeenUtc);

    // ---------- wire ----------

    private sealed class Msg
    {
        [JsonPropertyName("v")] public int V { get; set; } = 1;
        [JsonPropertyName("t")] public string T { get; set; } = "";
        [JsonPropertyName("id")] public int Id { get; set; }
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("ack")] public bool Ack { get; set; }
        [JsonPropertyName("host")] public HostingInfo? Host { get; set; }
    }

    private static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    private Msg Hello(bool ack) => new() { T = "hello", Name = _myName(), Ack = ack, Host = _myHosting() };

    private bool Send(ulong id, Msg msg)
    {
        var s = _socket;
        if (s is null || s.IsClosed) return false;
        var bytes = JsonSerializer.SerializeToUtf8Bytes(msg, Json);
        try { return s.SendTo(bytes, 0, bytes.Length, new IPEndPoint(ZtService.AddressOf(id), Port)); }
        catch (Exception) { return false; }
    }

    /// <summary>The node id inside a 6PLANE address of our network, or null for anything else.</summary>
    private static ulong? NodeOf(IPAddress ip)
    {
        var b = ip.GetAddressBytes();
        var mine = ZtService.AddressOf(0).GetAddressBytes();
        if (b.Length != 16) return null;
        for (var i = 0; i < 5; i++) if (b[i] != mine[i]) return null;
        for (var i = 10; i < 16; i++) if (b[i] != mine[i]) return null;
        ulong id = 0;
        for (var i = 5; i < 10; i++) id = (id << 8) | b[i];
        return id;
    }

    private static string? Clean(string? name)
    {
        var s = new string((name ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
        return s.Length == 0 ? null : s.Length > 32 ? s[..32] : s;
    }

    public void Dispose()
    {
        if (_stop.IsCancellationRequested) return;
        foreach (var id in _friends.Keys) Send(id, new Msg { T = "bye", Name = _myName() });
        _stop.Cancel();
        _thread?.Join(1500);
        _socket?.Dispose();
    }
}
