using System.Text.Json;
using System.Text.Json.Serialization;

namespace AcHost.Tunnel;

/// <summary>One line of JSON between the app and its tunnel process, in either direction.</summary>
internal sealed class TunnelMessage
{
    // App to tunnel. Those marked * are answered with a Reply carrying the same Id.
    public const string Start = "start", HostStart = "host", HostStop = "host-stop", JoinStart = "join",
        JoinStop = "join-stop", Self = "self", FriendSet = "friend", FriendRemove = "friend-remove",
        Hi = "hi", Invite = "invite", Quit = "quit"; // * all but Self, FriendSet, FriendRemove, Hi and Quit
    // Tunnel to app.
    public const string Reply = "reply", Log = "log", Friends = "friends", PresenceChanged = "presence",
        PlayedWith = "played", Invited = "invited";

    public string Op { get; set; } = "";
    public int Id { get; set; }
    /// <summary>The ZeroTier node the message is about: a friend, the host to join, or this PC.</summary>
    public ulong Node { get; set; }
    public string? Text { get; set; }
    /// <summary>In a Reply: why it failed, or null when it worked.</summary>
    public string? Error { get; set; }
    public bool Ok { get; set; }
    public int Count { get; set; }
    public int HttpPort { get; set; }
    public int GamePort { get; set; }
    public int ContentPort { get; set; }
    public HostingInfo? Hosting { get; set; }
    public Presence? Presence { get; set; }

    private static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault };

    public string ToLine() => JsonSerializer.Serialize(this, Json);

    /// <returns>null for anything that isn't a message, e.g. something libzt printed.</returns>
    public static TunnelMessage? Parse(string line)
    {
        if (!line.StartsWith('{')) return null;
        try { return JsonSerializer.Deserialize<TunnelMessage>(line, Json); }
        catch (JsonException) { return null; }
    }
}
