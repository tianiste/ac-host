using System.IO;
using System.Text.Json;
using AcHost.Content;
using AcHost.Server;

namespace AcHost;

public sealed class Preset
{
    public string Name { get; set; } = "";
    public string ServerName { get; set; } = "";
    public string Password { get; set; } = "";
    public string? TrackId { get; set; }
    public string? TrackLayout { get; set; }
    public string TrackName { get; set; } = "";
    public List<string> CarIds { get; set; } = new();
    public List<string> CarNames { get; set; } = new();
    public int Slots { get; set; } = 8;
    public int SessionMinutes { get; set; } = 120;
}

/// <summary>A friend: their join code (tunnel node id) and the name they last sent us.</summary>
public sealed class FriendRecord
{
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public DateTime? LastSeenUtc { get; set; }
}

public sealed class SavedSettings
{
    public List<FriendRecord> Friends { get; set; } = new();
    /// <summary>Keep running in the tray after closing the window, so friends can invite us.</summary>
    public bool StayInTray { get; set; }
    /// <summary>Download new releases from GitHub and install them on exit.</summary>
    public bool AutoUpdate { get; set; } = true;
    /// <summary>The window was last in Join mode, not Host.</summary>
    public bool JoinMode { get; set; }
    public string? AcPath { get; set; }
    public HostSettings Host { get; set; } = new();
    public string? TrackId { get; set; }
    public string? TrackLayout { get; set; }
    public List<string> CarIds { get; set; } = new();
    public bool TunnelEnabled { get; set; } = true;
    public string? LastJoinCode { get; set; }
    /// <summary>Server password typed for <see cref="LastJoinCode"/>; never used for another code.</summary>
    public string? LastJoinPassword { get; set; }
    public string? ActivePreset { get; set; }
    public List<Preset> Presets { get; set; } = new();
    /// <summary>How each mod is shared with friends who miss it, keyed "cars/id" or "tracks/id" (lower case).</summary>
    public Dictionary<string, ModShare> ModShares { get; set; } = new();
}

/// <summary>Remembers the last setup in %LOCALAPPDATA%\AcHost\settings.json.</summary>
public static class SettingsStore
{
    private static string FilePath => Path.Combine(ServerInstall.DataDir, "settings.json");
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static SavedSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<SavedSettings>(File.ReadAllText(FilePath), Options) ?? new();
        }
        catch (Exception) { /* corrupt file: start fresh */ }
        return new();
    }

    public static void Save(SavedSettings settings)
    {
        Directory.CreateDirectory(ServerInstall.DataDir);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(settings, Options));
    }
}
