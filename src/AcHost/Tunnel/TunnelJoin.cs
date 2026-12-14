using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;

namespace AcHost.Tunnel;

public sealed record ServerInfo(string Name, string Track, int Clients, int MaxClients);

/// <summary>
/// Friend side of the built-in tunnel: makes the host's server appear on this PC at
/// 127.0.0.1 (HTTP and game ports), so Content Manager joins it like a local server.
/// </summary>
public sealed class TunnelJoin : IDisposable
{
    private readonly IPAddress _host;
    private readonly int _httpPort, _gamePort, _contentPort;
    private readonly List<Thread> _threads = new();
    private readonly ConcurrentDictionary<TcpPipe, byte> _pipes = new();
    /// <summary>libzt allows about 1000 sockets per process, so flows nobody uses any more must go.</summary>
    private static readonly TimeSpan UdpIdle = TimeSpan.FromSeconds(120);
    private readonly ConcurrentDictionary<EndPoint, UdpFlow> _udp = new();
    private TcpListener? _httpListener, _gameListener, _contentListener;
    private Socket? _udpLocal;
    private volatile bool _running;

    public event Action<string>? Log;

    /// <param name="contentPort">Where the host's shared mods appear on this PC, for Content Manager's Install.</param>
    public TunnelJoin(ulong hostNodeId, int httpPort, int gamePort, int contentPort)
    {
        _host = ZtService.AddressOf(hostNodeId);
        _httpPort = httpPort;
        _gamePort = gamePort;
        _contentPort = contentPort;
    }

    /// <summary>Opens the local ports. Throws if another program already uses them.</summary>
    public void Start()
    {
        try
        {
            _httpListener = new TcpListener(IPAddress.Loopback, _httpPort);
            _httpListener.Start();
            _gameListener = new TcpListener(IPAddress.Loopback, _gamePort);
            _gameListener.Start();
            _udpLocal = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            _udpLocal.Bind(new IPEndPoint(IPAddress.Loopback, _gamePort));
        }
        catch (SocketException ex) when (ex.SocketErrorCode == SocketError.AddressAlreadyInUse)
        {
            Dispose();
            throw new InvalidOperationException(
                $"Port {_gamePort} or {_httpPort} is already in use on this PC. Stop any AC server running here and try again.");
        }

        // Shared mods are optional: joining still works if this port is taken.
        try
        {
            _contentListener = new TcpListener(IPAddress.Loopback, _contentPort);
            _contentListener.Start();
        }
        catch (SocketException)
        {
            _contentListener = null;
            Log?.Invoke($"Port {_contentPort} is in use, so mods the host shares can't be downloaded. Joining still works.");
        }

        _running = true;
        Spawn(() => AcceptLoop(_httpListener, ZtService.HttpPort), "join-http");
        Spawn(() => AcceptLoop(_gameListener, ZtService.GameTcpPort), "join-tcp");
        if (_contentListener is { } content) Spawn(() => AcceptLoop(content, ZtService.ContentPort), "join-content");
        Spawn(UdpLoop, "join-udp");
    }

    private void Spawn(ThreadStart body, string name)
    {
        var t = new Thread(body) { IsBackground = true, Name = name };
        _threads.Add(t);
        t.Start();
    }

    private void AcceptLoop(TcpListener listener, int ztPort)
    {
        while (_running)
        {
            Socket os;
            try { os = listener.AcceptSocket(); }
            catch (Exception) { return; } // listener stopped
            new Thread(() => ConnectAndPipe(os, ztPort)) { IsBackground = true }.Start();
        }
    }

    private void ConnectAndPipe(Socket os, int ztPort)
    {
        ZtSocket? zt = null;
        try
        {
            zt = ZtSocket.Tcp();
            zt.Connect(_host, ztPort, 15000);
        }
        catch (Exception ex)
        {
            Log?.Invoke($"Could not reach the host through the tunnel: {ex.Message}");
            zt?.Dispose();
            os.Dispose();
            return;
        }
        var pipe = new TcpPipe(zt, os, p => _pipes.TryRemove(p, out _));
        _pipes[pipe] = 0; // before it starts, so closing at once still removes it
        pipe.Start();
    }

