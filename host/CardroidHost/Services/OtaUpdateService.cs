using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CardroidHost.Protocol;

namespace CardroidHost.Services;

public sealed class OtaArtifactInfo
{
    public string Url { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public long Size { get; set; }
}

public sealed class OtaManifest
{
    public string Version { get; set; } = "";
    public string UiVersion { get; set; } = "";
    public int ApkVersionCode { get; set; }
    public string Notes { get; set; } = "";
    public string PublishedAt { get; set; } = "";
    public OtaArtifactInfo? Host { get; set; }
    public OtaArtifactInfo? RemoteUi { get; set; }
    public OtaArtifactInfo? RemoteApk { get; set; }
}

/// <summary>
/// Full Tesla-style Over-The-Air update engine:
/// 1. Checks GitHub Releases (latest.json) from the CHUWI CarPC over Wi-Fi/Hotspot.
/// 2. Downloads & verifies SHA-256 of Host (.zip), Remote UI (.zip, ~70 KB), and Remote APK (~3.8 MB).
/// 3. Streams Remote UI or APK directly to the MI 8 Lite over Bluetooth RFCOMM (or USB bridge).
/// 4. Self-updates CardroidHost.exe safely and restarts in kiosk mode.
/// </summary>
public sealed class OtaUpdateService : IDisposable
{
    public const string CurrentHostVersion = "1.4.0";
    private const int ChunkBytes = 12 * 1024; // 12 KB raw -> ~16 KB base64 (Bluetooth-friendly!)
    private const int ChunkPaceMs = 35;

    private readonly ConfigService _config;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromMinutes(4) };
    private readonly string _otaCacheDir;

    private OtaManifest? _latestManifest;
    private bool _busy;
    // The MI 8 Lite reports its UI/APK version on connect; owner phones on the web never do, so without it
    // only the CHUWI program counts as "update available" (the web page itself is updated on the server).
    private bool _remoteHelloSeen;

    public OtaState State { get; } = new()
    {
        CurrentHostVersion = CurrentHostVersion
    };

    public event Func<Task>? StateChanged;
    public event Func<string, object?, Task>? SendToRemote;
    public event Action<string>? NotifyToast;
    public event Action? RequestHostShutdownForUpdate;

    public OtaUpdateService(ConfigService config)
    {
        _config = config;
        _otaCacheDir = Path.Combine(config.ConfigDir, "ota");
        Directory.CreateDirectory(_otaCacheDir);

        _http.DefaultRequestHeaders.UserAgent.ParseAdd("CardroidHost-OTA/1.0");
        SyncRepoFromConfig();
    }

    private void SyncRepoFromConfig()
    {
        State.GithubRepo = _config.Current.GithubRepo.Trim();
        State.CurrentHostVersion = CurrentHostVersion;
        if (string.IsNullOrWhiteSpace(State.GithubRepo))
        {
            State.Detail = "Informe seu reposit�rio GitHub (ex: usuario/cardroid) para ativar OTA.";
        }
        else if (State.Status == "idle")
        {
            State.Detail = $"Pronto para verificar atualiza��es em {State.GithubRepo}.";
        }
    }

    public async Task SetRepoAsync(string repo)
    {
        // Normalize if user pastes full https://github.com/owner/repo URL
        repo = repo.Trim().TrimEnd('/');
        if (repo.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase))
            repo = repo["https://github.com/".Length..];
        if (repo.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
            repo = repo[..^4];

        _config.Current.GithubRepo = repo;
        _config.Save();
        SyncRepoFromConfig();
        NotifyToast?.Invoke(string.IsNullOrWhiteSpace(repo) ? "Reposit�rio OTA removido" : $"OTA: {repo}");
        await EmitStateAsync();

        if (!string.IsNullOrWhiteSpace(repo))
            await CheckForUpdatesAsync(silent: false);
    }

    public async Task HandleRemoteHelloAsync(string uiVersion, int apkCode, bool isDeviceOwner)
    {
        _remoteHelloSeen = true;
        if (!string.IsNullOrWhiteSpace(uiVersion)) State.CurrentRemoteUiVersion = uiVersion;
        if (apkCode > 0) State.CurrentRemoteApkCode = apkCode;
        State.RemoteDeviceOwner = isDeviceOwner;
        RecomputeAvailability();
        await EmitStateAsync();
    }

