using System.Collections.Concurrent;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using AcHost.Server;

namespace AcHost.Content;

/// <summary>
/// A small HTTP file server on 127.0.0.1 that hands the host's shared mods to friends as zip files.
/// Friends reach it only through the built-in tunnel. It serves only the mods the host ticked,
/// by id, never arbitrary paths. Zips are cached in %LOCALAPPDATA%\AcHost\shared and rebuilt when
/// the mod's folder changes.
/// </summary>
public sealed class ContentServer : IDisposable
{
    private readonly Dictionary<string, SharedItem> _items;
    private readonly int _port;
    private readonly ConcurrentDictionary<string, Lazy<Task<string>>> _zips = new();
    private TcpListener? _listener;
    private volatile bool _running;

    public event Action<string>? Log;

    public static string CacheDir => Path.Combine(ServerInstall.DataDir, "shared");

    public ContentServer(int port, IEnumerable<SharedItem> items)
    {
        _port = port;
        _items = items.ToDictionary(i => i.Key);
    }

    /// <summary>Opens the port. Throws if another program already uses it.</summary>
    public void Start()
    {
        try
        {
            _listener = new TcpListener(IPAddress.Loopback, _port);
            _listener.Start();
        }
        catch (SocketException ex) when (ex.SocketErrorCode == SocketError.AddressAlreadyInUse)
        {
            throw new InvalidOperationException($"Port {_port} is already in use on this PC, so mods can't be shared from it.");
        }
        _running = true;
        new Thread(AcceptLoop) { IsBackground = true, Name = "content-server" }.Start();
    }

    /// <summary>Packs every shared mod now, so the first friend doesn't have to wait for it.</summary>
    public void PrepareInBackground()
    {
        foreach (var item in _items.Values) _ = ZipAsync(item).ContinueWith(_ => { }, TaskScheduler.Default);
    }

    private void AcceptLoop()
    {
        while (_running)
        {
            Socket s;
            try { s = _listener!.AcceptSocket(); }
            catch (Exception) { return; } // listener stopped
            new Thread(() => Serve(s)) { IsBackground = true, Name = "content-request" }.Start();
        }
    }

    private void Serve(Socket socket)
    {
        using var stream = new NetworkStream(socket, ownsSocket: true);
        try
        {
            stream.ReadTimeout = 15000;
            var request = ReadHead(stream);
            if (request is null) return;
            var (method, path, rangeStart, rangeEnd) = request.Value;

            if (method is not ("GET" or "HEAD") || !TryFind(path, out var item))
            {
                WriteStatus(stream, "404 Not Found", "That mod is not shared by this server.");
                return;
            }

            string zip;
            try { zip = ZipAsync(item).GetAwaiter().GetResult(); }
            catch (Exception ex)
            {
                WriteStatus(stream, "500 Internal Server Error", ex.Message);
                return;
            }

            using var file = new FileStream(zip, FileMode.Open, FileAccess.Read, FileShare.Read);
            var length = file.Length;
            var start = rangeStart is { } r && r > 0 && r < length ? r : 0;
            var end = rangeEnd is { } e && e >= start && e < length - 1 ? e : length - 1;
            var partial = start > 0 || end < length - 1;
            var status = partial ? "206 Partial Content" : "200 OK";
            var head = new StringBuilder()
                .Append($"HTTP/1.1 {status}\r\n")
                .Append("Content-Type: application/zip\r\n")
                .Append($"Content-Disposition: attachment; filename=\"{Uri.EscapeDataString(item.Id)}.zip\"\r\n")
                .Append("Accept-Ranges: bytes\r\n")
                .Append($"Content-Length: {end - start + 1}\r\n");
            if (partial) head.Append($"Content-Range: bytes {start}-{end}/{length}\r\n");
            head.Append("Connection: close\r\n\r\n");
            var headBytes = Encoding.ASCII.GetBytes(head.ToString());
            stream.Write(headBytes);
            if (method == "HEAD") return;

            if (start == 0) Log?.Invoke($"A friend is downloading {item.Name} ({Size(length)}).");
            file.Position = start;
            var left = end - start + 1;
            var buf = new byte[1 << 16];
            while (left > 0)
            {
                var n = file.Read(buf, 0, (int)Math.Min(buf.Length, left));
                if (n <= 0) break;
                stream.Write(buf, 0, n);
                left -= n;
            }
            if (end == length - 1) Log?.Invoke($"A friend finished downloading {item.Name}.");
        }
        catch (Exception) { /* friend went away mid-download */ }
    }

