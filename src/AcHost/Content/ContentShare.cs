using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AcHost.Content;

/// <summary>How the host shares one mod (a car or a track) with friends who don't have it.</summary>
public sealed class ModShare
{
    /// <summary>Send the files from this PC through the built-in tunnel.</summary>
    public bool FromPc { get; set; }
    /// <summary>A download link the host pasted. Used instead of FromPc when set, as it works for everyone.</summary>
    public string Url { get; set; } = "";
}

/// <summary>A car or track folder this PC serves to friends. Kind is "cars" or "tracks".</summary>
public sealed record SharedItem(string Kind, string Id, string Name, string Folder)
{
    public string Key => ContentShare.Key(Kind, Id);
}

/// <summary>
/// Writes AssettoServer's cfg/cm_content/content.json. Content Manager reads it through the
/// server's details and offers "Install" for cars and tracks the player is missing.
/// </summary>
public static class ContentShare
{
    public const string Cars = "cars", Tracks = "tracks";

    /// <summary>
    /// Serving mods from this PC through the tunnel. Off since 0.5.1, because libzt crashed during
    /// downloads. The cause is fixed since 0.7.1 (docs/decisions.md, 2026-12-14), but a download with
    /// Content Manager has not been tested again yet, so only download links are offered.
    /// </summary>
    public static readonly bool PcSharingAvailable = false;

    public static string Key(string kind, string id) => $"{kind}/{id}".ToLowerInvariant();

    /// <summary>Where a friend's Content Manager downloads a mod served by this PC (through their tunnel).</summary>
    public static string LocalUrl(int port, string kind, string id) =>
        $"http://127.0.0.1:{port}/{kind}/{Uri.EscapeDataString(id)}.zip";

    public static bool IsLink(string? url) =>
        Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps);

    /// <summary>
    /// Writes (or removes) content.json for this session.
    /// </summary>
    /// <param name="servedFromPc">false when friends can't reach this PC's file server (tunnel off).</param>
    /// <returns>The mods this PC must serve.</returns>
    public static List<SharedItem> WriteManifest(string cfgDir, string acPath, TrackInfo track, IReadOnlyList<CarInfo> cars,
        IReadOnlyDictionary<string, ModShare> shares, int contentPort, bool servedFromPc)
    {
        var served = new List<SharedItem>();
        var root = new JsonObject();

        string? UrlFor(string kind, string id, string name)
        {
            if (!shares.TryGetValue(Key(kind, id), out var share)) return null;
            if (IsLink(share.Url)) return share.Url.Trim();
            if (!PcSharingAvailable || !share.FromPc || !servedFromPc) return null;
            served.Add(new SharedItem(kind, id, name, Path.Combine(acPath, "content", kind, id)));
            return LocalUrl(contentPort, kind, id);
        }

        var carEntries = new JsonObject();
        foreach (var car in cars)
        {
            if (KunosContent.IsKunosCar(car.Id)) continue;
            if (UrlFor(Cars, car.Id, car.Name) is not { } url) continue;
            var entry = new JsonObject { ["url"] = url };
            var version = ContentScanner.ReadString(Path.Combine(acPath, "content", Cars, car.Id, "ui", "ui_car.json"), "version");
            if (version is not null) entry["version"] = version;
            carEntries[car.Id] = entry;
        }
        if (carEntries.Count > 0) root["cars"] = carEntries;

        if (!KunosContent.IsKunosTrack(track.Id) && UrlFor(Tracks, track.Id, track.Name) is { } trackUrl)
        {
            var entry = new JsonObject { ["url"] = trackUrl };
            var ui = Path.Combine(acPath, "content", Tracks, track.Id, "ui");
            var version = ContentScanner.ReadString(
                track.Layout == "" ? Path.Combine(ui, "ui_track.json") : Path.Combine(ui, track.Layout, "ui_track.json"), "version");
            if (version is not null) entry["version"] = version;
            root["track"] = entry;
        }

        var dir = Path.Combine(cfgDir, "cm_content");
        var file = Path.Combine(dir, "content.json");
        if (root.Count == 0)
        {
            if (File.Exists(file)) File.Delete(file);
            return served;
        }
        Directory.CreateDirectory(dir);
        File.WriteAllText(file, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
        return served;
    }
}
