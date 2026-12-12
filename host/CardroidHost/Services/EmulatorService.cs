using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Text;
using CardroidHost.Protocol;

namespace CardroidHost.Services;

/// <summary>
/// Scans C:\Cardroid\Roms\<console>\, launches games in RetroArch full-screen,
/// and sends live UDP Network Commands (Save State, Load State, Pause, Fast-Forward, Reset, Disk Swap, Quit).
/// </summary>
public sealed class EmulatorService
{
    public sealed record ConsoleSpec(string Id, string Name, string ShortName, string CoreName, string[] Extensions, string Accent);

    public static readonly ConsoleSpec[] SupportedConsoles =
    [
        new("snes", "Super Nintendo", "SNES", "snes9x_libretro.dll", [".sfc", ".smc", ".zip"], "#8e44ff"),
        new("megadrive", "Mega Drive / Genesis", "Mega Drive", "genesis_plus_gx_libretro.dll", [".md", ".bin", ".gen", ".zip"], "#0a84ff"),
        new("gba", "Game Boy Advance", "GBA", "mgba_libretro.dll", [".gba", ".zip"], "#5e5ce6"),
        new("nes", "Nintendo (NES)", "NES", "fceumm_libretro.dll", [".nes", ".zip"], "#ff375f"),
        new("ps1", "PlayStation 1", "PS1", "swanstation_libretro.dll", [".chd", ".cue", ".pbp", ".iso"], "#64d2ff"),
        new("n64", "Nintendo 64", "N64", "mupen64plus_next_libretro.dll", [".z64", ".n64", ".v64", ".zip"], "#30d158"),
        new("psp", "PlayStation Portable", "PSP", "ppsspp_libretro.dll", [".iso", ".cso", ".pbp"], "#ff9f0a"),
        new("dreamcast", "Sega Dreamcast", "Dreamcast", "flycast_libretro.dll", [".chd", ".cdi", ".gdi"], "#ff2d55"),
        new("arcade", "Arcade / Fliperama", "Arcade", "fbneo_libretro.dll", [".zip", ".7z"], "#ffd60a"),
        new("gamecube", "Nintendo GameCube", "GameCube", "dolphin_libretro.dll", [".rvz", ".iso", ".gcm"], "#bf5af2")
    ];

    public string RomsRoot { get; } = @"C:\Cardroid\Roms";
    public string CoversRoot { get; } = @"C:\Cardroid\Covers";
    public string? RetroArchPath { get; private set; }

    private Process? _retroProcess;
    private List<GameEntry> _cachedGames = [];
    public event Action? GameExited;

    public EmulatorService()
    {
        EnsureDirectories();
        DetectRetroArch();
    }

    private void EnsureDirectories()
    {
        try
        {
            Directory.CreateDirectory(RomsRoot);
            Directory.CreateDirectory(CoversRoot);
            foreach (var c in SupportedConsoles)
            {
                Directory.CreateDirectory(Path.Combine(RomsRoot, c.Id));
                Directory.CreateDirectory(Path.Combine(CoversRoot, c.Id));
            }
        }
        catch { }
    }

    public void DetectRetroArch()
    {
        string[] candidates =
        [
            @"C:\RetroArch-Win64\retroarch.exe",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"RetroArch\retroarch.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"RetroArch\retroarch.exe"),
            @"C:\Program Files\RetroArch\retroarch.exe",
            @"C:\Cardroid\RetroArch\retroarch.exe"
        ];
        RetroArchPath = candidates.FirstOrDefault(File.Exists);
    }

