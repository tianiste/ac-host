using System.IO;
using System.Text;

namespace AcHost.Tunnel;

/// <summary>
/// The tunnel process: the only place libzt is loaded, because a fault in it ends the whole process.
/// Takes <see cref="TunnelMessage"/> lines on stdin, answers on stdout, and ends when stdin closes.
/// The other side is <see cref="TunnelProcess"/>.
/// </summary>
internal static class TunnelWorker
{
    public const string Argument = "--tunnel";

    private static readonly object OutLock = new();
    private static StreamWriter _out = StreamWriter.Null;
    private static volatile TunnelHost? _host;
    private static TunnelJoin? _join;
    private static FriendLink? _friends;
    private static volatile string _name = "Player";
    private static volatile HostingInfo? _hosting;

    public static void Run()
    {
        var utf8 = new UTF8Encoding(false);
        _out = new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true };
        using var input = new StreamReader(Console.OpenStandardInput(), utf8);
        // The app starts the tunnel again after this; the reason belongs in its log.
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log("Built-in tunnel error: " + e.ExceptionObject);

        while (input.ReadLine() is { } line)
        {
            if (TunnelMessage.Parse(line) is not { } msg) continue;
            if (msg.Op == TunnelMessage.Quit) break;
            var reply = new TunnelMessage { Op = TunnelMessage.Reply, Id = msg.Id };
            try { Handle(msg, reply); }
            catch (Exception ex) { reply.Error = ex.Message; }
            // Id is cleared by commands that answer later, on their own.
            if (reply.Id != 0) Send(reply);
        }

        try { _friends?.Dispose(); } catch (Exception) { } // tells friends we went offline
        try { _host?.Dispose(); } catch (Exception) { }
        try { _join?.Dispose(); } catch (Exception) { }
        ZtService.Shutdown();
        Environment.Exit(0);
    }

    private static void Handle(TunnelMessage msg, TunnelMessage reply)
    {
        switch (msg.Op)
        {
            case TunnelMessage.Start:
                ZtService.EnsureStartedAsync(new LogProgress()).GetAwaiter().GetResult();
                reply.Node = ZtService.NodeId;
                if (_friends is null)
                {
                    try { StartFriends(); }
                    catch (Exception ex) { reply.Text = ex.Message; } // hosting still works
                }
                break;

            case TunnelMessage.HostStart:
                StopHost();
                var host = new TunnelHost(msg.HttpPort, msg.GamePort, msg.ContentPort);
                host.Log += Log;
                // A stopped host still reports pipes that close late; that isn't news any more.
                host.FriendsChanged += n => { if (_host == host) SendFriends(n); };
                _host = host;
                host.Start();
                break;

            case TunnelMessage.HostStop:
                StopHost();
                break;

            case TunnelMessage.JoinStart:
                StopJoin();
                var join = new TunnelJoin(msg.Node, msg.HttpPort, msg.GamePort, msg.ContentPort);
                join.Log += Log;
                join.Start();
                _join = join;
                break;

            case TunnelMessage.JoinStop:
                StopJoin();
                break;

            case TunnelMessage.Self:
                _name = msg.Text ?? _name;
                _hosting = msg.Hosting;
                _friends?.Announce();
                break;

            case TunnelMessage.FriendSet:
                _friends?.SetFriend(msg.Node, msg.Text ?? "");
                break;

            case TunnelMessage.FriendRemove:
                _friends?.RemoveFriend(msg.Node);
                break;

            case TunnelMessage.Hi:
                if (_friends is { } link) _ = link.SayHiAsync(msg.Node);
                break;

            case TunnelMessage.Invite:
                reply.Id = 0;
                _ = InviteAsync(msg);
                break;
        }
    }

    private static void StartFriends()
    {
        var link = new FriendLink(() => _name, () => _hosting);
        link.Log += Log;
        link.PresenceChanged += (id, p) =>
            Send(new TunnelMessage { Op = TunnelMessage.PresenceChanged, Node = id, Presence = p });
        link.PlayedWith += (id, name) => Send(new TunnelMessage { Op = TunnelMessage.PlayedWith, Node = id, Text = name });
        link.InviteReceived += (id, name, host) =>
            Send(new TunnelMessage { Op = TunnelMessage.Invited, Node = id, Text = name, Hosting = host });
        link.Start();
        _friends = link;
    }

    /// <summary>Waits up to 15 s for the friend, so it must not hold up the messages behind it.</summary>
    private static async Task InviteAsync(TunnelMessage msg)
    {
        var ok = false;
        try { ok = _friends is { } link && await link.InviteAsync(msg.Node); }
        catch (Exception ex) { Log("Friends: " + ex.Message); }
        Send(new TunnelMessage { Op = TunnelMessage.Reply, Id = msg.Id, Ok = ok });
    }

    private static void StopHost()
    {
        if (_host is not { } host) return;
        _host = null;
        host.Dispose();
        SendFriends(0);
    }

    private static void SendFriends(int count) => Send(new TunnelMessage { Op = TunnelMessage.Friends, Count = count });

    private static void StopJoin()
    {
        _join?.Dispose();
        _join = null;
    }

    private static void Log(string text) => Send(new TunnelMessage { Op = TunnelMessage.Log, Text = text });

    private static void Send(TunnelMessage msg)
    {
        try { lock (OutLock) _out.WriteLine(msg.ToLine()); }
        catch (IOException) { /* the app is gone; stdin closes too and ends this process */ }
    }

    /// <summary>Progress&lt;T&gt; would post to the thread pool and could deliver lines out of order.</summary>
    private sealed class LogProgress : IProgress<string>
    {
        public void Report(string value) => Log(value);
    }
}
