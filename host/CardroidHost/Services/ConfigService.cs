using System.IO;
using System.Text.Json;

namespace CardroidHost.Services;

public sealed class CardroidConfig
{
    public string GithubRepo { get; set; } = "leesugano/Cardroid";
    public string GithubToken { get; set; } = "";
    public bool AutoCheckOnBoot { get; set; } = true;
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

    public ConfigService()
    {
        ConfigDir = Path.Combine(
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