    public GamesLibraryPayload ScanLibrary()
    {
        DetectRetroArch();
        var games = new List<GameEntry>();
        var consoles = new List<ConsoleInfo>();

        foreach (var spec in SupportedConsoles)
        {
            var dir = Path.Combine(RomsRoot, spec.Id);
            int count = 0;
            if (Directory.Exists(dir))
            {
                foreach (var file in Directory.EnumerateFiles(dir))
                {
                    var ext = Path.GetExtension(file).ToLowerInvariant();
                    if (!spec.Extensions.Contains(ext)) continue;

                    var baseName = Path.GetFileNameWithoutExtension(file);
                    var coverPath = FindCover(spec.Id, baseName);
                    var id = $"{spec.Id}_{YouTubeService.HashKey(file)}";

                    games.Add(new GameEntry
                    {
                        Id = id,
                        Title = CleanTitle(baseName),
                        Console = spec.Id,
                        ConsoleName = spec.ShortName,
                        FileName = Path.GetFileName(file),
                        FullPath = file,
                        ThumbKey = $"game_{id}",
                        CoverPath = coverPath,
                        HasThumb = coverPath != null
                    });
                    count++;
                }
            }

            if (count > 0)
            {
                consoles.Add(new ConsoleInfo
                {
                    Id = spec.Id,
                    Name = spec.Name,
                    ShortName = spec.ShortName,
                    Accent = spec.Accent,
                    Count = count
                });
            }
        }

        // If user hasn't copied ROMs yet, show clean starter showcase entries so UI looks rich out of the box
        if (games.Count == 0)
        {
            var demos = new[]
            {
                ("snes", "SNES", "Super Mario World (Coloque ROMs em C:\\Cardroid\\Roms\\snes)"),
                ("megadrive", "Mega Drive", "Sonic the Hedgehog 2 (C:\\Cardroid\\Roms\\megadrive)"),
                ("ps1", "PS1", "Gran Turismo 2 (C:\\Cardroid\\Roms\\ps1)"),
                ("psp", "PSP", "OutRun 2006 (C:\\Cardroid\\Roms\\psp)"),
                ("arcade", "Arcade", "Metal Slug X (C:\\Cardroid\\Roms\\arcade)"),
                ("gba", "GBA", "Mario Kart: Super Circuit (C:\\Cardroid\\Roms\\gba)")
            };
            foreach (var (cid, cname, title) in demos)
            {
                var id = $"demo_{cid}";
                games.Add(new GameEntry
                {
                    Id = id,
                    Title = title,
                    Console = cid,
                    ConsoleName = cname,
                    FileName = "",
                    ThumbKey = $"game_{id}",
                    HasThumb = false,
                    IsDemo = true
                });
                if (consoles.All(c => c.Id != cid))
                {
                    consoles.Add(new ConsoleInfo { Id = cid, Name = cname, ShortName = cname, Count = 1 });
                }
            }
        }

        _cachedGames = games;
        return new GamesLibraryPayload
        {
            Consoles = consoles,
            Games = games,
            RetroArchFound = RetroArchPath != null,
            RomsRoot = RomsRoot
        };
    }

    public GameEntry? FindGameById(string id) => _cachedGames.FirstOrDefault(g => g.Id == id);
    public GameEntry? FindGameByThumbKey(string thumbKey) => _cachedGames.FirstOrDefault(g => g.ThumbKey == thumbKey);

    private string? FindCover(string consoleId, string baseName)
    {
        foreach (var ext in new[] { ".png", ".jpg", ".jpeg", ".webp" })
        {
            var p1 = Path.Combine(CoversRoot, consoleId, baseName + ext);
            if (File.Exists(p1)) return p1;
            var p2 = Path.Combine(RomsRoot, consoleId, baseName + ext);
            if (File.Exists(p2)) return p2;
        }
        return null;
    }

    private static string CleanTitle(string raw)
    {
        var idx = raw.IndexOf('(');
        if (idx > 2) raw = raw[..idx];
        idx = raw.IndexOf('[');
        if (idx > 2) raw = raw[..idx];
        return raw.Replace('_', ' ').Trim();
    }

    public (bool ok, string message, ActiveGameState? activeGame) LaunchGame(string gameId)
    {
        var game = FindGameById(gameId);
        if (game == null) return (false, "Jogo não encontrado", null);

        if (game.IsDemo)
        {
            return (false, $"Adicione ROMs em {Path.Combine(RomsRoot, game.Console)}", null);
        }

        DetectRetroArch();
        if (RetroArchPath == null)
        {
            return (false, "Instale o RetroArch em C:\\RetroArch-Win64 para jogar", null);
        }

        var spec = SupportedConsoles.FirstOrDefault(c => c.Id == game.Console);
        if (spec == null) return (false, "Console não suportado", null);

        var raDir = Path.GetDirectoryName(RetroArchPath)!;
        var corePath = Path.Combine(raDir, "cores", spec.CoreName);

        QuitActiveGame();

        try
        {
            var args = File.Exists(corePath)
                ? $"--fullscreen -L \"{corePath}\" \"{game.FullPath}\""
                : $"--fullscreen \"{game.FullPath}\"";

            var psi = new ProcessStartInfo(RetroArchPath, args)
            {
                WorkingDirectory = raDir,
                UseShellExecute = false
            };

            _retroProcess = Process.Start(psi);
            if (_retroProcess != null)
            {
                _retroProcess.EnableRaisingEvents = true;
                _retroProcess.Exited += (_, _) =>
                {
                    _retroProcess = null;
                    GameExited?.Invoke();
                };
            }

            return (true, $"Abrindo {game.Title}...", new ActiveGameState
            {
                Id = game.Id,
                Title = game.Title,
                Console = game.ConsoleName,
                Running = true,
                Slot = 0
            });
        }
        catch (Exception ex)
        {
            return (false, $"Erro ao abrir RetroArch: {ex.Message}", null);
        }
    }

    public void SendRetroArchUdp(string command)
    {
        try
        {
            using var udp = new UdpClient();
            var bytes = Encoding.ASCII.GetBytes(command + "\n");
            udp.Send(bytes, bytes.Length, "127.0.0.1", 55355);
        }
        catch { }
    }

    public void QuitActiveGame()
    {
        SendRetroArchUdp("QUIT");
        try
        {
            if (_retroProcess != null && !_retroProcess.HasExited)
            {
                if (!_retroProcess.WaitForExit(1200))
                    _retroProcess.Kill(true);
            }
        }
        catch { }
        _retroProcess = null;
    }
}
