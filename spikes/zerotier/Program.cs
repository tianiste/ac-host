using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using ZtSocket = ZeroTier.Sockets.Socket;

// usage: ztspike host            -> prints node id, echoes TCP 9600 + UDP 9601
//        ztspike client <nodeId> -> pings host over TCP and UDP
var mode = args[0];
var clock = Stopwatch.StartNew();
void Log(string s) => Console.WriteLine($"[{mode} {clock.Elapsed.TotalSeconds,6:F1}s] {s}");

var node = new ZeroTier.Core.Node();
node.InitFromStorage(Path.Combine(AppContext.BaseDirectory, "zt-" + mode));
node.InitAllowPeerCaching(true);
node.InitSetRandomPortRange(40000, 50000);
node.InitSetEventHandler(e => Log($"event {e.Code} {e.Name}"));
node.Start();
while (!node.Online) Thread.Sleep(50);
Log($"online, node id {node.Id:x10}, version {node.Version}");

ulong net = ZeroTier.Core.Node.zts_net_compute_adhoc_id(9600, 9699);
Log($"joining ad-hoc network {net:x16}");
node.Join(net);
var waitStart = clock.Elapsed;
while (node.GetNetworkAddresses(net).Count == 0 && (clock.Elapsed - waitStart).TotalSeconds < 60) Thread.Sleep(100);
Log($"networks={node.Networks.Count} addrs={node.GetNetworkAddresses(net).Count} transportReady={node.IsNetworkTransportReady(net)} routes={node.GetNetworkRoutes(net).Count}");
foreach (var a in node.GetNetworkAddresses(net)) Log($"my address {a}");
Log($"computed 6plane for me: {SixPlane(net, node.Id)}");

if (mode == "host") RunHost(); else RunClient(Convert.ToUInt64(args[1], 16));
node.Stop();
node.Free();
return;

// 6PLANE: fc + (nwid hi32 ^ lo32) + 5-byte node id + ::1
static IPAddress SixPlane(ulong netId, ulong nodeId)
{
    var b = new byte[16];
    uint x = (uint)(netId >> 32) ^ (uint)netId;
    b[0] = 0xfc;
    for (int i = 0; i < 4; i++) b[1 + i] = (byte)(x >> (24 - 8 * i));
    for (int i = 0; i < 5; i++) b[5 + i] = (byte)(nodeId >> (32 - 8 * i));
    b[15] = 1;
    return new IPAddress(b);
}

// fd + 8-byte network id + 99 93 + 5-byte node id (ZeroTier RFC 4193 scheme)
static IPAddress Rfc4193(ulong netId, ulong nodeId)
{
    var b = new byte[16];
    b[0] = 0xfd;
    for (int i = 0; i < 8; i++) b[1 + i] = (byte)(netId >> (56 - 8 * i));
    b[9] = 0x99; b[10] = 0x93;
    for (int i = 0; i < 5; i++) b[11 + i] = (byte)(nodeId >> (32 - 8 * i));
    return new IPAddress(b);
}

void RunHost()
{
    var listener = new ZtSocket(AddressFamily.InterNetworkV6, SocketType.Stream, ProtocolType.Tcp);
    listener.Bind(new IPEndPoint(IPAddress.IPv6Any, 9600));
    listener.Listen(4);
    Log("TCP listening on 9600, waiting for client...");
    var conn = listener.Accept();
    var remote = (IPEndPoint)conn.RemoteEndPoint;
    Log($"TCP client connected from {remote}");

    var udp = new ZtSocket(AddressFamily.InterNetworkV6, SocketType.Dgram, ProtocolType.Udp);
    udp.Bind(new IPEndPoint(IPAddress.IPv6Any, 9601));
    udp.Connect(new IPEndPoint(remote.Address, 9601));
    var udpThread = new Thread(() =>
    {
        var buf = new byte[1500];
        int n, count = 0;
        udp.ReceiveTimeout = 90000;
        try { while ((n = Zt.Recv(udp, buf, 0, buf.Length)) > 0) { Zt.Send(udp, buf, 0, n); count++; } }
        catch (Exception ex) { Log($"UDP loop ended after {count} datagrams: {ex.GetType().Name} {ex.Message}"); }
    }) { IsBackground = true };
    udpThread.Start();

    var tbuf = new byte[4096];
    int r, total = 0;
    try { while ((r = Zt.Recv(conn, tbuf, 0, tbuf.Length)) > 0) { Zt.Send(conn, tbuf, 0, r); total += r; } }
    catch (Exception ex) { Log($"TCP loop: {ex.GetType().Name} {ex.Message}"); }
    Log($"TCP echoed {total} bytes, client closed");
    udpThread.Join(35000);
    udp.Close(); conn.Close(); listener.Close();
}

