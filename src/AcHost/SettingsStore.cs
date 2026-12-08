using System.IO;
using System.Text.Json;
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

public sealed class SavedSettings
{
    public string? AcPath { get; set; }
    public HostSettings Host { get; set; } = new();
    public string? TrackId { get; set; }
    public string? TrackLayout { get; set; }
    public List<string> CarIds { get; set; } = new();
    public bool TunnelEnabled { get; set; } = true;
    public string? LastJoinCode { get; set; }
    public string? ActivePreset { get; set; }
    public List<Preset> Presets { get; set; } = new();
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
