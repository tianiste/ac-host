using System.Net.Sockets;

namespace AcHost.Tunnel;

/// <summary>Copies a TCP connection both ways between a ZeroTier socket and a normal OS socket.</summary>
public sealed class TcpPipe
{
    private readonly ZtSocket _zt;
    private readonly Socket _os;
    private volatile bool _stop;
    private int _alive = 2;

    private readonly Action<TcpPipe> _onClosed;

    /// <param name="onClosed">Called once, from a pipe thread, after both directions ended.</param>
    public TcpPipe(ZtSocket zt, Socket os, Action<TcpPipe> onClosed)
    {
        _zt = zt;
        _os = os;
        _onClosed = onClosed;
    }

    /// <summary>Keep track of the pipe before calling this: it can close right away.</summary>
    public void Start()
    {
        _os.NoDelay = true;
        _zt.SetNoDelay();
        new Thread(ZtToOs) { IsBackground = true, Name = "zt->os" }.Start();
        new Thread(OsToZt) { IsBackground = true, Name = "os->zt" }.Start();
    }

    public void Stop()
    {
        _stop = true;
        try { _os.Shutdown(SocketShutdown.Both); } catch (Exception) { }
        try { _os.Close(); } catch (Exception) { }
    }

    private void ZtToOs()
    {
        var buf = new byte[16 * 1024];
        try
        {
            while (!_stop)
            {
                if (!_zt.WaitReadable(250)) continue;
                var n = _zt.TryReceive(buf, 0, buf.Length);
                if (n == -1) continue;
                if (n == 0) break;
                var sent = 0;
                while (sent < n) sent += _os.Send(buf, sent, n - sent, SocketFlags.None);
            }
        }
        catch (Exception) { /* OS side closed */ }
        Finish();
    }

    private void OsToZt()
    {
        var buf = new byte[16 * 1024];
        try
        {
            while (!_stop)
            {
                var n = _os.Receive(buf);
                if (n <= 0 || !_zt.SendAll(buf, 0, n)) break;
            }
        }
        catch (Exception) { /* OS side closed */ }
        Finish();
    }

    /// <summary>Whichever direction ends first stops the other; the last one out closes the ZT socket.</summary>
    private void Finish()
    {
        Stop();
        if (Interlocked.Decrement(ref _alive) != 0) return;
        _zt.Dispose();
        _onClosed(this);
    }
}