void RunClient(ulong hostId)
{
    var hostAddr = SixPlane(net, hostId);
    Log($"host address {hostAddr}, waiting for peer path...");

    var tcp = new ZtSocket(AddressFamily.InterNetworkV6, SocketType.Stream, ProtocolType.Tcp);
    var t0 = clock.Elapsed;
    tcp.Connect(new IPEndPoint(hostAddr, 9600));
    Log($"TCP connected in {(clock.Elapsed - t0).TotalMilliseconds:F0} ms");

    // TCP: 100 x 200-byte request/response round trips (like AC's TCP channel + HTTP)
    var msg = new byte[200]; var back = new byte[200];
    var rtts = new List<double>();
    for (int i = 0; i < 100; i++)
    {
        msg[0] = (byte)i;
        var s = Stopwatch.StartNew();
        Zt.Send(tcp, msg, 0, msg.Length);
        int got = 0;
        while (got < msg.Length) { int rr = Zt.Recv(tcp, back, got, msg.Length - got); if (rr <= 0) { Log($"TCP recv returned {rr}"); break; } got += rr; }
        rtts.Add(s.Elapsed.TotalMilliseconds);
        if (back[0] != msg[0]) Log("TCP echo mismatch!");
    }
    Report("TCP", rtts, 100);

    // UDP: 300 x 120-byte datagrams at ~18 Hz-like pacing (AC client send rate), connected socket
    var udp = new ZtSocket(AddressFamily.InterNetworkV6, SocketType.Dgram, ProtocolType.Udp);
    udp.Bind(new IPEndPoint(IPAddress.IPv6Any, 9601));
    udp.Connect(new IPEndPoint(hostAddr, 9601));
    udp.ReceiveTimeout = 1000;
    var urtts = new List<double>();
    var d = new byte[120]; var dr = new byte[1500];
    var win = new List<double>(); int winSent = 0; var winStart = clock.Elapsed;
    for (int i = 0; i < 3000; i++)
    {
        if ((clock.Elapsed - winStart).TotalSeconds >= 10) { Report($"UDP window ending {clock.Elapsed.TotalSeconds:F0}s", win, winSent); win = new(); winSent = 0; winStart = clock.Elapsed; }
        winSent++;
        BitConverter.TryWriteBytes(d, i);
        var s = Stopwatch.StartNew();
        Zt.Send(udp, d, 0, d.Length);
        try
        {
            int n = Zt.Recv(udp, dr, 0, dr.Length);
            if (n == d.Length && BitConverter.ToInt32(dr, 0) == i) { urtts.Add(s.Elapsed.TotalMilliseconds); win.Add(s.Elapsed.TotalMilliseconds); }
        }
        catch (Exception) { /* lost */ }
        Thread.Sleep(10);
    }
    Report("UDP total", urtts, 3000);

    foreach (var p in node.Peers)
        Log($"peer {p.Id:x10} role={p.Role} paths={string.Join(", ", p.Paths ?? new List<IPEndPoint>())}");
    udp.Close();
    tcp.Shutdown(SocketShutdown.Both); tcp.Close();
}

void Report(string what, List<double> rtts, int sent)
{
    if (rtts.Count == 0) { Log($"{what}: 0/{sent} replies"); return; }
    rtts.Sort();
    Log($"{what}: {rtts.Count}/{sent} replies, RTT median {rtts[rtts.Count / 2]:F2} ms, p95 {rtts[(int)(rtts.Count * 0.95)]:F2} ms, max {rtts[^1]:F2} ms");
}





// Correct native send/recv: the 1.8.4 wrapper ignores `size` and does not pin the array.
static class Zt
{
    [System.Runtime.InteropServices.DllImport("libzt", EntryPoint = "CSharp_zts_bsd_send")]
    static extern int zts_bsd_send(int fd, IntPtr buf, uint len, int flags);
    [System.Runtime.InteropServices.DllImport("libzt", EntryPoint = "CSharp_zts_bsd_recv")]
    static extern int zts_bsd_recv(int fd, IntPtr buf, uint len, int flags);

    static readonly System.Reflection.FieldInfo FdField =
        typeof(ZtSocket).GetField("_fd", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
    static int Fd(ZtSocket s) => (int)FdField.GetValue(s);

    public static unsafe int Send(ZtSocket s, byte[] b, int off, int len) { fixed (byte* p = b) return zts_bsd_send(Fd(s), (IntPtr)(p + off), (uint)len, 0); }
    public static unsafe int Recv(ZtSocket s, byte[] b, int off, int len) { fixed (byte* p = b) return zts_bsd_recv(Fd(s), (IntPtr)(p + off), (uint)len, 0); }
}