    public async Task HandleRemoteTransferAckAsync(string status, string detail, string? newUiVersion, int? newApkCode)
    {
        if (!string.IsNullOrWhiteSpace(newUiVersion)) State.CurrentRemoteUiVersion = newUiVersion;
        if (newApkCode is > 0) State.CurrentRemoteApkCode = newApkCode.Value;

        if (status == "ok")
        {
            State.Status = "up_to_date";
            State.ProgressPct = 100;
            State.Detail = string.IsNullOrWhiteSpace(detail) ? "MI 8 Lite atualizado com sucesso!" : detail;
            RecomputeAvailability();
            NotifyToast?.Invoke(State.Detail);
        }
        else if (status == "error")
        {
            State.Status = "error";
            State.Detail = string.IsNullOrWhiteSpace(detail) ? "Falha ao aplicar atualiza��o no celular." : detail;
            NotifyToast?.Invoke(State.Detail);
        }
        await EmitStateAsync();
    }

    public async Task CheckForUpdatesAsync(bool silent = false)
    {
        if (_busy) return;
        SyncRepoFromConfig();
        if (string.IsNullOrWhiteSpace(State.GithubRepo) || !State.GithubRepo.Contains('/'))
        {
            if (!silent)
            {
                State.Status = "error";
                State.Detail = "Configure o reposit�rio GitHub (usuario/repositorio) primeiro.";
                await EmitStateAsync();
            }
            return;
        }

        _busy = true;
        State.Status = "checking";
        State.ProgressPct = 0;
        State.Detail = $"Verificando GitHub Releases ({State.GithubRepo})...";
        await EmitStateAsync();

        try
        {
            var manifestUrl = $"https://github.com/{State.GithubRepo}/releases/latest/download/latest.json";
            using var req = CreateRequest(manifestUrl);
            using var resp = await _http.SendAsync(req);

            if (!resp.IsSuccessStatusCode)
            {
                State.Status = "error";
                State.Detail = resp.StatusCode == System.Net.HttpStatusCode.NotFound
                    ? "Nenhuma release com latest.json encontrada ainda neste reposit�rio."
                    : $"Erro HTTP {(int)resp.StatusCode} ao consultar GitHub Releases.";
                return;
            }

            var json = await resp.Content.ReadAsStringAsync();
            var manifest = JsonSerializer.Deserialize<OtaManifest>(json, ProtocolJson.Options);
            if (manifest == null || string.IsNullOrWhiteSpace(manifest.Version))
            {
                State.Status = "error";
                State.Detail = "Manifesto latest.json inv�lido.";
                return;
            }

            _latestManifest = manifest;
            State.LatestVersion = manifest.Version;
            State.LatestUiVersion = string.IsNullOrWhiteSpace(manifest.UiVersion) ? manifest.Version : manifest.UiVersion;
            State.LatestApkCode = manifest.ApkVersionCode;
            State.ReleaseNotes = manifest.Notes ?? "";
            RecomputeAvailability();

            if (State.UpdateAvailable)
            {
                State.Status = "available";
                State.Detail = $"Vers�o v{manifest.Version} pronta para instalar no carro e celular.";
                NotifyToast?.Invoke($"Atualiza��o v{manifest.Version} dispon�vel!");
            }
            else
            {
                State.Status = "up_to_date";
                State.Detail = $"Cardroid atualizado (v{CurrentHostVersion}).";
                if (!silent) NotifyToast?.Invoke("Cardroid j� est� atualizado!");
            }
        }
        catch (Exception ex)
        {
            State.Status = "error";
            State.Detail = $"Sem internet ou falha ao checar GitHub: {ex.Message}";
        }
        finally
        {
            _busy = false;
            await EmitStateAsync();
        }
    }

    public async Task InstallAvailableUpdateAsync(bool remoteConnected)
    {
        if (_busy) return;
        if (_latestManifest == null)
        {
            await CheckForUpdatesAsync(silent: false);
            if (_latestManifest == null || !State.UpdateAvailable) return;
        }

        _busy = true;
        try
        {
            var m = _latestManifest;

            // 1. Push Remote APK over Bluetooth/USB if native Android versionCode increased
            if (State.RemoteApkNeedsUpdate && m.RemoteApk != null && !string.IsNullOrWhiteSpace(m.RemoteApk.Url))
            {
                // Without the MI 8 Lite connected (web-only control) the APK is skipped, not an error:
                // the CHUWI program still updates below and the phone can catch up later.
                if (remoteConnected)
                {
                    var apkFile = await DownloadAndVerifyAsync(m.RemoteApk, "remote_update.apk", "Baixando APK do MI 8 Lite...");
                    await StreamFileToRemoteAsync("apk", apkFile, m.RemoteApk.Sha256, m.UiVersion, m.ApkVersionCode);
                }
            }
            // 2. Otherwise push lightweight Remote UI zip (~70 KB) over Bluetooth (< 1 second!)
            else if (State.RemoteUiNeedsUpdate && m.RemoteUi != null && !string.IsNullOrWhiteSpace(m.RemoteUi.Url))
            {
                if (remoteConnected)
                {
                    var uiZip = await DownloadAndVerifyAsync(m.RemoteUi, "remote_ui.zip", "Baixando nova interface Apple...");
                    await StreamFileToRemoteAsync("ui", uiZip, m.RemoteUi.Sha256, m.UiVersion, m.ApkVersionCode);
                }
            }

            // 3. Download and apply Windows Host update last (triggers clean restart!)
            bool hostNeedsUpdate = CompareSemVer(m.Version, CurrentHostVersion) > 0;
            if (hostNeedsUpdate && m.Host != null && !string.IsNullOrWhiteSpace(m.Host.Url))
            {
                var hostZip = await DownloadAndVerifyAsync(m.Host, "host_update.zip", "Baixando atualiza��o do CardroidHost...");
                await ApplyHostZipAndRestartAsync(hostZip, m.Version);
                return;
            }

            State.Status = "up_to_date";
            State.ProgressPct = 100;
            State.Detail = $"Atualizado para v{m.Version}!";
            RecomputeAvailability();
            NotifyToast?.Invoke(State.Detail);
        }
        catch (Exception ex)
        {
            State.Status = "error";
            State.Detail = $"Erro na atualiza��o OTA: {ex.Message}";
            NotifyToast?.Invoke("Falha na atualiza��o OTA");
        }
        finally
        {
            _busy = false;
            await EmitStateAsync();
        }
    }

