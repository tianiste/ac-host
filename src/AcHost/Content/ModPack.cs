using System.IO;
using System.IO.Compression;

namespace AcHost.Content;

/// <summary>
/// Packs several cars and a track into one zip laid out as content/&lt;cars|tracks&gt;/&lt;id&gt;/...,
/// the layout Content Manager installs from (drag the zip onto it, or Install from a server).
/// The host uploads it once and pastes one link for every mod in it.
/// </summary>
public static class ModPack
{
    /// <param name="items">Kind ("cars" or "tracks") and id of each mod.</param>
    /// <param name="progress">Called with the mod being packed.</param>
    /// <returns>The size of the finished zip in bytes.</returns>
    public static long Create(string zipPath, string acPath, IReadOnlyList<(string Kind, string Id, string Name)> items,
        IProgress<string>? progress = null, CancellationToken cancel = default)
    {
        foreach (var (kind, id, _) in items)
            if (!Directory.Exists(Folder(acPath, kind, id)))
                throw new DirectoryNotFoundException($"{Folder(acPath, kind, id)} does not exist.");

        var tmp = zipPath + ".tmp";
        try
        {
            using (var fs = File.Create(tmp))
            using (var archive = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                foreach (var (kind, id, name) in items)
                {
                    progress?.Report(name);
                    var folder = Folder(acPath, kind, id);
                    foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
                    {
                        cancel.ThrowIfCancellationRequested();
                        var rel = Path.GetRelativePath(folder, file).Replace('\\', '/');
                        archive.CreateEntryFromFile(file, $"content/{kind}/{id}/{rel}", CompressionLevel.Optimal);
                    }
                }
            }
            File.Move(tmp, zipPath, overwrite: true);
        }
        catch
        {
            try { File.Delete(tmp); } catch (IOException) { }
            throw;
        }
        return new FileInfo(zipPath).Length;
    }

    /// <summary>A file name for the pack, from the track's name.</summary>
    public static string DefaultFileName(string trackName)
    {
        var name = string.Concat(trackName.Split(Path.GetInvalidFileNameChars())).Trim();
        return (name.Length == 0 ? "AC Host mods" : $"AC Host mods - {name}") + ".zip";
    }

    private static string Folder(string acPath, string kind, string id) => Path.Combine(acPath, "content", kind, id);
}
