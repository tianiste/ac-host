using System.IO;
using System.Net;
using System.Runtime.InteropServices;

namespace AcHost.Tunnel;

/// <summary>
/// A socket on the embedded ZeroTier network, calling libzt's native functions directly.
/// The 1.8.4 C# wrapper's Send/Receive ignore the size argument and do not pin buffers
/// (see spikes/zerotier), so they are not used.
///
/// libzt is built without LWIP_NETCONN_FULLDUPLEX, so one socket must not have two calls in
/// flight from different threads. Every call that reaches the stack goes through <see cref="_gate"/>;
/// waiting for data uses poll, which is safe alongside, and reads are non-blocking. Poll is only
/// safe because of <see cref="ZtLockFix"/>.
/// </summary>
public sealed class ZtSocket : IDisposable
{
    private const int AfInet6 = 10, SockStream = 1, SockDgram = 2, IpProtoTcp = 6, IpProtoUdp = 17;
    private const int MsgDontWait = 0x08;
    private const short PollIn = 0x001, PollErr = 0x004, PollNval = 0x008, PollHup = 0x200;
    // "Try again later": libzt on Windows uses MSVC's errno values, where EWOULDBLOCK (140) differs
    // from EAGAIN (11). A full send buffer reports 140, so both must be treated the same.
    private const int EAgain = 11, EWouldBlock = 140;
    private static bool WouldBlock(int err) => err is EAgain or EWouldBlock;
    private const int SockaddrIn6Size = 28;

    private readonly object _gate = new();
    private int _fd;

    private ZtSocket(int fd) => _fd = fd;

    public bool IsClosed => _fd < 0;

    public static ZtSocket Tcp() => Create(SockStream, IpProtoTcp);
    public static ZtSocket Udp() => Create(SockDgram, IpProtoUdp);

    private static ZtSocket Create(int type, int proto)
    {
        var fd = Native.zts_bsd_socket(AfInet6, type, proto);
        if (fd < 0) throw Error("socket");
        return new ZtSocket(fd);
    }

    public void Bind(int port)
    {
        lock (_gate) Check(Native.zts_bind(_fd, "::", port), "bind");
    }

    public void Listen(int backlog = 16)
    {
        lock (_gate) Check(Native.zts_bsd_listen(_fd, backlog), "listen");
    }

    public void Connect(IPAddress ip, int port, int timeoutMs)
    {
        lock (_gate) Check(Native.zts_connect(_fd, ip.ToString(), port, timeoutMs), "connect");
    }

    public void SetNoDelay()
    {
        lock (_gate) Native.zts_set_no_delay(_fd, 1);
    }

    /// <summary>Waits until data (or a closed connection) can be read. False on timeout.</summary>
    public bool WaitReadable(int timeoutMs)
    {
        var fd = _fd;
        if (fd < 0) return true;
        var pfd = new PollFd { fd = fd, events = PollIn };
        var n = Native.zts_bsd_poll(ref pfd, 1, timeoutMs);
        if (n < 0) return true; // let the read report the error
        return n > 0 && (pfd.revents & (PollIn | PollErr | PollHup | PollNval)) != 0;
    }

