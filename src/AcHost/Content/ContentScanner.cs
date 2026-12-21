using System.IO;
using System.Text.Json;

namespace AcHost.Content;

public sealed record CarInfo(string Id, string Name, IReadOnlyList<string> Skins)
{
    /// <summary>Full path of a skin's preview.jpg, or null when no skin has one.</summary>
    public string? Preview { get; init; }

    public override string ToString() => Name;
}

/// <summary>A track, or one layout of a track. Layout is empty for single-layout tracks.</summary>
public sealed record TrackInfo(string Id, string Layout, string Name, int? Pitboxes)
{
    /// <summary>Full path of the layout's preview.png (a photo of the track), or null.</summary>
    public string? Preview { get; init; }
    /// <summary>Full path of the layout's outline.png (the track map), or null.</summary>
    public string? Outline { get; init; }
    public string PitsText => Pitboxes is { } p ? $"{p} pits" : "";

    public override string ToString() => Pitboxes is { } p ? $"{Name}  ({p} pits)" : Name;
}

/// <summary>Reads installed cars and tracks from the game's content folder (ui_*.json files).</summary>
public static class ContentScanner
{
    private static readonly JsonDocumentOptions Lenient = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    public static List<CarInfo> ScanCars(string acPath)
    {
        var cars = new List<CarInfo>();
        foreach (var dir in Directory.EnumerateDirectories(Path.Combine(acPath, "content", "cars")))
        {
            var id = Path.GetFileName(dir);
            var skinsDir = Path.Combine(dir, "skins");
            var skins = Directory.Exists(skinsDir)
                ? Directory.EnumerateDirectories(skinsDir).Select(Path.GetFileName).OfType<string>().ToList()
                : new List<string>();
            var name = ReadString(Path.Combine(dir, "ui", "ui_car.json"), "name") ?? id;
            var preview = skins.Select(skin => Path.Combine(skinsDir, skin, "preview.jpg")).FirstOrDefault(File.Exists);
            cars.Add(new CarInfo(id, name, skins) { Preview = preview });
        }
        return cars.OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>True when the car's physics are packed in data.acd. Some mods only have an unpacked data
    /// folder; AssettoServer refuses to start with those unless its check is off.</summary>
    public static bool HasPackedData(string acPath, string carId) =>
        File.Exists(Path.Combine(acPath, "content", "cars", carId, "data.acd"));

    public static List<TrackInfo> ScanTracks(string acPath)
    {
        var tracks = new List<TrackInfo>();
        foreach (var dir in Directory.EnumerateDirectories(Path.Combine(acPath, "content", "tracks")))
        {
            var id = Path.GetFileName(dir);
            var ui = Path.Combine(dir, "ui");
            var single = Path.Combine(ui, "ui_track.json");
            if (File.Exists(single))
            {
                tracks.Add(ReadTrack(single, id, ""));
                continue;
            }
            if (!Directory.Exists(ui)) continue;
            foreach (var layoutDir in Directory.EnumerateDirectories(ui))
            {
                var file = Path.Combine(layoutDir, "ui_track.json");
                var layout = Path.GetFileName(layoutDir);
                // A layout is only usable if the track has a matching data folder.
                if (File.Exists(file) && Directory.Exists(Path.Combine(dir, layout)))
                    tracks.Add(ReadTrack(file, id, layout));
            }
        }
        return tracks.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static TrackInfo ReadTrack(string file, string id, string layout)
    {
        var fallback = layout == "" ? id : $"{id} ({layout})";
        var name = ReadString(file, "name") ?? fallback;
        int? pits = int.TryParse(ReadString(file, "pitboxes"), out var p) && p > 0 ? p : null;
        var ui = Path.GetDirectoryName(file)!;
        return new TrackInfo(id, layout, name, pits)
        {
            Preview = ExistingOrNull(Path.Combine(ui, "preview.png")),
            Outline = ExistingOrNull(Path.Combine(ui, "outline.png")),
        };
    }

    private static string? ExistingOrNull(string path) => File.Exists(path) ? path : null;

    /// <summary>Reads one top-level property as text. Kunos/mod ui files are often slightly malformed.</summary>
    internal static string? ReadString(string file, string property)
    {
        if (!File.Exists(file)) return null;
        try
        {
            var text = File.ReadAllText(file);
            // Some files contain raw tabs/newlines inside strings, which strict JSON rejects.
            text = text.Replace("\t", " ").Replace("\r", " ").Replace("\n", " ");
            using var doc = JsonDocument.Parse(text, Lenient);
            if (!doc.RootElement.TryGetProperty(property, out var value)) return null;
            var s = value.ValueKind switch
            {
                JsonValueKind.String => value.GetString(),
                JsonValueKind.Number => value.GetRawText(),
                _ => null,
            };
            return string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        }
        catch (Exception)
        {
            return null;
        }
    }
}
