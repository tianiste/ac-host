using System.ComponentModel;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using AcHost.Content;

namespace AcHost;

public sealed class CarItem : INotifyPropertyChanged
{
    private bool _isSelected;
    public CarItem(CarInfo car) => Car = car;
    public CarInfo Car { get; }
    public string Id => Car.Id;
    public string Name => Car.Name;
    public string? Preview => Car.Preview;
    public string ToolTip => $"{Name}\n{Id}";

    public bool IsSelected
    {
        get => _isSelected;
        set { _isSelected = value; PropertyChanged?.Invoke(this, new(nameof(IsSelected))); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

// Share cards (one DataTemplate per type in MainWindow.xaml)
public sealed record CodeEntry(string Code, string Invite, string Note);
public sealed record AddressEntry(string Label, string Address, string Link, string Note);
public sealed record ProblemEntry(string Label, string Status, string Note, string Fix);

public sealed record JoinStep(string Number, string Text);

/// <summary>One row of the Share mods drawer. Edits go straight into the saved ModShare.</summary>
public sealed class ModShareItem
{
    private readonly ModShare _share;

    public ModShareItem(string kind, string id, string name, ModShare share)
    {
        Kind = kind;
        Id = id;
        Name = name;
        _share = share;
    }

    public string Kind { get; }
    public string Id { get; }
    public string Name { get; }
    public string KindLabel => Kind == ContentShare.Tracks ? "TRACK" : "CAR";

    public bool FromPc
    {
        get => _share.FromPc;
        set => _share.FromPc = value;
    }

    public string Url
    {
        get => _share.Url;
        set => _share.Url = value?.Trim() ?? "";
    }
}

// Friends drawer rows
public sealed record FriendView(ulong Id, string Name, string Code, string Status, Brush Dot, bool CanInvite, bool CanJoin);
public sealed record PlayedView(ulong Id, string Name);

public sealed class PresetView
{
    public PresetView(Preset preset, bool active)
    {
        Preset = preset;
        var primary = (Brush)Application.Current.FindResource("Primary");
        Border = active ? primary : (Brush)Application.Current.FindResource("OutlineVariant");
        TitleBrush = active ? primary : (Brush)Application.Current.FindResource("OnSurface");
    }

    public Preset Preset { get; }
    public string Title => Preset.Name.ToUpperInvariant();
    public string Meta => $"{Preset.Slots} slots · {Preset.SessionMinutes}m";
    public string Description
    {
        get
        {
            var cars = string.Join(", ", Preset.CarNames.Take(5));
            if (Preset.CarNames.Count > 5) cars += $" +{Preset.CarNames.Count - 5}";
            return $"{Preset.TrackName} · {cars}";
        }
    }
    public Brush Border { get; }
    public Brush TitleBrush { get; }
}

/// <summary>One log line, split so the level can be coloured like the design.</summary>
public sealed partial record LogLine(string Time, string Level, string Message, Brush LevelBrush, Brush MessageBrush)
{
    public static LogLine Parse(string line, bool fromServer)
    {
        var res = Application.Current;
        Brush B(string key) => (Brush)res.FindResource(key);
        var time = $"[{DateTime.Now:HH:mm:ss}]";

        if (fromServer && ServerLine().Match(line) is { Success: true } m)
        {
            var level = m.Groups[1].Value;
            var (lb, mb) = level switch
            {
                "INF" => (B("Secondary"), B("OnSurface")),
                "WRN" => (B("Primary"), B("OnSurface")),
                "ERR" or "FTL" => (B("Error"), B("OnSurface")),
                _ => (B("OnSurfaceVariant"), B("OnSurfaceVariant")),
            };
            return new LogLine(time, level, m.Groups[2].Value, lb, mb);
        }
        return new LogLine(time, fromServer ? "   " : "APP", line,
            fromServer ? B("OnSurfaceVariant") : B("Primary"), B("OnSurface"));
    }

    // AssettoServer console format: "[16:22:11 INF] Starting server"
    [GeneratedRegex(@"^\[\d\d:\d\d:\d\d (\w{3})\] ?(.*)$")]
    private static partial Regex ServerLine();
}
