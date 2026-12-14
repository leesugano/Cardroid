using System.Text.Json;
using System.Text.Json.Serialization;

namespace CardroidHost.Protocol;

public static class ProtocolJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNameCaseInsensitive = true
    };

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);
    public static T? Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, Options);
}

public sealed class ProtocolMessage
{
    public string Type { get; set; } = "";
    public string? Id { get; set; }
    public JsonElement? Payload { get; set; }
}

public sealed class OutboundMessage
{
    public string Type { get; set; } = "";
    public string? Id { get; set; }
    public object? Payload { get; set; }
}

public sealed class QueueItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public string VideoId { get; set; } = "";
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public string Duration { get; set; } = "";
    public string Source { get; set; } = "ytmusic"; // "ytmusic" | "youtube"
    public string ThumbKey { get; set; } = "";
    public string? ThumbUrl { get; set; }
    public string? AddedBy { get; set; }   // passenger name when added from a phone (guest page)
    public string? AddedById { get; set; } // passenger device id (lets that phone remove its own songs)
}

public sealed class NowPlayingState
{
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public string Source { get; set; } = "";
    public string VideoId { get; set; } = "";
    public double DurationSec { get; set; }
    public double PositionSec { get; set; }
    public bool IsPlaying { get; set; }
    public string ThumbKey { get; set; } = "";
    public bool HasThumb { get; set; }
}

public sealed class SystemState
{
    public int Volume { get; set; } = 55;
    public bool Muted { get; set; }
    public int Brightness { get; set; } = 85;
    public int NightDimmer { get; set; }
    public string Theme { get; set; } = "dark";
    public string PcName { get; set; } = Environment.MachineName;
    public bool WifiConnected { get; set; } = true;
    public string WifiSsid { get; set; } = "";
    public string BtAudioName { get; set; } = "Som do Carro";
    public bool BtServerActive { get; set; }
    public bool BtClientConnected { get; set; }
    public int WsClientsCount { get; set; }
    public List<string> BtGamepads { get; set; } = [];
    public int BatteryPct { get; set; } = 100;
    public bool AcPowered { get; set; } = true;
    public string HostVersion { get; set; } = "1.0.0";
}

public sealed class ActiveGameState
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Console { get; set; } = "";
    public bool Running { get; set; }
    public bool Paused { get; set; }
    public bool FastForward { get; set; }
    public int Slot { get; set; }
}

public sealed class StreamingState
{
    public string Service { get; set; } = "";
    public string Url { get; set; } = "";
    public bool CanGoBack { get; set; }
    public bool IsFullscreen { get; set; }
    public bool LoginMode { get; set; }
}

public sealed class ToastState
{
    public string Text { get; set; } = "";
    public string Icon { get; set; } = "";
    public long Ts { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
}

public sealed class OtaState
{
    public string GithubRepo { get; set; } = "";
    public string Status { get; set; } = "idle";
    public string CurrentHostVersion { get; set; } = "1.0.0";
    public string CurrentRemoteUiVersion { get; set; } = "1.0.0";
    public int CurrentRemoteApkCode { get; set; } = 1;
    public string LatestVersion { get; set; } = "";
    public string LatestUiVersion { get; set; } = "";
    public int LatestApkCode { get; set; }
    public string ReleaseNotes { get; set; } = "";
    public int ProgressPct { get; set; }
    public string Detail { get; set; } = "Configure seu repositório GitHub para atualizações OTA.";
    public bool UpdateAvailable { get; set; }
    public bool RemoteUiNeedsUpdate { get; set; }
    public bool RemoteApkNeedsUpdate { get; set; }
    public bool RemoteDeviceOwner { get; set; }
}

public sealed class CardroidState
{
    public string Mode { get; set; } = "home";
    public string ActiveChannel { get; set; } = "ytmusic"; // "ytmusic" | "youtube"
    public NowPlayingState NowPlaying { get; set; } = new();

    // Active channel mirror (backwards-compatible)
    public List<QueueItem> Queue { get; set; } = [];
    public int QueueIndex { get; set; } = -1;

    // Completely separate YouTube Music vs YouTube Video queues & live suggestions!
    public List<QueueItem> MusicQueue { get; set; } = [];
    public int MusicQueueIndex { get; set; } = -1;
    public bool MusicQueueEnded { get; set; }
    public bool MusicAutoplay { get; set; }
    public List<SearchResultItem> MusicSuggestions { get; set; } = [];

    public List<QueueItem> VideoQueue { get; set; } = [];
    public int VideoQueueIndex { get; set; } = -1;
    public bool VideoQueueEnded { get; set; }
    public bool VideoAutoplay { get; set; }
    public List<SearchResultItem> VideoSuggestions { get; set; } = [];

    public SystemState System { get; set; } = new();
    public ActiveGameState? ActiveGame { get; set; }
    public StreamingState? Streaming { get; set; }
    public ToastState? Toast { get; set; }
    public OtaState Ota { get; set; } = new();
    public GuestAccessState Guests { get; set; } = new();
}

public sealed class SearchResultItem
{
    public string VideoId { get; set; } = "";
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public string Duration { get; set; } = "";
    public string Source { get; set; } = "ytmusic";
    public string ThumbKey { get; set; } = "";
    public string ThumbUrl { get; set; } = "";
}

public sealed class ConsoleInfo
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string ShortName { get; set; } = "";
    public string Accent { get; set; } = "#8e44ff";
    public int Count { get; set; }
}

public sealed class GameEntry
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Console { get; set; } = "";
    public string ConsoleName { get; set; } = "";
    public string FileName { get; set; } = "";
    public string FullPath { get; set; } = "";
    public string ThumbKey { get; set; } = "";
    public string? CoverPath { get; set; }
    public bool HasThumb { get; set; }
    public bool IsDemo { get; set; }
}

public sealed class GamesLibraryPayload
{
    public List<ConsoleInfo> Consoles { get; set; } = [];
    public List<GameEntry> Games { get; set; } = [];
    public bool RetroArchFound { get; set; }
    public string RomsRoot { get; set; } = @"C:\Cardroid\Roms";
}