    private bool TryFind(string path, out SharedItem item)
    {
        item = null!;
        // "/cars/<id>.zip" or "/tracks/<id>.zip"
        var parts = path.Split('?')[0].TrimStart('/').Split('/');
        if (parts.Length != 2 || !parts[1].EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) return false;
        var id = Uri.UnescapeDataString(parts[1][..^4]);
        return _items.TryGetValue(ContentShare.Key(parts[0], id), out item!);
    }

    /// <summary>Reads the request line and headers. Returns method, path and a "bytes=N-" or "bytes=N-M" range.</summary>
    private static (string Method, string Path, long? RangeStart, long? RangeEnd)? ReadHead(Stream stream)
    {
        var buf = new byte[8192];
        var n = 0;
        while (n < buf.Length)
        {
            var read = stream.Read(buf, n, buf.Length - n);
            if (read <= 0) return null;
            n += read;
            if (Encoding.ASCII.GetString(buf, 0, n).Contains("\r\n\r\n")) break;
        }
        var lines = Encoding.ASCII.GetString(buf, 0, n).Split("\r\n");
        var first = lines[0].Split(' ');
        if (first.Length < 2) return null;

        long? start = null, end = null;
        foreach (var line in lines.Skip(1))
        {
            if (!line.StartsWith("Range:", StringComparison.OrdinalIgnoreCase)) continue;
            var value = line[6..].Trim();
            if (!value.StartsWith("bytes=") || value.Contains(',')) continue;
            var dash = value.IndexOf('-');
            if (dash < 7 || !long.TryParse(value[6..dash], out var s)) continue;
            start = s;
            if (dash < value.Length - 1 && long.TryParse(value[(dash + 1)..], out var e)) end = e;
        }
        return (first[0].ToUpperInvariant(), first[1], start, end);
    }

    private static void WriteStatus(Stream stream, string status, string message)
    {
        var body = Encoding.UTF8.GetBytes(message);
        var head = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 {status}\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
        stream.Write(head);
        stream.Write(body);
    }

    /// <summary>The mod's zip, packed once per change of its folder. Concurrent requests share one packing.</summary>
    private Task<string> ZipAsync(SharedItem item)
    {
        var lazy = _zips.GetOrAdd(item.Key, _ => new Lazy<Task<string>>(() => Task.Run(() => Pack(item))));
        var task = lazy.Value;
        // A failed packing is retried by the next request.
        task.ContinueWith(_ => _zips.TryRemove(new KeyValuePair<string, Lazy<Task<string>>>(item.Key, lazy)),
            TaskContinuationOptions.OnlyOnFaulted);
        return task;
    }

    private string Pack(SharedItem item)
    {
        if (!Directory.Exists(item.Folder)) throw new DirectoryNotFoundException($"{item.Folder} does not exist.");
        var dir = Path.Combine(CacheDir, item.Kind);
        Directory.CreateDirectory(dir);
        var zip = Path.Combine(dir, item.Id + ".zip");
        var sigFile = zip + ".sig";

        var files = Directory.EnumerateFiles(item.Folder, "*", SearchOption.AllDirectories)
            .Select(f => new FileInfo(f)).ToList();
        var signature = $"{files.Count}|{files.Sum(f => f.Length)}|{(files.Count == 0 ? 0 : files.Max(f => f.LastWriteTimeUtc.Ticks))}";
        if (File.Exists(zip) && File.Exists(sigFile) && File.ReadAllText(sigFile) == signature) return zip;

        Log?.Invoke($"Packing {item.Name} for friends who don't have it...");
        var tmp = zip + ".tmp";
        using (var fs = File.Create(tmp))
        using (var archive = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            foreach (var f in files)
            {
                var rel = Path.GetRelativePath(item.Folder, f.FullName).Replace('\\', '/');
                archive.CreateEntryFromFile(f.FullName, $"content/{item.Kind}/{item.Id}/{rel}", CompressionLevel.Fastest);
            }
        }
        File.Move(tmp, zip, overwrite: true);
        File.WriteAllText(sigFile, signature);
        Log?.Invoke($"{item.Name} is ready to share ({Size(new FileInfo(zip).Length)}).");
        return zip;
    }

    private static string Size(long bytes) =>
        bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):F1} GB" : $"{bytes / (double)(1L << 20):F0} MB";

    public void Dispose()
    {
        _running = false;
        try { _listener?.Stop(); } catch (Exception) { }
    }
}