    /// <summary>Accepts one pending connection, or null if none is waiting.</summary>
    public ZtSocket? TryAccept(out IPEndPoint? remote)
    {
        remote = null;
        var buf = Marshal.AllocHGlobal(64);
        try
        {
            int port = 0, fd;
            lock (_gate) fd = Native.zts_accept(_fd, buf, 46, ref port);
            if (fd < 0) return null;
            var text = Marshal.PtrToStringAnsi(buf);
            if (IPAddress.TryParse(text, out var ip)) remote = new IPEndPoint(ip, port);
            return new ZtSocket(fd);
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    /// <summary>Non-blocking read. Returns bytes read, 0 when the peer closed, -1 if nothing was ready.</summary>
    public unsafe int TryReceive(byte[] buffer, int offset, int count)
    {
        int n, err = 0;
        lock (_gate)
        {
            if (_fd < 0) return 0;
            fixed (byte* p = buffer) n = Native.zts_bsd_recv(_fd, (IntPtr)(p + offset), (uint)count, MsgDontWait);
            if (n < 0) err = Native.zts_errno_get();
        }
        if (n >= 0) return n;
        if (WouldBlock(err)) return -1;
        return 0; // reset or other error: treat as closed
    }

    /// <summary>Sends all bytes (TCP may accept them in parts). False if the connection is gone.</summary>
    public unsafe bool SendAll(byte[] buffer, int offset, int count)
    {
        while (count > 0)
        {
            int n, err = 0;
            lock (_gate)
            {
                if (_fd < 0) return false;
                fixed (byte* p = buffer) n = Native.zts_bsd_send(_fd, (IntPtr)(p + offset), (uint)count, MsgDontWait);
                if (n < 0) err = Native.zts_errno_get();
            }
            if (n > 0) { offset += n; count -= n; continue; }
            if (n < 0 && WouldBlock(err)) { Thread.Sleep(1); continue; } // send buffer full
            return false;
        }
        return true;
    }

    /// <summary>Sends one datagram on a connected UDP socket.</summary>
    public unsafe bool Send(byte[] buffer, int offset, int count)
    {
        lock (_gate)
        {
            if (_fd < 0) return false;
            fixed (byte* p = buffer) return Native.zts_bsd_send(_fd, (IntPtr)(p + offset), (uint)count, 0) >= 0;
        }
    }

    /// <summary>Non-blocking datagram read with the sender's address. -1 if nothing was ready.</summary>
    public unsafe int TryReceiveFrom(byte[] buffer, out IPEndPoint? from)
    {
        from = null;
        var addr = stackalloc byte[SockaddrIn6Size];
        uint addrLen = SockaddrIn6Size;
        int n;
        lock (_gate)
        {
            if (_fd < 0) return 0;
            fixed (byte* p = buffer)
                n = Native.zts_bsd_recvfrom(_fd, (IntPtr)p, (uint)buffer.Length, MsgDontWait, (IntPtr)addr, (IntPtr)(&addrLen));
        }
        if (n < 0) return -1;
        from = ParseSockaddrIn6(new ReadOnlySpan<byte>(addr, SockaddrIn6Size));
        return n;
    }

    public unsafe bool SendTo(byte[] buffer, int offset, int count, IPEndPoint to)
    {
        var addr = stackalloc byte[SockaddrIn6Size];
        WriteSockaddrIn6(new Span<byte>(addr, SockaddrIn6Size), to);
        lock (_gate)
        {
            if (_fd < 0) return false;
            fixed (byte* p = buffer)
                return Native.zts_bsd_sendto(_fd, (IntPtr)(p + offset), (uint)count, 0, (IntPtr)addr, SockaddrIn6Size) >= 0;
        }
    }

    // lwIP struct sockaddr_in6: u8 len, u8 family, u16 port (network order), u32 flowinfo, 16-byte addr, u32 scope
    private static IPEndPoint ParseSockaddrIn6(ReadOnlySpan<byte> a) =>
        new(new IPAddress(a.Slice(8, 16)), (a[2] << 8) | a[3]);

    private static void WriteSockaddrIn6(Span<byte> a, IPEndPoint ep)
    {
        a.Clear();
        a[0] = SockaddrIn6Size;
        a[1] = AfInet6;
        a[2] = (byte)(ep.Port >> 8);
        a[3] = (byte)ep.Port;
        ep.Address.GetAddressBytes().CopyTo(a.Slice(8, 16));
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_fd < 0) return;
            Native.zts_bsd_close(_fd);
            _fd = -1;
        }
    }

    private void Check(int result, string op)
    {
        if (result < 0) throw Error(op);
    }

    private static IOException Error(string op) =>
        new($"ZeroTier {op} failed (errno {Native.zts_errno_get()})");

    [StructLayout(LayoutKind.Sequential)]
    private struct PollFd
    {
        public int fd;
        public short events;
        public short revents;
    }

    private static class Native
    {
        private const string Lib = "libzt";

        [DllImport(Lib, EntryPoint = "CSharp_zts_bsd_socket")] public static extern int zts_bsd_socket(int family, int type, int protocol);
        [DllImport(Lib, EntryPoint = "CSharp_zts_bsd_listen")] public static extern int zts_bsd_listen(int fd, int backlog);
        [DllImport(Lib, EntryPoint = "CSharp_zts_bsd_close")] public static extern int zts_bsd_close(int fd);
        [DllImport(Lib, EntryPoint = "CSharp_zts_bsd_send")] public static extern int zts_bsd_send(int fd, IntPtr buf, uint len, int flags);
        [DllImport(Lib, EntryPoint = "CSharp_zts_bsd_recv")] public static extern int zts_bsd_recv(int fd, IntPtr buf, uint len, int flags);
        [DllImport(Lib, EntryPoint = "CSharp_zts_bsd_sendto")] public static extern int zts_bsd_sendto(int fd, IntPtr buf, uint len, int flags, IntPtr addr, ushort addrLen);
        [DllImport(Lib, EntryPoint = "CSharp_zts_bsd_recvfrom")] public static extern int zts_bsd_recvfrom(int fd, IntPtr buf, uint len, int flags, IntPtr addr, IntPtr addrLen);
        [DllImport(Lib, EntryPoint = "CSharp_zts_bsd_poll")] public static extern int zts_bsd_poll(ref PollFd fds, uint nfds, int timeoutMs);
        [DllImport(Lib, EntryPoint = "CSharp_zts_errno_get")] public static extern int zts_errno_get();
        [DllImport(Lib, EntryPoint = "CSharp_zts_set_no_delay")] public static extern int zts_set_no_delay(int fd, int enabled);
        [DllImport(Lib, CharSet = CharSet.Ansi, EntryPoint = "CSharp_zts_bind")] public static extern int zts_bind(int fd, string ip, int port);
        [DllImport(Lib, CharSet = CharSet.Ansi, EntryPoint = "CSharp_zts_connect")] public static extern int zts_connect(int fd, string ip, int port, int timeoutMs);
        [DllImport(Lib, CharSet = CharSet.Ansi, EntryPoint = "CSharp_zts_accept")] public static extern int zts_accept(int fd, IntPtr remoteAddr, int len, ref int port);
    }
}
