namespace CardroidHost.Protocol;

/// <summary>A passenger phone that paired once with the car's QR code (shown to trusted remotes only).</summary>
public sealed class GuestDeviceInfo
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public long CreatedUtc { get; set; }
    public long LastSeenUtc { get; set; }
    public bool Online { get; set; }
    public bool IsOwner { get; set; }
}

/// <summary>Guest access status for trusted controls (owner phones, MI 8 Lite) and the TV shell (never sent to guests).</summary>
public sealed class GuestAccessState
{
    public bool Enabled { get; set; } = true;
    public bool RelayConfigured { get; set; }
    public bool RelayConnected { get; set; }
    public string PublicUrl { get; set; } = "";
    public string PairingUrl { get; set; } = "";
    /// <summary>Set only while no phone is the owner yet: the car screen shows it as the "set up your phone" QR.</summary>
    public string OwnerSetupUrl { get; set; } = "";
    public int OnlineCount { get; set; }
    public List<GuestDeviceInfo> Devices { get; set; } = [];
}

/// <summary>
/// The slice of the car state a passenger's phone receives through the relay: now playing, both queues
/// and suggestions. System info, OTA, streaming, games and the pairing code stay inside the car.
/// </summary>
public static class GuestStateView
{
    public const int MaxSuggestions = 10;

    public static object Build(CardroidState s, bool includePosition = true) => new
    {
        s.Mode,
        s.ActiveChannel,
        NowPlaying = new
        {
            s.NowPlaying.Title,
            s.NowPlaying.Artist,
            s.NowPlaying.Source,
            s.NowPlaying.VideoId,
            s.NowPlaying.DurationSec,
            PositionSec = includePosition ? s.NowPlaying.PositionSec : 0,
            s.NowPlaying.IsPlaying
        },
        MusicQueue = s.MusicQueue.Select(Item).ToList(),
        s.MusicQueueIndex,
        s.MusicQueueEnded,
        MusicSuggestions = s.MusicSuggestions.Take(MaxSuggestions).Select(Suggestion).ToList(),
        VideoQueue = s.VideoQueue.Select(Item).ToList(),
        s.VideoQueueIndex,
        s.VideoQueueEnded,
        VideoSuggestions = s.VideoSuggestions.Take(MaxSuggestions).Select(Suggestion).ToList(),
        s.System.Theme
    };

    private static object Item(QueueItem q) => new
    {
        q.Id,
        q.VideoId,
        q.Title,
        q.Artist,
        q.Duration,
        q.Source,
        q.ThumbUrl,
        q.AddedBy,
        q.AddedById
    };

    private static object Suggestion(SearchResultItem r) => new
    {
        r.VideoId,
        r.Title,
        r.Artist,
        r.Duration,
        r.Source,
        r.ThumbUrl
    };
}
