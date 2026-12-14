using System.IO;
using System.Text.Json;

namespace CardroidHost.Services;

public sealed class CardroidConfig
{
    public string GithubRepo { get; set; } = "leesugano/Cardroid";
    public string GithubToken { get; set; } = "";
    public bool AutoCheckOnBoot { get; set; } = true;

    // Guest access through cardroid.leesugano.space (passengers add songs from their own phones)
    public string RelayUrl { get; set; } = "wss://cardroid.leesugano.space/host";
    public string RelaySecret { get; set; } = "";
    public string GuestPublicUrl { get; set; } = "https://cardroid.leesugano.space";
    public bool GuestAccessEnabled { get; set; } = true;
    public string GuestPairingCode { get; set; } = "";
    // One-time QR shown on the car screen while no phone is the owner yet (cleared by setup -ResetOwner)
    public string OwnerPairingCode { get; set; } = "";
    public List<GuestDevice> GuestDevices { get; set; } = [];
}

public sealed class GuestDevice
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string TokenHash { get; set; } = ""; // SHA-256 of the device token; the token itself only lives on the phone
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime LastSeenUtc { get; set; } = DateTime.UtcNow;
    public bool IsOwner { get; set; } // full control of the car over the internet (replaces the MI 8 Lite)
}

public sealed class ConfigService
{
    public string ConfigDir { get; }
    public string ConfigPath { get; }
    public CardroidConfig Current { get; private set; } = new();

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    /// <param name="configDir">Only for tests; the app always uses %LOCALAPPDATA%\Cardroid.</param>
    public ConfigService(string? configDir = null)
    {
        ConfigDir = configDir ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Cardroid");
        Directory.CreateDirectory(ConfigDir);
        ConfigPath = Path.Combine(ConfigDir, "config.json");
        Load();
    }

    public void Load()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                var loaded = JsonSerializer.Deserialize<CardroidConfig>(File.ReadAllText(ConfigPath), JsonOpts);
                if (loaded != null) Current = loaded;
            }
            else
            {
                Save();
            }
        }
        catch { }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(ConfigDir);
            File.WriteAllText(ConfigPath, JsonSerializer.Serialize(Current, JsonOpts));
        }
        catch { }
    }
}
