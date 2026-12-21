using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using AcHost.Content;

namespace AcHost.Server;

public sealed class HostSettings
{
    public string ServerName { get; set; } = "AC Host";
    public string Password { get; set; } = "";
    public string AdminPassword { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public int Slots { get; set; } = 8;
    public int SessionMinutes { get; set; } = 120;
    public int TcpUdpPort { get; set; } = 9600;
    public int HttpPort { get; set; } = 8081;
    /// <summary>Local port of the shared-mods file server; friends see it on the same port through the tunnel.</summary>
    public int ContentPort { get; set; } = 8082;
}

/// <summary>Writes server_cfg.ini and entry_list.ini in the format of the stock acServer cfg files.</summary>
public static partial class ConfigWriter
{
    public static void Write(string cfgDir, HostSettings s, TrackInfo track, IReadOnlyList<CarInfo> cars)
    {
        if (cars.Count == 0) throw new InvalidOperationException("Pick at least one car.");
        Directory.CreateDirectory(cfgDir);

        var slots = Math.Max(1, s.Slots);
        if (track.Pitboxes is { } pits) slots = Math.Min(slots, pits);

        var utf8 = new UTF8Encoding(false);
        File.WriteAllText(Path.Combine(cfgDir, "server_cfg.ini"), ServerCfg(s, track, cars, slots), utf8);
        File.WriteAllText(Path.Combine(cfgDir, "entry_list.ini"), EntryList(cars, slots), utf8);
    }

    /// <summary>
    /// Sets whether AssettoServer accepts cars without data.acd. Changes only that line of extra_cfg.yml,
    /// which AssettoServer creates on its first run and the user may have edited.
    /// </summary>
    public static void AllowMissingCarData(string cfgDir, bool allow)
    {
        var path = Path.Combine(cfgDir, "extra_cfg.yml");
        var value = allow ? "true" : "false";
        var text = File.Exists(path) ? File.ReadAllText(path) : "";
        string updated;
        if (MissingCarChecksums().IsMatch(text))
            updated = MissingCarChecksums().Replace(text, "${1}" + value, 1);
        else if (!allow)
            return; // off is the default
        else if (IgnoreErrorsSection().IsMatch(text))
            updated = IgnoreErrorsSection().Replace(text, "$0\n  MissingCarChecksums: true", 1);
        else if (text.Contains("IgnoreConfigurationErrors:"))
            throw new InvalidOperationException(
                $"Could not allow cars without data.acd: set MissingCarChecksums to true in {path} yourself, or remove those cars.");
        else // AssettoServer uses its defaults for everything that isn't in the file
            updated = text + (text.Length == 0 || text.EndsWith('\n') ? "" : "\n")
                + "IgnoreConfigurationErrors:\n  MissingCarChecksums: true\n";
        if (updated != text) File.WriteAllText(path, updated, new UTF8Encoding(false));
    }

    [GeneratedRegex(@"^([ \t]+MissingCarChecksums:[ \t]*)[^\s#]+", RegexOptions.Multiline)]
    private static partial Regex MissingCarChecksums();

    [GeneratedRegex(@"^IgnoreConfigurationErrors:[ \t]*(?=\r?$)", RegexOptions.Multiline)]
    private static partial Regex IgnoreErrorsSection();

    private static string ServerCfg(HostSettings s, TrackInfo track, IReadOnlyList<CarInfo> cars, int slots) => $"""
        [SERVER]
        NAME={Clean(s.ServerName, "AC Host")}
        CARS={string.Join(';', cars.Select(c => c.Id))}
        CONFIG_TRACK={track.Layout}
        TRACK={track.Id}
        SUN_ANGLE=48
        PASSWORD={Clean(s.Password, "")}
        ADMIN_PASSWORD={Clean(s.AdminPassword, "")}
        UDP_PORT={s.TcpUdpPort}
        TCP_PORT={s.TcpUdpPort}
        HTTP_PORT={s.HttpPort}
        PICKUP_MODE_ENABLED=1
        LOOP_MODE=1
        SLEEP_TIME=1
        CLIENT_SEND_INTERVAL_HZ=18
        SEND_BUFFER_SIZE=0
        RECV_BUFFER_SIZE=0
        RACE_OVER_TIME=180
        KICK_QUORUM=85
        VOTING_QUORUM=80
        VOTE_DURATION=20
        BLACKLIST_MODE=1
        FUEL_RATE=100
        DAMAGE_MULTIPLIER=100
        TYRE_WEAR_RATE=100
        ALLOWED_TYRES_OUT=2
        ABS_ALLOWED=1
        TC_ALLOWED=1
        STABILITY_ALLOWED=0
        AUTOCLUTCH_ALLOWED=1
        TYRE_BLANKETS_ALLOWED=0
        FORCE_VIRTUAL_MIRROR=0
        REGISTER_TO_LOBBY=0
        MAX_CLIENTS={slots}
        UDP_PLUGIN_LOCAL_PORT=0
        UDP_PLUGIN_ADDRESS=
        AUTH_PLUGIN_ADDRESS=
        LEGAL_TYRES=

        [PRACTICE]
        NAME=Practice
        TIME={Math.Clamp(s.SessionMinutes, 5, 1440)}
        IS_OPEN=1

        [DYNAMIC_TRACK]
        SESSION_START=95
        RANDOMNESS=2
        SESSION_TRANSFER=90
        LAP_GAIN=10

        [WEATHER_0]
        GRAPHICS=3_clear
        BASE_TEMPERATURE_AMBIENT=20
        BASE_TEMPERATURE_ROAD=8
        VARIATION_AMBIENT=1
        VARIATION_ROAD=1

        """;

    /// <summary>Spreads the slots over the chosen cars in turn, cycling through each car's skins.</summary>
    private static string EntryList(IReadOnlyList<CarInfo> cars, int slots)
    {
        var sb = new StringBuilder();
        var used = cars.ToDictionary(c => c.Id, _ => 0);
        for (var i = 0; i < slots; i++)
        {
            var car = cars[i % cars.Count];
            var skin = car.Skins.Count == 0 ? "" : car.Skins[used[car.Id]++ % car.Skins.Count];
            sb.Append($"""
                [CAR_{i}]
                MODEL={car.Id}
                SKIN={skin}
                SPECTATOR_MODE=0
                DRIVERNAME=
                TEAM=
                GUID=
                BALLAST=0
                RESTRICTOR=0


                """);
        }
        return sb.ToString();
    }

    private static string Clean(string? value, string fallback)
    {
        var v = new string((value ?? "").Where(ch => !char.IsControl(ch)).ToArray()).Trim();
        return v.Length == 0 ? fallback : v;
    }
}