    /// <summary>
    /// Allows pushing a local UI zip directly over Bluetooth/USB (great for instant live testing!).
    /// </summary>
    public async Task PushLocalUiZipAsync(string zipPath, string versionLabel)
    {
        if (_busy || !File.Exists(zipPath)) return;
        _busy = true;
        try
        {
            var sha = ComputeSha256(zipPath);
            await StreamFileToRemoteAsync("ui", zipPath, sha, versionLabel, State.CurrentRemoteApkCode);
        }
        finally
        {
            _busy = false;
            await EmitStateAsync();
        }
    }

    private async Task<string> DownloadAndVerifyAsync(OtaArtifactInfo artifact, string fileName, string label)
    {
        State.Status = "downloading";
        State.ProgressPct = 0;
        State.Detail = label;
        await EmitStateAsync();

        var destPath = Path.Combine(_otaCacheDir, fileName);
        if (File.Exists(destPath) && !string.IsNullOrWhiteSpace(artifact.Sha256) &&
            ComputeSha256(destPath).Equals(artifact.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            State.ProgressPct = 100;
            await EmitStateAsync();
            return destPath;
        }

        using var req = CreateRequest(artifact.Url);
        using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
        resp.EnsureSuccessStatusCode();

        var total = resp.Content.Headers.ContentLength ?? artifact.Size;
        await using var src = await resp.Content.ReadAsStreamAsync();
        await using var dst = File.Create(destPath);

        var buf = new byte[32 * 1024];
        long readTotal = 0;
        int lastPct = -1;
        int n;
        while ((n = await src.ReadAsync(buf)) > 0)
        {
            await dst.WriteAsync(buf.AsMemory(0, n));
            readTotal += n;
            if (total > 0)
            {
                int pct = (int)Math.Clamp((readTotal * 100L) / total, 0, 100);
                if (pct - lastPct >= 5)
                {
                    lastPct = pct;
                    State.ProgressPct = pct;
                    await EmitStateAsync();
                }
            }
        }
        await dst.FlushAsync();
        dst.Close();

        if (!string.IsNullOrWhiteSpace(artifact.Sha256))
        {
            var actual = ComputeSha256(destPath);
            if (!actual.Equals(artifact.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(destPath);
                throw new InvalidOperationException("Hash SHA-256 inv�lido ap�s download.");
            }
        }
        return destPath;
    }

    private async Task StreamFileToRemoteAsync(string kind, string filePath, string sha256, string uiVersion, int apkCode)
    {
        var bytes = await File.ReadAllBytesAsync(filePath);
        int totalChunks = (int)Math.Ceiling(bytes.Length / (double)ChunkBytes);
        string transferId = Guid.NewGuid().ToString("N")[..10];

        State.Status = kind == "apk" ? "pushing_apk" : "pushing_ui";
        State.ProgressPct = 0;
        State.Detail = kind == "apk"
            ? $"Enviando APK ({bytes.Length / 1024} KB) pro MI 8 Lite..."
            : $"Enviando interface ({bytes.Length / 1024} KB) pro MI 8 Lite...";
        await EmitStateAsync();

        if (SendToRemote == null) return;

        await SendToRemote("ota.transfer.start", new
        {
            transferId,
            kind,
            version = uiVersion,
            apkCode,
            sha256,
            totalBytes = bytes.Length,
            totalChunks
        });

        await Task.Delay(120);

        int lastPct = -1;
        for (int i = 0; i < totalChunks; i++)
        {
            int offset = i * ChunkBytes;
            int len = Math.Min(ChunkBytes, bytes.Length - offset);
            string b64 = Convert.ToBase64String(bytes, offset, len);

            await SendToRemote("ota.transfer.chunk", new
            {
                transferId,
                index = i,
                data = b64
            });

            int pct = (int)Math.Clamp(((i + 1) * 100L) / Math.Max(1, totalChunks), 1, 100);
            if (pct - lastPct >= 5 || i == totalChunks - 1)
            {
                lastPct = pct;
                State.ProgressPct = pct;
                await EmitStateAsync();
            }

            await Task.Delay(ChunkPaceMs);
        }

        State.Status = "installing_remote";
        State.Detail = kind == "apk"
            ? "Instalando novo APK no MI 8 Lite..."
            : "Aplicando nova interface no MI 8 Lite...";
        await EmitStateAsync();

        await SendToRemote("ota.transfer.commit", new { transferId });
        await Task.Delay(800);
    }

    private async Task ApplyHostZipAndRestartAsync(string zipPath, string newVersion)
    {
        State.Status = "applying_host";
        State.ProgressPct = 95;
        State.Detail = $"Aplicando CardroidHost v{newVersion} e reiniciando...";
        await EmitStateAsync();
        NotifyToast?.Invoke($"Reiniciando para v{newVersion}...");

        var extractDir = Path.Combine(_otaCacheDir, "host_extracted");
        if (Directory.Exists(extractDir)) Directory.Delete(extractDir, true);
        ZipFile.ExtractToDirectory(zipPath, extractDir, overwriteFiles: true);

        var targetDir = AppContext.BaseDirectory.TrimEnd('\\');
        var exePath = Environment.ProcessPath ?? Path.Combine(targetDir, "CardroidHost.exe");
        var cliArgs = string.Join(" ", Environment.GetCommandLineArgs().Skip(1));
        int pid = Environment.ProcessId;

        var psScript = Path.Combine(Path.GetTempPath(), "cardroid-apply-update.ps1");
        var scriptContent = $@"
$ErrorActionPreference = 'SilentlyContinue'
try {{ Wait-Process -Id {pid} -Timeout 15 }} catch {{}}
Start-Sleep -Milliseconds 600
Copy-Item -Path '{extractDir}\*' -Destination '{targetDir}' -Recurse -Force
Start-Process -FilePath '{exePath}' -ArgumentList '{cliArgs}' -WorkingDirectory '{targetDir}'
Remove-Item -Path '{extractDir}' -Recurse -Force
Remove-Item -Path $MyInvocation.MyCommand.Path -Force
";
        await File.WriteAllTextAsync(psScript, scriptContent, Encoding.UTF8);

        Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{psScript}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true
        });

        RequestHostShutdownForUpdate?.Invoke();
    }

