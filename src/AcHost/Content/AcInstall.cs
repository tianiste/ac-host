using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace AcHost.Content;

/// <summary>Finds the Assetto Corsa install through Steam's library folders.</summary>
public static partial class AcInstall
{
    private const string AcFolder = @"steamapps\common\assettocorsa";

    public static string? Find()
    {
        foreach (var library in SteamLibraries())
        {
            var path = Path.Combine(library, AcFolder);
            if (IsAcFolder(path)) return path;
        }
        return null;
    }

    public static bool IsAcFolder(string? path) =>
        !string.IsNullOrWhiteSpace(path)
        && Directory.Exists(Path.Combine(path, "content", "cars"))
        && Directory.Exists(Path.Combine(path, "content", "tracks"));

    private static IEnumerable<string> SteamLibraries()
    {
        var steam = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string;
        if (string.IsNullOrWhiteSpace(steam)) yield break;
        steam = steam.Replace('/', '\\');
        yield return steam;

        var vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
        if (!File.Exists(vdf)) yield break;
        foreach (Match m in PathEntry().Matches(File.ReadAllText(vdf)))
            yield return m.Groups[1].Value.Replace(@"\\", @"\");
    }

    [GeneratedRegex("\"path\"\\s+\"(.+?)\"")]
    private static partial Regex PathEntry();
}
