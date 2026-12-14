using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using AcHost.Server;

namespace AcHost.Tunnel;

/// <summary>
/// The app's side of the built-in tunnel. The tunnel runs in a second AcHost.exe
/// (<see cref="TunnelWorker"/>), so a crash in libzt can't take the server or the window with it:
/// the process is started again and gets back what it was doing (hosting, joining, friends).
/// Events come from background threads.
/// </summary>
public sealed class TunnelProcess : IDisposable
{
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(6), CommandTimeout = TimeSpan.FromSeconds(20);

    private readonly object _gate = new();
    private readonly ConcurrentDictionary<int, TaskCompletionSource<TunnelMessage>> _pending = new();
    private readonly ConcurrentDictionary<ulong, Presence> _presence = new();
    private readonly Queue<DateTime> _crashes = new();
    private readonly CancellationTokenSource _closing = new();

    // Guarded by _gate.
    private Process? _process;
    private Task? _starting;
    private bool _ready;
    private bool _disposed;
    private int _lastId;
    // What the tunnel should be doing, sent again after a restart.
    private TunnelMessage? _host, _join;
    private TunnelMessage _self = new() { Op = TunnelMessage.Self };
    // Not guarded: the read thread must never wait for _gate, or a full pipe could block both sides.
    private readonly ConcurrentDictionary<ulong, string> _friends = new();

    private volatile int _friendCount;

    public event Action<string>? Log;
    /// <summary>The tunnel is up, for the first time or again.</summary>
    public event Action? Started;
    /// <summary>Number of friends connected to our server through the tunnel.</summary>
    public event Action<int>? FriendsChanged;
    public event Action<ulong, Presence>? PresenceChanged;
    /// <summary>Someone joined our server, or we joined theirs: offer to add them.</summary>
    public event Action<ulong, string>? PlayedWith;
    /// <summary>A friend invites us to the server they are hosting.</summary>
    public event Action<ulong, string, HostingInfo>? InviteReceived;

    /// <summary>This PC's node id (the join code), or 0 until the tunnel has started once.</summary>
    public ulong NodeId { get; private set; }
    public bool IsHosting { get { lock (_gate) return _host is not null; } }
    public int FriendCount => _friendCount;
    /// <summary>False while the tunnel is starting, also again after it died.</summary>
    public bool IsReady { get { lock (_gate) return _ready; } }
    /// <summary>Why friends don't work although the tunnel is up, or null.</summary>
    public string? FriendsProblem { get; private set; }

    // ---------- commands ----------