    private void RecomputeAvailability()
    {
        if (_latestManifest == null)
        {
            State.UpdateAvailable = false;
            State.RemoteUiNeedsUpdate = false;
            State.RemoteApkNeedsUpdate = false;
            return;
        }

        bool hostNewer = CompareSemVer(_latestManifest.Version, CurrentHostVersion) > 0;
        string targetUi = string.IsNullOrWhiteSpace(_latestManifest.UiVersion)
            ? _latestManifest.Version
            : _latestManifest.UiVersion;
        bool uiNewer = _remoteHelloSeen && CompareSemVer(targetUi, State.CurrentRemoteUiVersion) > 0;
        bool apkNewer = _remoteHelloSeen && _latestManifest.ApkVersionCode > State.CurrentRemoteApkCode;

        State.RemoteUiNeedsUpdate = uiNewer;
        State.RemoteApkNeedsUpdate = apkNewer;
        State.UpdateAvailable = hostNewer || uiNewer || apkNewer;
    }

    private HttpRequestMessage CreateRequest(string url)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, url);
        if (!string.IsNullOrWhiteSpace(_config.Current.GithubToken))
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _config.Current.GithubToken.Trim());
        }
        return req;
    }

    private static string ComputeSha256(string path)
    {
        using var sha = SHA256.Create();
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(sha.ComputeHash(fs)).ToLowerInvariant();
    }

    private static int CompareSemVer(string a, string b)
    {
        static int[] Parse(string v) =>
            (v ?? "0.0.0").TrimStart('v', 'V').Split('.').Select(s => int.TryParse(s, out var n) ? n : 0).ToArray();
        var pa = Parse(a);
        var pb = Parse(b);
        int len = Math.Max(pa.Length, pb.Length);
        for (int i = 0; i < len; i++)
        {
            int va = i < pa.Length ? pa[i] : 0;
            int vb = i < pb.Length ? pb[i] : 0;
            if (va != vb) return va.CompareTo(vb);
        }
        return 0;
    }

    private async Task EmitStateAsync()
    {
        if (StateChanged != null) await StateChanged();
    }

    public void Dispose() => _http.Dispose();
}




