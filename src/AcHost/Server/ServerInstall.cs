using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;

namespace AcHost.Server;

/// <summary>
/// Downloads AssettoServer into the app's own data folder (never the game folder: its docs warn the
/// Steam SDK versions conflict) and links the game's content folder into it.
/// </summary>
public static class ServerInstall
{
    public static string DataDir { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AcHost");

    public static string Version { get; } =
        typeof(ServerInstall).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "AssettoServerVersion")?.Value ?? "v0.0.54";

    public static string ServerDir => Path.Combine(DataDir, "AssettoServer", Version);
    public static string ExePath => Path.Combine(ServerDir, "AssettoServer.exe");
    public static string CfgDir => Path.Combine(ServerDir, "cfg");

    private static string DownloadUrl =>
        $"https://github.com/compujuckel/AssettoServer/releases/download/{Version}/assetto-server-win-x64.zip";

    public static bool IsInstalled => File.Exists(ExePath);

    public static async Task InstallAsync(IProgress<string> log, CancellationToken ct = default)
    {
        if (IsInstalled) return;
        Directory.CreateDirectory(DataDir);
        var zip = Path.Combine(DataDir, $"assetto-server-{Version}.zip");
        var temp = ServerDir + ".tmp";
        try
        {
            log.Report($"Downloading AssettoServer {Version}...");
            using (var http = new HttpClient())
            {
                http.DefaultRequestHeaders.UserAgent.ParseAdd("AcHost/0.1");
                using var response = await http.GetAsync(DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
                response.EnsureSuccessStatusCode();
                await using var file = File.Create(zip);
                await response.Content.CopyToAsync(file, ct);
            }

            log.Report("Extracting...");
            if (Directory.Exists(temp)) Directory.Delete(temp, true);
            await ZipFile.ExtractToDirectoryAsync(zip, temp, ct);

            // The archive may hold the files at its root or inside one folder.
            var root = File.Exists(Path.Combine(temp, "AssettoServer.exe"))
                ? temp
                : Directory.EnumerateFiles(temp, "AssettoServer.exe", SearchOption.AllDirectories)
                    .Select(Path.GetDirectoryName).FirstOrDefault()
                  ?? throw new InvalidOperationException("AssettoServer.exe was not found in the download.");

            ct.ThrowIfCancellationRequested();
            // Moved into place in one step, so an interrupted install never looks installed.
            Directory.CreateDirectory(Path.GetDirectoryName(ServerDir)!);
            if (Directory.Exists(ServerDir)) Directory.Delete(ServerDir, true);
            Directory.Move(root, ServerDir);
            log.Report($"AssettoServer installed to {ServerDir}");
        }
        finally
        {
            // Also clears what a failed or cancelled download left behind.
            try
            {
                if (Directory.Exists(temp)) Directory.Delete(temp, true);
                File.Delete(zip);
            }
            catch (Exception) { /* overwritten by the next attempt */ }
        }
    }

    /// <summary>Makes ServerDir\content a junction to the game's content folder (no copy, no admin rights).</summary>
    public static void LinkContent(string acPath)
    {
        var link = Path.Combine(ServerDir, "content");
        var target = Path.Combine(acPath, "content");
        var info = new DirectoryInfo(link);

        if (info.Exists)
        {
            if (info.LinkTarget is { } current &&
                string.Equals(Path.GetFullPath(current).TrimEnd('\\'), Path.GetFullPath(target).TrimEnd('\\'),
                    StringComparison.OrdinalIgnoreCase))
                return;
            if (info.LinkTarget is null)
                throw new InvalidOperationException($"{link} is a real folder, not a link. Move it away and try again.");
            info.Delete(); // removes only the link, never the game's files
        }

        var psi = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var p = Process.Start(psi)!;
        var err = p.StandardError.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0) throw new InvalidOperationException($"Could not link the content folder: {err.Trim()}");
    }
}
