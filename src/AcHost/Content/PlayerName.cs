using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace AcHost.Content;

/// <summary>
/// The name friends see: the player's Assetto Corsa online name, so it matches what they see in game.
/// Order: Documents\Assetto Corsa\cfg\race.ini [REMOTE] NAME (written by AC/Content Manager when going
/// online), then [CAR_0] DRIVER_NAME, then the Steam persona name of the most recent Steam login.
/// </summary>
public static class PlayerName
{
    public static string Read()
    {
        try
        {
            var race = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                "Assetto Corsa", "cfg", "race.ini");
            if (File.Exists(race))
            {
                var ini = ReadIni(File.ReadAllLines(race));
                foreach (var (section, key) in new[] { ("REMOTE", "NAME"), ("CAR_0", "DRIVER_NAME") })
                    if (ini.TryGetValue($"{section}.{key}", out var v) && Clean(v) is { } name) return name;
            }
        }
        catch (Exception) { /* unreadable: try Steam */ }

        try
        {
            if (Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) is string steam)
            {
                var vdf = Path.Combine(steam, "config", "loginusers.vdf");
                if (File.Exists(vdf) && SteamPersona(File.ReadAllText(vdf)) is { } name) return name;
            }
        }
        catch (Exception) { }

        return Clean(Environment.UserName) ?? "Player";
    }

    private static Dictionary<string, string> ReadIni(IEnumerable<string> lines)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var section = "";
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.StartsWith('[') && line.EndsWith(']')) section = line[1..^1].Trim();
            else if (line.IndexOf('=') is > 0 and var i) result.TryAdd($"{section}.{line[..i].Trim()}", line[(i + 1)..].Trim());
        }
        return result;
    }

    /// <summary>The PersonaName of the user marked MostRecent, else of the latest Timestamp.</summary>
    private static string? SteamPersona(string vdf)
    {
        string? best = null;
        long bestTime = -1;
        foreach (Match user in Regex.Matches(vdf, "\"\\d{17}\"\\s*\\{([^}]*)\\}"))
        {
            var body = user.Groups[1].Value;
            var persona = Field(body, "PersonaName");
            if (Clean(persona) is not { } name) continue;
            if (Field(body, "MostRecent") == "1") return name;
            if (long.TryParse(Field(body, "Timestamp"), out var t) && t > bestTime) { bestTime = t; best = name; }
        }
        return best;

        static string? Field(string body, string key) =>
            Regex.Match(body, $"\"{key}\"\\s*\"([^\"]*)\"", RegexOptions.IgnoreCase) is { Success: true } m ? m.Groups[1].Value : null;
    }

    private static string? Clean(string? name)
    {
        var s = (name ?? "").Trim();
        if (s.Length == 0) return null;
        return s.Length > 32 ? s[..32] : s;
    }
}