    /// <summary>Starts the tunnel if it isn't running. Throws with the reason if it can't.</summary>
    public async Task StartAsync(CancellationToken ct = default)
    {
        Task starting;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_starting is null || _starting.IsFaulted || _starting.IsCanceled) _starting = Task.Run(LaunchAsync);
            starting = _starting;
        }
        await starting.WaitAsync(ct);
    }

    /// <param name="contentPort">Local port of the shared-mods file server, or 0 when nothing is shared.</param>
    public async Task StartHostAsync(int httpPort, int gamePort, int contentPort)
    {
        var msg = new TunnelMessage { Op = TunnelMessage.HostStart, HttpPort = httpPort, GamePort = gamePort, ContentPort = contentPort };
        lock (_gate) _host = msg;
        try { await CommandAsync(msg); }
        catch (Exception)
        {
            lock (_gate) _host = null;
            throw;
        }
    }

    public Task StopHostAsync()
    {
        lock (_gate)
        {
            if (_host is null) return Task.CompletedTask;
            _host = null;
            _friendCount = 0;
            if (!_ready) return Task.CompletedTask; // a tunnel that is starting isn't told to host any more
        }
        return StopAsync(TunnelMessage.HostStop);
    }

    /// <summary>Makes the host's server appear on this PC. Throws if another program uses the ports.</summary>
    public async Task StartJoinAsync(ulong hostId, int httpPort, int gamePort, int contentPort)
    {
        var msg = new TunnelMessage
        {
            Op = TunnelMessage.JoinStart, Node = hostId, HttpPort = httpPort, GamePort = gamePort, ContentPort = contentPort,
        };
        lock (_gate) _join = msg;
        try { await CommandAsync(msg); }
        catch (Exception)
        {
            lock (_gate) _join = null;
            throw;
        }
    }

    /// <summary>Returns once the local ports are free again, so a server can be started on them.</summary>
    public Task StopJoinAsync()
    {
        lock (_gate)
        {
            if (_join is null) return Task.CompletedTask;
            _join = null;
            if (!_ready) return Task.CompletedTask;
        }
        return StopAsync(TunnelMessage.JoinStop);
    }

    /// <summary>Our name and what we host, shown to friends right away.</summary>
    public void SetSelf(string name, HostingInfo? hosting)
    {
        lock (_gate)
        {
            _self = new TunnelMessage { Op = TunnelMessage.Self, Text = name, Hosting = hosting };
            if (_ready) Write(_self);
        }
    }

    public void SetFriend(ulong id, string name)
    {
        lock (_gate)
        {
            _friends[id] = name;
            if (_ready) Write(FriendMessage(id, name));
        }
    }

    public void RemoveFriend(ulong id)
    {
        lock (_gate)
        {
            _friends.TryRemove(id, out _);
            if (_ready) Write(new TunnelMessage { Op = TunnelMessage.FriendRemove, Node = id });
        }
        _presence.TryRemove(id, out _);
    }

    public Presence? GetPresence(ulong id) => _presence.GetValueOrDefault(id);

    /// <summary>After joining a friend's server: let them know who we are.</summary>
    public void SayHi(ulong hostId)
    {
        lock (_gate)
            if (_ready) Write(new TunnelMessage { Op = TunnelMessage.Hi, Node = hostId });
    }

    /// <summary>Invites a friend to our server. False if we aren't hosting or they didn't answer.</summary>
    public async Task<bool> InviteAsync(ulong id)
    {
        try { return (await RequestAsync(new TunnelMessage { Op = TunnelMessage.Invite, Node = id })).Ok; }
        catch (IOException) { return false; }
    }

    // ---------- process ----------

    private async Task LaunchAsync()
    {
        var reply = await RequestAsync(new TunnelMessage { Op = TunnelMessage.Start }, spawn: true);
        lock (_gate)
        {
            if (_process is null) throw new TunnelDiedException("The built-in tunnel stopped unexpectedly.");
            NodeId = reply.Node;
            FriendsProblem = reply.Text;
            _ready = true;
            Write(_self);
            foreach (var (id, name) in _friends) Write(FriendMessage(id, name));
            // Only set here when this is a restart. Nobody waits for the answer, so a failure is logged.
            if (_host is not null) Resend(_host);
            if (_join is not null) Resend(_join);
        }
        Started?.Invoke();
    }

    /// <summary>Call with _gate held.</summary>
    private void Spawn()
    {
        var exe = Environment.ProcessPath ?? throw new IOException("AcHost.exe was not found.");
        var utf8 = new UTF8Encoding(false);
        var psi = new ProcessStartInfo(exe, TunnelWorker.Argument)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            StandardInputEncoding = utf8,
            StandardOutputEncoding = utf8,
        };
        var p = Process.Start(psi) ?? throw new IOException("The tunnel process did not start.");
        p.StandardInput.AutoFlush = true;
        _process = p;
        new Thread(() => ReadLoop(p)) { IsBackground = true, Name = "tunnel-process" }.Start();
        // Only a second safety net: it also ends by itself when our end of its stdin closes.
        try { KillOnExitJob.Add(p); } catch (Exception) { /* it ended already; ReadLoop notices */ }
    }

    private void ReadLoop(Process p)
    {
        try
        {
            while (p.StandardOutput.ReadLine() is { } line)
                if (TunnelMessage.Parse(line) is { } msg) Handle(msg);
        }
        catch (Exception) { /* the process is gone */ }
        OnExited(p);
    }

    private void Handle(TunnelMessage msg)
    {
        switch (msg.Op)
        {
            case TunnelMessage.Reply:
                if (_pending.TryRemove(msg.Id, out var waiting)) waiting.TrySetResult(msg);
                break;
            case TunnelMessage.Log when msg.Text is not null:
                Log?.Invoke(msg.Text);
                break;
            case TunnelMessage.Friends:
                _friendCount = msg.Count;
                FriendsChanged?.Invoke(msg.Count);
                break;
            case TunnelMessage.PresenceChanged when msg.Presence is not null:
                if (!_friends.ContainsKey(msg.Node)) break; // removed in the meantime
                _presence[msg.Node] = msg.Presence;
                PresenceChanged?.Invoke(msg.Node, msg.Presence);
                break;
            case TunnelMessage.PlayedWith when msg.Text is not null:
                PlayedWith?.Invoke(msg.Node, msg.Text);
                break;
            case TunnelMessage.Invited when msg is { Text: not null, Hosting: not null }:
                InviteReceived?.Invoke(msg.Node, msg.Text, msg.Hosting);
                break;
        }
    }

    private void OnExited(Process p)
    {
        // Its ports must be free and its identity released before another one starts.
        try { if (!p.WaitForExit(10_000)) p.Kill(); p.WaitForExit(2000); } catch (Exception) { }
        var code = 0;
        try { code = p.ExitCode; } catch (Exception) { }

        bool disposed, serving;
        TimeSpan delay;
        lock (_gate)
        {
            if (_process != p) return;
            _process = null;
            _ready = false;
            _starting = null;
            disposed = _disposed;
            serving = _host is not null || _join is not null;

            var now = DateTime.UtcNow;
            while (_crashes.Count > 0 && now - _crashes.Peek() > TimeSpan.FromMinutes(5)) _crashes.Dequeue();
            _crashes.Enqueue(now);
            delay = TimeSpan.FromSeconds(Math.Min(30, 1 << Math.Min(_crashes.Count - 1, 5))); // 1, 2, 4 ... 30 s

            // Inside the lock: a request sent to the next process must not be failed here.
            foreach (var id in _pending.Keys)
                if (_pending.TryRemove(id, out var waiting))
                    waiting.TrySetException(new TunnelDiedException("The built-in tunnel stopped unexpectedly."));
        }
        p.Dispose();
        if (disposed) return;

        Log?.Invoke($"The built-in tunnel stopped unexpectedly (code 0x{code:X8}). Starting it again..." +
                    (serving ? " Friends connected with the join code have to join again. The server itself keeps running." : ""));
        _friendCount = 0;
        FriendsChanged?.Invoke(0);
        foreach (var (id, presence) in _presence)
        {
            if (!presence.Online) continue;
            var offline = presence with { Online = false, Hosting = null };
            _presence[id] = offline;
            PresenceChanged?.Invoke(id, offline);
        }
        _ = RestartAsync(delay);
    }

    private async Task RestartAsync(TimeSpan delay)
    {
        for (var first = true; ; first = false)
        {
            try
            {
                await Task.Delay(delay, _closing.Token);
                await StartAsync(_closing.Token);
                Log?.Invoke("The built-in tunnel is running again.");
                return;
            }
            catch (Exception) when (_closing.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                // If the process died, OnExited has already scheduled the next try. A Win32Exception
                // means there was no process at all, e.g. because AcHost.exe was renamed.
                if (ex is not Win32Exception)
                    lock (_gate) if (_process is null) return;
                if (first) Log?.Invoke($"The built-in tunnel could not start again: {ex.Message} Trying again every 30 seconds.");
                delay = TimeSpan.FromSeconds(30); // e.g. no internet right now
            }
        }
    }

    // ---------- messages ----------

    private static TunnelMessage FriendMessage(ulong id, string name) =>
        new() { Op = TunnelMessage.FriendSet, Node = id, Text = name };

    /// <summary>Sends a message and waits for its answer. Throws IOException if it failed or the process died.</summary>
    private async Task<TunnelMessage> RequestAsync(TunnelMessage msg, bool spawn = false)
    {
        var answer = new TaskCompletionSource<TunnelMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            if (_disposed) throw new IOException("AC Host is closing.");
            if (_process is null)
            {
                if (!spawn) throw new TunnelDiedException("The built-in tunnel is not running.");
                Spawn();
            }
            msg.Id = ++_lastId;
            _pending[msg.Id] = answer;
            Write(msg);
        }
        var reply = await answer.Task;
        return reply.Error is { } error ? throw new IOException(error) : reply;
    }

    private sealed class TunnelDiedException(string message) : IOException(message);

    /// <summary>
    /// Starts hosting or joining. If the tunnel dies meanwhile, tries once more with the next one. If it
    /// doesn't answer, it hangs: it is ended (and started again), so nothing waits for it forever.
    /// </summary>
    private async Task CommandAsync(TunnelMessage msg)
    {
        for (var retry = true; ; retry = false)
        {
            try
            {
                await RequestAsync(msg).WaitAsync(CommandTimeout);
                return;
            }
            catch (TunnelDiedException) when (retry) { await StartAsync(); }
            catch (TimeoutException)
            {
                lock (_gate)
                    try { _process?.Kill(); } catch (Exception) { /* just ended */ }
                throw new IOException("The built-in tunnel did not answer. Try again.");
            }
        }
    }

    /// <summary>Call with _gate held.</summary>
    private void Resend(TunnelMessage msg)
    {
        var answer = new TaskCompletionSource<TunnelMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        msg.Id = ++_lastId;
        _pending[msg.Id] = answer;
        Write(msg);
        _ = LogFailureAsync(answer.Task);
    }

    private async Task LogFailureAsync(Task<TunnelMessage> answer)
    {
        try { if ((await answer).Error is { } error) Log?.Invoke("Built-in tunnel: " + error); }
        catch (IOException) { /* it died again, which is logged there */ }
    }

    /// <summary>Stopping must never fail or hang the app; a dead process has nothing left to stop.</summary>
    private async Task StopAsync(string op)
    {
        try { await RequestAsync(new TunnelMessage { Op = op }).WaitAsync(StopTimeout); }
        catch (Exception ex) when (ex is IOException or TimeoutException) { }
    }

    /// <summary>Call with _gate held, so lines don't mix.</summary>
    private void Write(TunnelMessage msg)
    {
        try { _process?.StandardInput.WriteLine(msg.ToLine()); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { /* OnExited deals with it */ }
    }

    /// <summary>Tells friends we went offline and ends the process. Takes at most about 3 seconds.</summary>
    public void Dispose()
    {
        Process? p;
        bool ready;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            p = _process;
            ready = _ready;
            Write(new TunnelMessage { Op = TunnelMessage.Quit });
        }
        _closing.Cancel();
        if (p is null) return;
        // While it is still starting it can't hear us, and no friend has seen us yet.
        try { if (!ready || !p.WaitForExit(3000)) p.Kill(); }
        catch (Exception) { /* already gone */ }
    }
}
