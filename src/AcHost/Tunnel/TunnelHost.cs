using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;

namespace AcHost.Tunnel;

/// <summary>
/// Host side of the built-in tunnel: accepts friends on the ZeroTier network and forwards them to the
/// AssettoServer running on this PC. Each friend gets its own local UDP socket, so the server sees
/// every friend as a separate 127.0.0.1:port.
/// </summary>
public sealed class TunnelHost : IDisposable
{
    private readonly int _serverHttpPort, _serverGamePort, _contentPort;
    private readonly List<Thread> _threads = new();
    private readonly ConcurrentDictionary<TcpPipe, IPAddress> _gamePipes = new();
    private readonly ConcurrentDictionary<TcpPipe, byte> _allPipes = new();
    private readonly ConcurrentDictionary<IPEndPoint, UdpSession> _udp = new();
    private volatile bool _running;

    public event Action<string>? Log;
    /// <summary>Number of friends currently connected through the tunnel.</summary>
    public event Action<int>? FriendsChanged;

    /// <param name="contentPort">Local port of the shared-mods file server, or 0 when nothing is shared.</param>
    public TunnelHost(int serverHttpPort, int serverGamePort, int contentPort = 0)
    {
        _serverHttpPort = serverHttpPort;
        _serverGamePort = serverGamePort;
        _contentPort = contentPort;
    }

    public void Start()
    {
        _running = true;
        Spawn(() => TcpAcceptLoop(ZtService.HttpPort, _serverHttpPort, isGame: false), "tunnel-http");
        Spawn(() => TcpAcceptLoop(ZtService.GameTcpPort, _serverGamePort, isGame: true), "tunnel-tcp");
        Spawn(UdpLoop, "tunnel-udp");
        if (_contentPort > 0)
            Spawn(() => TcpAcceptLoop(ZtService.ContentPort, _contentPort, isGame: false), "tunnel-content");
    }

    private void Spawn(ThreadStart body, string name)
    {
        var t = new Thread(body) { IsBackground = true, Name = name };
        _threads.Add(t);
        t.Start();
    }

    private void TcpAcceptLoop(int ztPort, int localPort, bool isGame)
    {
        using var listener = ZtSocket.Tcp();
        try
        {
            listener.Bind(ztPort);
            listener.Listen();
        }
        catch (Exception ex)
        {
            Log?.Invoke($"Tunnel could not listen on {ztPort}: {ex.Message}");
            return;
        }

        while (_running)
        {
            if (!listener.WaitReadable(250)) continue;
            var zt = listener.TryAccept(out var remote);
            if (zt is null) continue;

            var os = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                os.Connect(IPAddress.Loopback, localPort);
            }
            catch (Exception ex)
            {
                Log?.Invoke($"Tunnel: the server is not answering on port {localPort} ({ex.Message}).");
                os.Dispose();
                zt.Dispose();
                continue;
            }

            // Counted before it starts: it can close right away, and must be taken off again then.
            var pipe = new TcpPipe(zt, os, OnPipeClosed);
            _allPipes[pipe] = 0;
            if (isGame && remote is not null)
            {
                var wasNew = !_gamePipes.Values.Contains(remote.Address);
                _gamePipes[pipe] = remote.Address;
                if (wasNew) Log?.Invoke($"Friend {ShortId(remote.Address)} connected through the tunnel.");
                ReportFriends();
            }
            pipe.Start();
        }
    }

    private void OnPipeClosed(TcpPipe pipe)
    {
        _allPipes.TryRemove(pipe, out _);
        if (_gamePipes.TryRemove(pipe, out var addr))
        {
            if (!_gamePipes.Values.Contains(addr)) Log?.Invoke($"Friend {ShortId(addr)} disconnected.");
            ReportFriends();
        }
    }

    /// <summary>Counts and reports in one step, so two pipes closing together can't report out of order.</summary>
    private void ReportFriends()
    {
        lock (_gamePipes) FriendsChanged?.Invoke(FriendCount);
    }

    public int FriendCount => _gamePipes.Values.Distinct().Count();

    private void UdpLoop()
    {
        using var zt = ZtSocket.Udp();
        try
        {
            zt.Bind(ZtService.GameUdpPort);
        }
        catch (Exception ex)
        {
            Log?.Invoke($"Tunnel could not open UDP: {ex.Message}");
            return;
        }

        var buf = new byte[2048];
        var lastSweep = DateTime.UtcNow;
        while (_running)
        {
            if (zt.WaitReadable(250))
            {
                int n;
                while ((n = zt.TryReceiveFrom(buf, out var from)) >= 0 && from is not null)
                {
                    var session = _udp.GetOrAdd(from, f => new UdpSession(zt, f, _serverGamePort));
                    session.ToServer(buf, n);
                }
            }

            if ((DateTime.UtcNow - lastSweep).TotalSeconds > 10)
            {
                lastSweep = DateTime.UtcNow;
                foreach (var (key, s) in _udp)
                    if ((DateTime.UtcNow - s.LastSeen).TotalSeconds > 120 && _udp.TryRemove(key, out _))
                        s.Dispose();
            }
        }
    }

    /// <summary>One friend's UDP flow: a local socket talking to the server, answers sent back via ZT.</summary>
    private sealed class UdpSession : IDisposable
    {
        private readonly ZtSocket _zt;
        private readonly IPEndPoint _friend;
        private readonly Socket _os = new(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        public DateTime LastSeen { get; private set; } = DateTime.UtcNow;

        public UdpSession(ZtSocket zt, IPEndPoint friend, int serverPort)
        {
            _zt = zt;
            _friend = friend;
            _os.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            _os.Connect(IPAddress.Loopback, serverPort);
            new Thread(FromServer) { IsBackground = true, Name = "tunnel-udp-session" }.Start();
        }

        public void ToServer(byte[] buf, int n)
        {
            LastSeen = DateTime.UtcNow;
            try { _os.Send(buf, 0, n, SocketFlags.None); } catch (Exception) { }
        }

        private void FromServer()
        {
            var buf = new byte[2048];
            try
            {
                while (true)
                {
                    var n = _os.Receive(buf);
                    _zt.SendTo(buf, 0, n, _friend);
                }
            }
            catch (Exception) { /* closed */ }
        }

        public void Dispose() => _os.Dispose();
    }

    private static string ShortId(IPAddress a)
    {
        // 6PLANE address bytes 5..9 are the friend's node id.
        var b = a.GetAddressBytes();
        return b.Length == 16 ? Convert.ToHexString(b, 5, 5).ToLowerInvariant() : a.ToString();
    }

    public void Dispose()
    {
        _running = false;
        foreach (var t in _threads) t.Join(2000);
        foreach (var p in _allPipes.Keys) p.Stop();
        foreach (var s in _udp.Values) s.Dispose();
        _udp.Clear();
    }
}