    /// <summary>One local UDP sender (the game, or a lobby check) and its socket to the host.</summary>
    private sealed class UdpFlow(ZtSocket zt)
    {
        public readonly ZtSocket Zt = zt;
        private long _lastUsed = Environment.TickCount64;
        public void Used() => Volatile.Write(ref _lastUsed, Environment.TickCount64);
        public bool IsIdle => Environment.TickCount64 - Volatile.Read(ref _lastUsed) > UdpIdle.TotalMilliseconds;
    }

    private void UdpLoop()
    {
        var buf = new byte[2048];
        while (_running)
        {
            EndPoint from = new IPEndPoint(IPAddress.Any, 0);
            int n;
            try { n = _udpLocal!.ReceiveFrom(buf, ref from); }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionReset) { continue; }
            catch (Exception) { return; } // socket closed

            if (!_udp.TryGetValue(from, out var flow))
            {
                ZtSocket? zt = null;
                try
                {
                    zt = ZtSocket.Udp();
                    zt.Bind(0);
                    zt.Connect(_host, ZtService.GameUdpPort, 0);
                }
                catch (Exception ex)
                {
                    Log?.Invoke($"Tunnel UDP failed: {ex.Message}");
                    zt?.Dispose();
                    continue;
                }
                flow = new UdpFlow(zt);
                _udp[from] = flow;
                var local = from;
                var started = flow;
                new Thread(() => UdpBack(started, local)) { IsBackground = true, Name = "join-udp-back" }.Start();
            }
            flow.Used();
            flow.Zt.Send(buf, 0, n);
        }
    }

    private void UdpBack(UdpFlow flow, EndPoint local)
    {
        var zt = flow.Zt;
        var buf = new byte[2048];
        while (_running && !zt.IsClosed)
        {
            if (flow.IsIdle)
            {
                _udp.TryRemove(local, out _); // first, so the next packet opens a new flow
                zt.Dispose();
                return;
            }
            if (!zt.WaitReadable(250)) continue;
            int n;
            while ((n = zt.TryReceive(buf, 0, buf.Length)) > 0)
            {
                flow.Used();
                try { _udpLocal?.SendTo(buf, 0, n, SocketFlags.None, local); } catch (Exception) { /* the loop ends when the socket is closed */ }
            }
        }
    }

    /// <summary>Asks the host's server for its details through the tunnel, retrying while the path is found.</summary>
    public static async Task<ServerInfo> ProbeAsync(int httpPort, TimeSpan timeout, CancellationToken ct = default)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        var deadline = DateTime.UtcNow + timeout;
        Exception? last = null;
        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var json = await http.GetStringAsync($"http://127.0.0.1:{httpPort}/INFO", ct);
                using var doc = JsonDocument.Parse(json);
                var r = doc.RootElement;
                return new ServerInfo(
                    r.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "",
                    r.TryGetProperty("track", out var t) ? t.GetString() ?? "" : "",
                    r.TryGetProperty("clients", out var c) ? c.GetInt32() : 0,
                    r.TryGetProperty("maxclients", out var m) ? m.GetInt32() : 0);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                last = ex;
                await Task.Delay(1500, ct);
            }
        }
        throw new TimeoutException("The host did not answer through the tunnel. " +
                                   "Check the code, and that the host has pressed Host. " + last?.Message);
    }

    public void Dispose()
    {
        _running = false;
        try { _httpListener?.Stop(); } catch (Exception) { }
        try { _gameListener?.Stop(); } catch (Exception) { }
        try { _contentListener?.Stop(); } catch (Exception) { }
        try { _udpLocal?.Dispose(); } catch (Exception) { }
        foreach (var t in _threads) t.Join(2000);
        foreach (var p in _pipes.Keys) p.Stop();
        Thread.Sleep(300); // let UDP threads leave poll before their sockets close
        foreach (var f in _udp.Values) f.Zt.Dispose();
        _udp.Clear();
    }
}
