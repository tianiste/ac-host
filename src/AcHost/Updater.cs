using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using AcHost.Server;

namespace AcHost;

/// <summary>
/// Gets new releases from GitHub. The download is checked and kept in the data folder; AcHost.exe itself
/// is only replaced when the app exits (<see cref="Apply"/>), so an update never interrupts a server.
/// </summary>
public sealed class Updater
{
    public const string ReleasesPage = "https://github.com/tianiste/ac-host/releases/latest";
    private const string LatestRelease = "https://api.github.com/repos/tianiste/ac-host/releases/latest";
    private const string AssetName = "AcHost.exe";

    private static string StageDir => Path.Combine(ServerInstall.DataDir, "update");

    private readonly string? _exe = Environment.ProcessPath;
    private string? _staged;

    public static Version Current { get; } = Normalize(typeof(Updater).Assembly.GetName().Version ?? new Version(0, 0));

    /// <summary>False for a build from source, which has its AcHost.dll next to it: only the release exe updates itself.</summary>
    public bool IsSupported { get; } =
        Environment.ProcessPath is not null && !File.Exists(Path.Combine(AppContext.BaseDirectory, "AcHost.dll"));

    /// <summary>The new version that was found, or null.</summary>
    public Version? Available { get; private set; }

    /// <summary>The new version is downloaded and checked. False with <see cref="Available"/> set: it has to be installed by hand.</summary>
    public bool IsReady => _staged is not null;

    /// <summary>Looks for a newer release and downloads it. Throws if GitHub can't be reached or the download is damaged.</summary>
    public async Task CheckAsync(IProgress<string> log, CancellationToken ct = default)
    {
        using var http = new HttpClient();
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("AcHost", Current.ToString()));

        using var json = JsonDocument.Parse(await http.GetStringAsync(LatestRelease, ct));
        var release = json.RootElement;
        if (!Version.TryParse(release.GetProperty("tag_name").GetString()?.TrimStart('v'), out var parsed)) return;
        var version = Normalize(parsed);
        if (version <= Current || (version == Available && IsReady)) return;

        var asset = release.GetProperty("assets").EnumerateArray()
            .FirstOrDefault(a => a.GetProperty("name").GetString() == AssetName);
        if (asset.ValueKind == JsonValueKind.Undefined) return; // a release without the exe

        if (!CanReplaceExe())
        {
            if (version != Available)
                log.Report($"AC Host {version} is available, but the folder of AcHost.exe is read-only. Download it by hand.");
            Available = version;
            return;
        }

        const string prefix = "sha256:";
        var digest = asset.TryGetProperty("digest", out var d) ? d.GetString() : null;
        if (digest is null || !digest.StartsWith(prefix, StringComparison.Ordinal))
            throw new InvalidDataException("the release has no checksum.");
        var sha256 = digest[prefix.Length..];

        Directory.CreateDirectory(StageDir);
        var staged = Path.Combine(StageDir, $"AcHost-{version}.exe");
        // It may be left from last time, when the app didn't exit normally.
        if (!File.Exists(staged) || !await HasHashAsync(staged, sha256, ct))
        {
            log.Report($"Downloading AC Host {version}...");
            var part = staged + ".part";
            using (var response = await http.GetAsync(asset.GetProperty("browser_download_url").GetString(),
                       HttpCompletionOption.ResponseHeadersRead, ct))
            {
                response.EnsureSuccessStatusCode();
                await using var file = File.Create(part);
                await response.Content.CopyToAsync(file, ct);
            }
            if (!await HasHashAsync(part, sha256, ct))
            {
                File.Delete(part);
                throw new InvalidDataException("the download is damaged.");
            }
            File.Move(part, staged, overwrite: true);
        }
        _staged = staged;
        Available = version;
        log.Report($"AC Host {version} is ready. It is installed when you close AC Host.");
    }

    /// <summary>
    /// Puts the downloaded version in place of AcHost.exe. Windows doesn't let a running exe be overwritten,
    /// but it can be renamed; <see cref="CleanUpAsync"/> deletes it on the next start.
    /// Call it last: the tunnel process is started from the same path.
    /// </summary>
    /// <returns>False if it didn't work; the old version is then still in place.</returns>
    public bool Apply()
    {
        if (_staged is null || _exe is null) return false;
        string old = _exe + ".old", next = _exe + ".new";
        try
        {
            // Copied first, as the data folder can be on another drive. Then there are only two quick renames.
            File.Copy(_staged, next, overwrite: true);
            File.Move(_exe, old, overwrite: true);
            try { File.Move(next, _exe); }
            catch (Exception)
            {
                File.Move(old, _exe);
                throw;
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Deletes what the last update left behind.</summary>
    public async Task CleanUpAsync()
    {
        if (!IsSupported) return;
        for (var i = 0; i < 10; i++)
        {
            try
            {
                File.Delete(_exe + ".old");
                File.Delete(_exe + ".new");
                if (Directory.Exists(StageDir))
                    foreach (var file in Directory.EnumerateFiles(StageDir))
                        if (!Version.TryParse(Path.GetFileNameWithoutExtension(file).Replace("AcHost-", ""), out var v) || v <= Current)
                            File.Delete(file);
                return;
            }
            // The old version may need a moment to exit.
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { await Task.Delay(2000); }
        }
    }

    private bool CanReplaceExe()
    {
        try
        {
            using (File.Create(_exe + ".new", 1, FileOptions.DeleteOnClose)) { }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private static async Task<bool> HasHashAsync(string path, string sha256, CancellationToken ct)
    {
        await using var file = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(file, ct)).Equals(sha256, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>0.8, 0.8.0 and 0.8.0.0 are the same version.</summary>
    private static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0));
}
