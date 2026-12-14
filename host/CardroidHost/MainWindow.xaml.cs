using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using CardroidHost.Protocol;
using CardroidHost.Services;
using CardroidHost.Transport;
using Microsoft.Web.WebView2.Core;

namespace CardroidHost;

public partial class MainWindow : Window
{
    private readonly ConfigService _config = new();
    private readonly TransportHub _hub = new();
    private readonly YouTubeService _youtube = new();
    private readonly EmulatorService _emulators = new();
    private readonly InputService _input = new();
    private readonly SystemControlService _system = new();
    private readonly OtaUpdateService _ota;
    private readonly CardroidState _state = new();

    private readonly DispatcherTimer _mediaPollTimer;
    private readonly DispatcherTimer _systemPollTimer;
    private readonly DispatcherTimer _toastTimer;
    private bool _mediaWebViewReady;
    private bool _tvWebViewReady;
    private bool _isFullscreen;
    private DateTime _lastTrackAdvanceUtc = DateTime.MinValue;
    private string _activeMediaVideoId = "";

    private static readonly Dictionary<string, string> ServiceUrls = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ytmusic"] = "https://music.youtube.com",
        ["youtube"] = "https://www.youtube.com",
        ["netflix"] = "https://www.netflix.com/browse",
        ["prime"] = "https://www.primevideo.com",
        ["disney"] = "https://www.disneyplus.com"
    };

    private static readonly Dictionary<string, string> LoginUrls = new(StringComparer.OrdinalIgnoreCase)
    {
        ["youtube"] = "https://accounts.google.com/ServiceLogin?service=youtube",
        ["netflix"] = "https://www.netflix.com/login",
        ["prime"] = "https://www.primevideo.com/region/na/offers/nonprimehomepage",
        ["disney"] = "https://www.disneyplus.com/login"
    };

    public MainWindow()
    {
        InitializeComponent();
        _ota = new OtaUpdateService(_config);
        _state.Ota = _ota.State;
        _state.System.HostVersion = OtaUpdateService.CurrentHostVersion;

        // Fullscreen automatically when launched with --kiosk (used on CHUWI CarPC 2160x1440)
        var args = Environment.GetCommandLineArgs();
        if (args.Any(a => a.Equals("--kiosk", StringComparison.OrdinalIgnoreCase)))
        {
            ApplyFullscreen(true);
        }

        _mediaPollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1000) };
        _mediaPollTimer.Tick += async (_, _) => await PollMediaPlayerAsync();

        _systemPollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _systemPollTimer.Tick += async (_, _) => await RefreshSystemStatusAsync(broadcast: true);

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2400) };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            StreamingToastBorder.Visibility = Visibility.Collapsed;
        };

        Loaded += MainWindow_Loaded;
        Closing += MainWindow_Closing;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        _emulators.GameExited += () =>
        {
            Dispatcher.Invoke(async () =>
            {
                _state.ActiveGame = null;
                _state.Mode = "games";
                Activate();
                ShowToast("Voltou ao Arcade");
                await BroadcastStateAsync();
            });
        };

        _hub.CommandReceived += msg => Dispatcher.Invoke(() => _ = HandleCommandAsync(msg));
        _hub.LocalUiOutbound += json => Dispatcher.Invoke(() =>
        {
            if (_tvWebViewReady)
            {
                try { TvWebView.CoreWebView2.PostWebMessageAsString(json); } catch { }
            }
        });
        _hub.ConnectionStateChanged += () => Dispatcher.Invoke(async () =>
        {
            _state.System.BtServerActive = _hub.Bluetooth.IsAdvertising;
            _state.System.BtClientConnected = _hub.Bluetooth.IsClientConnected;
            _state.System.WsClientsCount = _hub.WebSocket.ClientsCount;
            await BroadcastStateAsync();
        });

        _ota.StateChanged += async () => await Dispatcher.InvokeAsync(async () => await BroadcastStateAsync());
        _ota.SendToRemote += async (type, payload) => await _hub.BroadcastAsync(type, payload);
        _ota.NotifyToast += text => Dispatcher.Invoke(() => ShowToast(text));
        _ota.RequestHostShutdownForUpdate += () => Dispatcher.Invoke(() => Application.Current.Shutdown());

        await InitializeWebViewsAsync();
        await RefreshSystemStatusAsync(broadcast: false);
        InitializeGuestAccess();
        await _hub.StartAsync();

        _mediaPollTimer.Start();
        _systemPollTimer.Start();
        await BroadcastStateAsync();

        // Background OTA check 10s after startup if repo is configured
        if (_config.Current.AutoCheckOnBoot && !string.IsNullOrWhiteSpace(_config.Current.GithubRepo))
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(10000);
                await _ota.CheckForUpdatesAsync(silent: true);
            });
        }
    }

    private async Task InitializeWebViewsAsync()
    {
        var profileRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Cardroid", "WebView2Profile");
        Directory.CreateDirectory(profileRoot);

        // Allow autoplay with sound (essential for YouTube/Karaoke queue auto-advance!)
        var envOptions = new CoreWebView2EnvironmentOptions("--autoplay-policy=no-user-gesture-required");
        var env = await CoreWebView2Environment.CreateAsync(null, profileRoot, envOptions);

        // 1. Apple tvOS Shell WebView
        await TvWebView.EnsureCoreWebView2Async(env);
        var tvDistDir = Path.Combine(AppContext.BaseDirectory, "www", "tv");
        if (!Directory.Exists(tvDistDir))
        {
            // Dev fallback straight to ui/dist/tv
            tvDistDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "ui", "dist", "tv"));
        }

        TvWebView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
        TvWebView.CoreWebView2.Settings.IsStatusBarEnabled = false;
        TvWebView.CoreWebView2.WebMessageReceived += (_, args) =>
        {
            _hub.HandleLocalUiMessage(args.TryGetWebMessageAsString());
        };

        if (Directory.Exists(tvDistDir))
        {
            TvWebView.CoreWebView2.SetVirtualHostNameToFolderMapping(
                "cardroid.local", tvDistDir, CoreWebView2HostResourceAccessKind.Allow);
            TvWebView.CoreWebView2.Navigate("https://cardroid.local/tv.html");
        }
        _tvWebViewReady = true;

        // 2. Persistent Streaming / YouTube / PlayReady DRM WebView
        await MediaWebView.EnsureCoreWebView2Async(env);
        MediaWebView.CoreWebView2.Settings.IsStatusBarEnabled = false;
        MediaWebView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
        MediaWebView.CoreWebView2.ContainsFullScreenElementChanged += (_, _) =>
        {
            Dispatcher.Invoke(() =>
            {
                if (MediaWebView.CoreWebView2.ContainsFullScreenElement && !_isFullscreen)
                {
                    ApplyFullscreen(true);
                }
            });
        };
        MediaWebView.CoreWebView2.WebMessageReceived += (_, args) =>
        {
            var raw = args.TryGetWebMessageAsString();
            if (raw == "__cardroid_ended")
            {
                Dispatcher.Invoke(() => _ = HandleTrackEndedAsync());
            }
        };

        // Inject Cardroid JS Media Bridge into every media page so play/pause/next/prev/seek/fullscreen/auto-next work reliably!
        await MediaWebView.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(@"
            (function() {
                let hookedVideo = null;
                function ensureFsStyle() {
                    if (document.getElementById('cardroid-fs-style')) return;
                    const st = document.createElement('style');
                    st.id = 'cardroid-fs-style';
                    st.textContent = `
                        html.cardroid-fs, html.cardroid-fs body {
                            overflow: hidden !important;
                            background: #000 !important;
                        }
                        html.cardroid-fs #masthead-container,
                        html.cardroid-fs #secondary,
                        html.cardroid-fs #below,
                        html.cardroid-fs #related,
                        html.cardroid-fs ytd-mini-guide-renderer,
                        html.cardroid-fs tp-yt-app-drawer,
                        html.cardroid-fs #guide {
                            display: none !important;
                        }
                        html.cardroid-fs #movie_player,
                        html.cardroid-fs .html5-video-player {
                            position: fixed !important;
                            top: 0 !important;
                            left: 0 !important;
                            right: 0 !important;
                            bottom: 0 !important;
                            width: 100vw !important;
                            height: 100vh !important;
                            max-width: 100vw !important;
                            max-height: 100vh !important;
                            z-index: 2147483647 !important;
                            background: #000 !important;
                        }
                        html.cardroid-fs .html5-video-container {
                            width: 100vw !important;
                            height: 100vh !important;
                        }
                        html.cardroid-fs video.html5-main-video {
                            width: 100vw !important;
                            height: 100vh !important;
                            left: 0 !important;
                            top: 0 !important;
                            object-fit: contain !important;
                        }
                    `;
                    (document.head || document.documentElement).appendChild(st);
                }
                function isYouTubeWatch() {
                    return location.hostname.includes('youtube.com') && location.pathname.startsWith('/watch');
                }
                function setYoutubeCinemaFs(enable) {
                    ensureFsStyle();
                    document.documentElement.classList.toggle('cardroid-fs', Boolean(enable));
                    setTimeout(() => window.dispatchEvent(new Event('resize')), 60);
                    setTimeout(() => window.dispatchEvent(new Event('resize')), 300);
                    return document.documentElement.classList.contains('cardroid-fs');
                }
                function pickMedia() {
                    const vids = Array.from(document.querySelectorAll('video'));
                    const active = vids.find(v => v.readyState > 0 || v.src || v.currentSrc) || vids[0];
                    return active || document.querySelector('audio');
                }
                function isAdPlaying() {
                    return Boolean(document.querySelector('.ad-showing, .ad-interrupting'));
                }
                function hookEnded(v) {
                    if (!v || v === hookedVideo) return;
                    hookedVideo = v;
                    v.addEventListener('ended', () => {
                        if (!isAdPlaying()) {
                            try { window.chrome?.webview?.postMessage('__cardroid_ended'); } catch(e) {}
                        }
                    });
                }
                function autoKickPlay() {
                    const skipBtn = document.querySelector('.ytp-skip-ad-button, .ytp-ad-skip-button, .ytp-ad-skip-button-modern');
                    if (skipBtn) { try { skipBtn.click(); } catch(e) {} }
                    const v = pickMedia();
                    if (v) {
                        hookEnded(v);
                        if (v.muted && !window.__cardroidUserMuted) v.muted = false;
                    }
                    // If user navigated away from /watch back to YouTube home/search, exit cinema fs automatically
                    if (document.documentElement.classList.contains('cardroid-fs') && !isYouTubeWatch()) {
                        document.documentElement.classList.remove('cardroid-fs');
                    }
                }
                setInterval(autoKickPlay, 900);

                window.__cardroidMedia = {
                    getVideo: pickMedia,
                    getStatus: () => {
                        const v = pickMedia();
                        if (!v) return { hasMedia: false };
                        hookEnded(v);
                        const ad = isAdPlaying();
                        const dur = isFinite(v.duration) ? v.duration : 0;
                        const cur = isFinite(v.currentTime) ? v.currentTime : 0;
                        const nearEnd = !ad && dur > 8 && cur >= (dur - 0.85);
                        return {
                            hasMedia: true,
                            isAd: ad,
                            paused: v.paused,
                            ended: (!ad && (v.ended || nearEnd)),
                            currentTime: cur,
                            duration: dur,
                            title: document.title || '',
                            url: location.href,
                            isCinemaFs: document.documentElement.classList.contains('cardroid-fs')
                        };
                    },
                    ensurePlaying: () => {
                        const v = pickMedia();
                        if (v) {
                            v.muted = false;
                            v.play().catch(()=>{});
                            return true;
                        }
                        return false;
                    },
                    pause: () => {
                        const v = pickMedia();
                        if (v) v.pause();
                    },
                    playPause: () => {
                        const v = pickMedia();
                        if (!v) return false;
                        if (v.paused) v.play().catch(()=>{}); else v.pause();
                        return !v.paused;
                    },
                    next: () => {
                        const btn = document.querySelector(
                            'ytmusic-player-bar tp-yt-paper-icon-button.next-button, ytmusic-player-bar .next-button, .ytp-next-button, button[aria-label*=""Próxima""], button[aria-label*=""Next""]'
                        );
                        if (btn) { btn.click(); return true; }
                        return false;
                    },
                    prev: () => {
                        const btn = document.querySelector(
                            'ytmusic-player-bar tp-yt-paper-icon-button.previous-button, ytmusic-player-bar .previous-button, .ytp-prev-button, button[aria-label*=""Anterior""], button[aria-label*=""Previous""]'
                        );
                        if (btn) { btn.click(); return true; }
                        return false;
                    },
                    seekDelta: (delta) => {
                        const v = pickMedia();
                        if (v && isFinite(v.currentTime)) v.currentTime = Math.max(0, v.currentTime + delta);
                    },
                    seekTo: (sec) => {
                        const v = pickMedia();
                        if (v) v.currentTime = Math.max(0, sec);
                    },
                    setCinemaFullscreen: (enable) => {
                        if (isYouTubeWatch()) return setYoutubeCinemaFs(enable);
                        return false;
                    },
                    toggleFullscreen: () => {
                        if (isYouTubeWatch()) {
                            const next = !document.documentElement.classList.contains('cardroid-fs');
                            return setYoutubeCinemaFs(next) ? 'cinema_on' : 'cinema_off';
                        }
                        return 'need_native_key';
                    },
                    toggleCaptions: () => {
                        const btn = document.querySelector('.ytp-subtitles-button, button[aria-label*=""Legenda""], button[aria-label*=""Subtitles""]');
                        if (btn) btn.click();
                    },
                    ensureInputFocus: () => {
                        const ae = document.activeElement;
                        if (ae && (ae.tagName === 'INPUT' || ae.tagName === 'TEXTAREA' || ae.isContentEditable)) {
                            return true;
                        }
                        const candidates = Array.from(document.querySelectorAll('input:not([type=""hidden""]):not([type=""checkbox""]):not([type=""radio""]):not([type=""submit""]):not([type=""button""]):not([disabled]), textarea:not([disabled])'));
                        const visible = candidates.find(el => {
                            const r = el.getBoundingClientRect();
                            return r.width > 12 && r.height > 12 && getComputedStyle(el).visibility !== 'hidden';
                        });
                        if (visible) {
                            visible.focus();
                            if (visible.click) visible.click();
                            return true;
                        }
                        return false;
                    }
                };
            })();
        ");

        _mediaWebViewReady = true;
    }

    private async Task HandleCommandAsync(ProtocolMessage msg)
    {
        var p = msg.Payload;
        switch (msg.Type)
        {
            case "state.request":
                await BroadcastStateAsync();
                break;

            case "ping":
                await _hub.BroadcastAsync("pong", new { ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() });
                break;

            case "app.launch":
                await HandleAppLaunchAsync(p);
                break;

            case "youtube.search":
                await HandleYouTubeSearchAsync(p);
                break;

            case "queue.add":
                await HandleQueueAddAsync(p);
                break;

            case "queue.playIndex":
                await PlayChannelIndexAsync(
                    NormalizeChannel(GetString(p, "channel", _state.ActiveChannel)),
                    GetInt(p, "index", 0));
                break;

            case "queue.remove":
                await HandleQueueRemoveAsync(
                    NormalizeChannel(GetString(p, "channel", _state.ActiveChannel)),
                    GetString(p, "id"));
                break;

            case "queue.clear":
                await HandleQueueClearAsync(NormalizeChannel(GetString(p, "channel", _state.ActiveChannel)));
                break;

            case "queue.setAutoplay":
                await HandleSetAutoplayAsync(
                    NormalizeChannel(GetString(p, "channel", _state.ActiveChannel)),
                    GetBool(p, "enabled", false));
                break;

            case "suggestions.refresh":
                _ = RefreshSuggestionsForChannelAsync(
                    NormalizeChannel(GetString(p, "channel", _state.ActiveChannel)),
                    GetString(p, "videoId"));
                break;

            case "media.command":
                await HandleMediaCommandAsync(p);
                break;

            case "input.key":
                EnsureHostKeyboardFocus();
                HandleInputKey(GetString(p, "key"));
                break;

            case "input.text":
                await HandleInputTextAsync(GetString(p, "text"), GetBool(p, "submit"));
                break;

            case "input.mouse":
                HandleMouseInput(p);
                break;

            case "games.list":
                await _hub.BroadcastAsync("games.library", _emulators.ScanLibrary());
                break;

            case "games.launch":
                await HandleGameLaunchAsync(GetString(p, "gameId"));
                break;

            case "games.command":
                await HandleGameCommandAsync(GetString(p, "action"));
                break;

            case "system.command":
                await HandleSystemCommandAsync(p);
                break;

            case "thumb.request":
                // Skip background thumbnail transfers while an emulator game is active to keep BT radio dedicated to gamepads + A2DP!
                if (_state.Mode != "game_running")
                {
                    _ = HandleThumbRequestAsync(GetString(p, "key"), GetString(p, "url"));
                }
                break;

            case "ota.hello":
                await _ota.HandleRemoteHelloAsync(
                    GetString(p, "uiVersion", "1.0.0"),
                    GetInt(p, "apkCode", 1),
                    GetBool(p, "isDeviceOwner", false));
                break;

            case "ota.setRepo":
                _ = _ota.SetRepoAsync(GetString(p, "repo"));
                break;

            case "ota.check":
                _ = _ota.CheckForUpdatesAsync(silent: false);
                break;

            case "ota.install":
                bool hasRemote = _hub.Bluetooth.IsClientConnected || _hub.WebSocket.ClientsCount > 0;
                _ = _ota.InstallAvailableUpdateAsync(hasRemote);
                break;

            case "ota.transfer.ack":
                await _ota.HandleRemoteTransferAckAsync(
                    GetString(p, "status"),
                    GetString(p, "detail"),
                    GetString(p, "uiVersion"),
                    GetInt(p, "apkCode", 0));
                break;

            case "ota.pushLocalUi":
                _ = _ota.PushLocalUiZipAsync(GetString(p, "zipPath"), GetString(p, "version", "1.0.1"));
                break;

            case "guests.setEnabled":
            case "guests.rotateCode":
            case "guests.revoke":
            case "guests.revokeAll":
            case "guests.setOwner":
                await HandleGuestAdminCommandAsync(msg.Type, p);
                break;
        }
    }

    private async Task HandleAppLaunchAsync(JsonElement? p)
    {
        var target = GetString(p, "target", "home").ToLowerInvariant();
        if (target == "home" || target == "games" || target == "settings")
        {
            if (_state.Mode == "game_running") _emulators.QuitActiveGame();
            _state.Mode = target;
            _state.Streaming = null;
            ShowTvShell();
            if (target == "games")
                await _hub.BroadcastAsync("games.library", _emulators.ScanLibrary());
            await BroadcastStateAsync();
            return;
        }

        if (target == "ytmusic")
        {
            if (_state.Mode == "game_running") _emulators.QuitActiveGame();
            _state.ActiveChannel = "ytmusic";
            _state.Mode = "ytmusic";
            SyncLegacyQueueMirror();
            ShowTvShell(); // Apple Music Karaoke stage on top while MediaWebView plays audio off-canvas!
            await BroadcastStateAsync();
            return;
        }

        if (target == "youtube")
        {
            if (_state.Mode == "game_running") _emulators.QuitActiveGame();
            _state.ActiveChannel = "youtube";
            SyncLegacyQueueMirror();
            // If video queue already ended and we have suggestions, show the Apple TV End-Screen suggestions!
            if (_state.VideoQueueEnded && _state.VideoSuggestions.Count > 0)
            {
                _state.Mode = "youtube_suggestions";
                ShowTvShell();
                await BroadcastStateAsync();
                return;
            }
            // If a video is currently active in the video queue, return directly to it without reloading!
            if (_state.VideoQueueIndex >= 0 && _state.VideoQueueIndex < _state.VideoQueue.Count &&
                _activeMediaVideoId == _state.VideoQueue[_state.VideoQueueIndex].VideoId)
            {
                _state.Mode = "youtube";
                MediaWebView.Visibility = Visibility.Visible;
                MediaWebView.Margin = new Thickness(0);
                TvWebView.Visibility = Visibility.Collapsed;
                await BroadcastStateAsync();
                return;
            }
            _state.Mode = "youtube";
            _state.Streaming = new StreamingState { Service = "youtube", Url = ServiceUrls["youtube"], IsFullscreen = true };
            ShowMediaLayer(ServiceUrls["youtube"]);
            ShowToast("Abrindo YouTube Vídeos");
            await BroadcastStateAsync();
            return;
        }

        if (ServiceUrls.TryGetValue(target, out var url))
        {
            if (_state.Mode == "game_running") _emulators.QuitActiveGame();
            _state.Mode = target;
            _state.Streaming = new StreamingState { Service = target, Url = url, IsFullscreen = true };
            ShowMediaLayer(url);
            ShowToast($"Abrindo {FormatServiceName(target)}");
            await BroadcastStateAsync();
        }
    }

    private static string NormalizeChannel(string? ch) =>
        string.Equals(ch, "youtube", StringComparison.OrdinalIgnoreCase) ? "youtube" : "ytmusic";

    private List<QueueItem> GetChannelQueue(string ch) =>
        ch == "youtube" ? _state.VideoQueue : _state.MusicQueue;

    private int GetChannelIndex(string ch) =>
        ch == "youtube" ? _state.VideoQueueIndex : _state.MusicQueueIndex;

    private void SetChannelIndex(string ch, int idx)
    {
        if (ch == "youtube") _state.VideoQueueIndex = idx;
        else _state.MusicQueueIndex = idx;
    }

    private void SyncLegacyQueueMirror()
    {
        _state.Queue = GetChannelQueue(_state.ActiveChannel);
        _state.QueueIndex = GetChannelIndex(_state.ActiveChannel);
    }

    private async Task HandleYouTubeSearchAsync(JsonElement? p)
    {
        var reqId = GetString(p, "requestId");
        var source = NormalizeChannel(GetString(p, "source", "ytmusic"));
        var query = GetString(p, "query");
        var items = await _youtube.SearchAsync(query, source);
        await _hub.BroadcastAsync("search.results", new { requestId = reqId, source, query, items });
    }

    private async Task HandleQueueAddAsync(JsonElement? p)
    {
        if (p == null || !p.Value.TryGetProperty("item", out var itemEl)) return;
        var item = ProtocolJson.Deserialize<QueueItem>(itemEl.GetRawText());
        if (item == null || string.IsNullOrWhiteSpace(item.VideoId)) return;

        // Strictly isolate YouTube Music queue vs YouTube Video queue!
        var explicitChannel = GetString(p, "channel");
        var channel = NormalizeChannel(string.IsNullOrWhiteSpace(explicitChannel) ? item.Source : explicitChannel);
        item.Source = channel;
        item.Id = Guid.NewGuid().ToString("N")[..10];
        if (string.IsNullOrWhiteSpace(item.ThumbKey))
            item.ThumbKey = YouTubeService.MakeThumbKey(item.VideoId);
        if (!string.IsNullOrWhiteSpace(item.ThumbUrl))
            _youtube.RegisterThumbUrl(item.ThumbKey, item.ThumbUrl);

        await EnqueueAsync(channel, item, GetBool(p, "playNow"), allowAutoStart: true, toastText: null);
    }

    /// <summary>Shared by the trusted remotes and the guest phones (which never get playNow).</summary>
    private async Task EnqueueAsync(string channel, QueueItem item, bool playNow, bool allowAutoStart, string? toastText)
    {
        var q = GetChannelQueue(channel);
        int curIdx = GetChannelIndex(channel);
        bool queueWasEnded = channel == "youtube" ? _state.VideoQueueEnded : _state.MusicQueueEnded;
        bool shouldAutoStart = playNow || (allowAutoStart && (q.Count == 0 || curIdx < 0 || queueWasEnded));

        if (playNow && curIdx >= 0 && curIdx < q.Count)
        {
            q.Insert(curIdx + 1, item);
            await PlayChannelIndexAsync(channel, curIdx + 1);
        }
        else
        {
            q.Add(item);
            if (shouldAutoStart)
            {
                await PlayChannelIndexAsync(channel, q.Count - 1);
            }
            else
            {
                if (channel == "youtube") _state.VideoQueueEnded = false;
                else _state.MusicQueueEnded = false;
                SyncLegacyQueueMirror();
                ShowToast(toastText ?? (channel == "youtube"
                    ? $"Vídeo na fila ({q.Count}): {item.Title}"
                    : $"Música na fila ({q.Count}): {item.Title}"));
                await BroadcastStateAsync();
            }
        }
    }

    private async Task HandleQueueRemoveAsync(string channel, string id)
    {
        var q = GetChannelQueue(channel);
        var idx = q.FindIndex(x => x.Id == id);
        if (idx < 0) return;
        q.RemoveAt(idx);
        int cur = GetChannelIndex(channel);
        if (idx < cur) SetChannelIndex(channel, cur - 1);
        else if (idx == cur && cur >= q.Count) SetChannelIndex(channel, q.Count - 1);
        SyncLegacyQueueMirror();
        await BroadcastStateAsync();
    }

    private async Task HandleQueueClearAsync(string channel)
    {
        GetChannelQueue(channel).Clear();
        SetChannelIndex(channel, -1);
        if (channel == "youtube") _state.VideoQueueEnded = false;
        else _state.MusicQueueEnded = false;
        SyncLegacyQueueMirror();
        ShowToast(channel == "youtube" ? "Fila de vídeos limpa" : "Fila de músicas limpa");
        await BroadcastStateAsync();
    }

    private async Task HandleSetAutoplayAsync(string channel, bool enabled)
    {
        if (channel == "youtube") _state.VideoAutoplay = enabled;
        else _state.MusicAutoplay = enabled;
        ShowToast(enabled
            ? (channel == "youtube" ? "Autoplay de vídeos ativado" : "Autoplay de músicas ativado")
            : "Autoplay desativado");
        await BroadcastStateAsync();
    }

    private async Task PlayChannelIndexAsync(string channel, int index)
    {
        var q = GetChannelQueue(channel);
        if (index < 0 || index >= q.Count) return;

        _lastTrackAdvanceUtc = DateTime.UtcNow;
        _state.ActiveChannel = channel;
        SetChannelIndex(channel, index);
        if (channel == "youtube") _state.VideoQueueEnded = false;
        else _state.MusicQueueEnded = false;
        SyncLegacyQueueMirror();

        var item = q[index];
        _activeMediaVideoId = item.VideoId;

        _state.NowPlaying = new NowPlayingState
        {
            Title = item.Title,
            Artist = item.Artist,
            Source = channel,
            VideoId = item.VideoId,
            IsPlaying = true,
            ThumbKey = item.ThumbKey,
            HasThumb = true,
            PositionSec = 0,
            DurationSec = 0
        };

        var url = $"https://www.youtube.com/watch?v={Uri.EscapeDataString(item.VideoId)}&autoplay=1";

        if (channel == "youtube")
        {
            _state.Mode = "youtube";
            ShowMediaLayer(url);
        }
        else
        {
            _state.Mode = "ytmusic";
            if (_mediaWebViewReady) MediaWebView.CoreWebView2.Navigate(url);
            ShowTvShell();
        }

        ShowToast($"Tocando ({index + 1}/{q.Count}): {item.Title}");
        await BroadcastStateAsync();

        // Fetch fresh personalized Up-Next suggestions for this channel in the background!
        _ = RefreshSuggestionsForChannelAsync(channel, item.VideoId);

        // Ensure playback starts cleanly (and expand to Cinema Fullscreen when in YouTube video mode!)
        _ = Task.Run(async () =>
        {
            await Task.Delay(1800);
            await Dispatcher.InvokeAsync(async () =>
            {
                if (_mediaWebViewReady && _activeMediaVideoId == item.VideoId)
                {
                    try
                    {
                        await MediaWebView.CoreWebView2.ExecuteScriptAsync("window.__cardroidMedia?.ensurePlaying()");
                        if (channel == "youtube")
                        {
                            await MediaWebView.CoreWebView2.ExecuteScriptAsync("window.__cardroidMedia?.setCinemaFullscreen(true)");
                        }
                    }
                    catch { }
                }
            });
        });
    }

    private async Task RefreshSuggestionsForChannelAsync(string channel, string? seedVideoId)
    {
        var q = GetChannelQueue(channel);
        if (string.IsNullOrWhiteSpace(seedVideoId))
        {
            int idx = GetChannelIndex(channel);
            if (idx >= 0 && idx < q.Count) seedVideoId = q[idx].VideoId;
            else if (q.Count > 0) seedVideoId = q[^1].VideoId;
            else if (!string.IsNullOrWhiteSpace(_state.NowPlaying.VideoId)) seedVideoId = _state.NowPlaying.VideoId;
        }
        if (string.IsNullOrWhiteSpace(seedVideoId)) return;

        var exclude = new HashSet<string>(q.Select(x => x.VideoId), StringComparer.OrdinalIgnoreCase);
        var suggestions = await _youtube.GetSuggestionsAsync(seedVideoId, channel, exclude);
        if (suggestions.Count == 0) return;

        await Dispatcher.InvokeAsync(async () =>
        {
            if (channel == "youtube") _state.VideoSuggestions = suggestions;
            else _state.MusicSuggestions = suggestions;
            await BroadcastStateAsync();
        });
    }

    private async Task HandleTrackEndedAsync()
    {
        // Guard against double-advance within 3.5 seconds of switching tracks
        if ((DateTime.UtcNow - _lastTrackAdvanceUtc).TotalSeconds < 3.5) return;
        if (_state.Mode is not ("ytmusic" or "youtube")) return;

        var channel = _state.ActiveChannel;
        var q = GetChannelQueue(channel);
        int idx = GetChannelIndex(channel);

        // 1. Advance to next item in THIS channel's queue if available
        if (idx >= 0 && idx + 1 < q.Count)
        {
            await PlayChannelIndexAsync(channel, idx + 1);
            return;
        }

        // 2. End of queue reached!
        _lastTrackAdvanceUtc = DateTime.UtcNow;
        var suggestions = channel == "youtube" ? _state.VideoSuggestions : _state.MusicSuggestions;
        bool autoplayOn = channel == "youtube" ? _state.VideoAutoplay : _state.MusicAutoplay;

        // If Autoplay (∞) is ON and we have a suggestion, auto-queue & play it seamlessly!
        if (autoplayOn && suggestions.Count > 0)
        {
            var nextSug = suggestions[0];
            suggestions.RemoveAt(0);
            var nextItem = new QueueItem
            {
                Id = Guid.NewGuid().ToString("N")[..10],
                VideoId = nextSug.VideoId,
                Title = nextSug.Title,
                Artist = nextSug.Artist,
                Duration = nextSug.Duration,
                Source = channel,
                ThumbKey = nextSug.ThumbKey,
                ThumbUrl = nextSug.ThumbUrl
            };
            q.Add(nextItem);
            await PlayChannelIndexAsync(channel, q.Count - 1);
            return;
        }

        // Otherwise stop YouTube's own hidden player and showcase Up-Next Suggestions on BOTH screens!
        if (_mediaWebViewReady)
        {
            try
            {
                await MediaWebView.CoreWebView2.ExecuteScriptAsync("window.__cardroidMedia?.pause()");
                await MediaWebView.CoreWebView2.ExecuteScriptAsync("window.__cardroidMedia?.setCinemaFullscreen(false)");
            }
            catch { }
        }

        _state.NowPlaying.IsPlaying = false;
        if (channel == "youtube")
        {
            _state.VideoQueueEnded = true;
            _state.Mode = "youtube_suggestions";
            ShowTvShell();
            ShowToast("Fim da fila — escolha o próximo vídeo sugerido!");
        }
        else
        {
            _state.MusicQueueEnded = true;
            _state.Mode = "ytmusic";
            ShowTvShell();
            ShowToast("Fim da fila — veja as músicas sugeridas!");
        }

        if (suggestions.Count == 0 && !string.IsNullOrWhiteSpace(_activeMediaVideoId))
        {
            _ = RefreshSuggestionsForChannelAsync(channel, _activeMediaVideoId);
        }

        await BroadcastStateAsync();
    }

    private async Task HandleMediaCommandAsync(JsonElement? p)
    {
        var action = GetString(p, "action");
        var channel = _state.ActiveChannel;
        var q = GetChannelQueue(channel);
        int idx = GetChannelIndex(channel);

        switch (action)
        {
            case "playPause":
                if (_mediaWebViewReady)
                    await MediaWebView.CoreWebView2.ExecuteScriptAsync("window.__cardroidMedia?.playPause()");
                else
                    _input.SendNamedKey("playpause");
                _state.NowPlaying.IsPlaying = !_state.NowPlaying.IsPlaying;
                await BroadcastStateAsync();
                break;

            case "next":
                if (q.Count > 0 && idx + 1 < q.Count)
                {
                    await PlayChannelIndexAsync(channel, idx + 1);
                }
                else
                {
                    var sugs = channel == "youtube" ? _state.VideoSuggestions : _state.MusicSuggestions;
                    if (sugs.Count > 0)
                    {
                        // Even at the end of queue, pressing Next plays the #1 related suggestion!
                        var pick = sugs[0];
                        sugs.RemoveAt(0);
                        q.Add(new QueueItem
                        {
                            Id = Guid.NewGuid().ToString("N")[..10],
                            VideoId = pick.VideoId,
                            Title = pick.Title,
                            Artist = pick.Artist,
                            Duration = pick.Duration,
                            Source = channel,
                            ThumbKey = pick.ThumbKey,
                            ThumbUrl = pick.ThumbUrl
                        });
                        await PlayChannelIndexAsync(channel, q.Count - 1);
                    }
                    else if (_mediaWebViewReady)
                    {
                        var clicked = await MediaWebView.CoreWebView2.ExecuteScriptAsync("window.__cardroidMedia?.next()");
                        if (clicked != "true") _input.SendNamedKey("nexttrack");
                        ShowToast("Próxima faixa");
                        await BroadcastStateAsync();
                    }
                    else
                    {
                        _input.SendNamedKey("nexttrack");
                    }
                }
                break;

            case "prev":
                if (q.Count > 0 && _state.NowPlaying.PositionSec > 4.5 && _mediaWebViewReady)
                {
                    await MediaWebView.CoreWebView2.ExecuteScriptAsync("window.__cardroidMedia?.seekTo(0)");
                    ShowToast("Reiniciando faixa");
                    await BroadcastStateAsync();
                }
                else if (q.Count > 0 && idx > 0)
                {
                    await PlayChannelIndexAsync(channel, idx - 1);
                }
                else if (_mediaWebViewReady)
                {
                    var clicked = await MediaWebView.CoreWebView2.ExecuteScriptAsync("window.__cardroidMedia?.prev()");
                    if (clicked != "true") _input.SendNamedKey("prevtrack");
                    ShowToast("Faixa anterior");
                    await BroadcastStateAsync();
                }
                else
                {
                    _input.SendNamedKey("prevtrack");
                }
                break;

            case "seekDelta":
                var delta = GetDouble(p, "value", 10);
                if (_mediaWebViewReady)
                    await MediaWebView.CoreWebView2.ExecuteScriptAsync($"window.__cardroidMedia?.seekDelta({delta.ToString(System.Globalization.CultureInfo.InvariantCulture)})");
                ShowToast(delta >= 0 ? $"+{delta:0}s" : $"{delta:0}s");
                break;

            case "seek":
                var sec = GetDouble(p, "value", 0);
                if (_mediaWebViewReady)
                    await MediaWebView.CoreWebView2.ExecuteScriptAsync($"window.__cardroidMedia?.seekTo({sec.ToString(System.Globalization.CultureInfo.InvariantCulture)})");
                break;

            case "toggleFullscreen":
                if (_mediaWebViewReady)
                {
                    var res = await MediaWebView.CoreWebView2.ExecuteScriptAsync("window.__cardroidMedia?.toggleFullscreen()");
                    if (res.Contains("cinema_on"))
                    {
                        MediaWebView.Margin = new Thickness(0);
                        TvWebView.Visibility = Visibility.Collapsed;
                        ShowToast("Tela Cheia Ativada");
                    }
                    else if (res.Contains("cinema_off"))
                    {
                        ShowToast("Tela Cheia Desativada");
                    }
                    else
                    {
                        // Real hardware 'F' key has a genuine user gesture for Netflix / Prime / Disney+!
                        EnsureHostKeyboardFocus();
                        _input.SendNamedKey("f");
                    }
                }
                else
                {
                    EnsureHostKeyboardFocus();
                    _input.SendNamedKey("f");
                }
                break;

            case "toggleCaptions":
                if (_mediaWebViewReady)
                    await MediaWebView.CoreWebView2.ExecuteScriptAsync("window.__cardroidMedia?.toggleCaptions()");
                else
                    _input.SendNamedKey("c");
                break;

            case "toggleVideoView":
                if (TvWebView.Visibility == Visibility.Visible)
                {
                    MediaWebView.Margin = new Thickness(0);
                    TvWebView.Visibility = Visibility.Collapsed;
                    _state.Mode = "youtube";
                    if (_mediaWebViewReady)
                        await MediaWebView.CoreWebView2.ExecuteScriptAsync("window.__cardroidMedia?.setCinemaFullscreen(true)");
                    ShowToast("Modo Vídeo em Tela Cheia");
                }
                else
                {
                    if (_mediaWebViewReady)
                        await MediaWebView.CoreWebView2.ExecuteScriptAsync("window.__cardroidMedia?.setCinemaFullscreen(false)");
                    ShowTvShell();
                    _state.Mode = "ytmusic";
                    ShowToast("Modo Palco Karaokê");
                }
                await BroadcastStateAsync();
                break;
        }
    }

    private void EnsureHostKeyboardFocus()
    {
        if (TvWebView.Visibility != Visibility.Visible)
        {
            if (!IsActive) Activate();
            MediaWebView.Focus();
        }
    }

    private async Task HandleInputTextAsync(string text, bool submit)
    {
        if (TvWebView.Visibility != Visibility.Visible && _mediaWebViewReady)
        {
            if (!IsActive) Activate();
            MediaWebView.Focus();
            try
            {
                await MediaWebView.CoreWebView2.ExecuteScriptAsync("window.__cardroidMedia?.ensureInputFocus()");
            }
            catch { }
        }
        _input.TypeUnicodeText(text, submit);
    }

    private void ApplyFullscreen(bool fullscreen)
    {
        _isFullscreen = fullscreen;
        if (fullscreen)
        {
            // True edge-to-edge fullscreen covering the taskbar on CHUWI 14" 2160x1440
            WindowState = WindowState.Normal;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Maximized;
        }
        else
        {
            WindowState = WindowState.Normal;
            ResizeMode = ResizeMode.CanResize;
            Width = 1280;
            Height = 853; // Exact 3:2 preview ratio matching CHUWI 2160x1440
        }
    }

    private void HandleInputKey(string key)
    {
        if (key == "back" && TvWebView.Visibility != Visibility.Visible && _mediaWebViewReady && MediaWebView.CoreWebView2.CanGoBack)
        {
            MediaWebView.CoreWebView2.GoBack();
            return;
        }
        _input.SendNamedKey(key);
    }

    private void HandleMouseInput(JsonElement? p)
    {
        var action = GetString(p, "action");
        switch (action)
        {
            case "move":
                _input.MoveMouse(GetInt(p, "dx", 0), GetInt(p, "dy", 0));
                break;
            case "click":
                _input.LeftClick();
                break;
            case "rightClick":
                _input.RightClick();
                break;
            case "scroll":
                _input.Scroll(GetInt(p, "dy", 0));
                break;
        }
    }

    private async Task HandleGameLaunchAsync(string gameId)
    {
        var (ok, message, active) = _emulators.LaunchGame(gameId);
        ShowToast(message);
        if (ok && active != null)
        {
            _state.Mode = "game_running";
            _state.ActiveGame = active;
        }
        await BroadcastStateAsync();
    }

    private async Task HandleGameCommandAsync(string action)
    {
        if (_state.ActiveGame == null) return;
        switch (action)
        {
            case "saveState":
                _emulators.SendRetroArchUdp("SAVE_STATE");
                ShowToast($"Estado salvo (Slot #{_state.ActiveGame.Slot})");
                break;
            case "loadState":
                _emulators.SendRetroArchUdp("LOAD_STATE");
                ShowToast($"Estado carregado (Slot #{_state.ActiveGame.Slot})");
                break;
            case "slotNext":
                _state.ActiveGame.Slot = Math.Min(9, _state.ActiveGame.Slot + 1);
                _emulators.SendRetroArchUdp("STATE_SLOT_PLUS");
                ShowToast($"Slot #{_state.ActiveGame.Slot}");
                break;
            case "slotPrev":
                _state.ActiveGame.Slot = Math.Max(0, _state.ActiveGame.Slot - 1);
                _emulators.SendRetroArchUdp("STATE_SLOT_MINUS");
                ShowToast($"Slot #{_state.ActiveGame.Slot}");
                break;
            case "pause":
                _state.ActiveGame.Paused = !_state.ActiveGame.Paused;
                _emulators.SendRetroArchUdp("PAUSE_TOGGLE");
                ShowToast(_state.ActiveGame.Paused ? "Jogo Pausado" : "Jogo Retomado");
                break;
            case "fastForward":
                _state.ActiveGame.FastForward = !_state.ActiveGame.FastForward;
                _emulators.SendRetroArchUdp("FAST_FORWARD");
                ShowToast(_state.ActiveGame.FastForward ? "Avanço Rápido Ligado" : "Velocidade Normal");
                break;
            case "diskSwap":
                _emulators.SendRetroArchUdp("DISK_EJECT_TOGGLE");
                _emulators.SendRetroArchUdp("DISK_NEXT");
                _emulators.SendRetroArchUdp("DISK_EJECT_TOGGLE");
                ShowToast("Disco alternado");
                break;
            case "reset":
                _emulators.SendRetroArchUdp("RESET");
                ShowToast("Jogo reiniciado");
                break;
            case "quit":
                _emulators.QuitActiveGame();
                _state.ActiveGame = null;
                _state.Mode = "games";
                Activate();
                ShowToast("Jogo encerrado");
                break;
        }
        await BroadcastStateAsync();
    }

    private async Task HandleSystemCommandAsync(JsonElement? p)
    {
        var action = GetString(p, "action");
        switch (action)
        {
            case "setVolume":
                _state.System.Volume = _system.SetMasterVolume(GetInt(p, "value", 50));
                _state.System.Muted = _system.GetMuted();
                ShowToast($"Volume {_state.System.Volume}%");
                break;
            case "toggleMute":
                _state.System.Muted = _system.ToggleMute();
                ShowToast(_state.System.Muted ? "Áudio Mudo" : $"Volume {_state.System.Volume}%");
                break;
            case "setBrightness":
                _state.System.Brightness = _system.SetBrightness(GetInt(p, "value", 85));
                ShowToast($"Brilho {_state.System.Brightness}%");
                break;
            case "setNightDimmer":
                _state.System.NightDimmer = Math.Clamp(GetInt(p, "value", 0), 0, 75);
                NightDimmerLayer.Opacity = _state.System.NightDimmer / 100.0;
                ShowToast(_state.System.NightDimmer > 0 ? $"Modo Noturno {_state.System.NightDimmer}%" : "Modo Noturno Desligado");
                break;
            case "setTheme":
                _state.System.Theme = GetString(p, "value", "dark") == "light" ? "light" : "dark";
                ShowToast(_state.System.Theme == "light" ? "Tema Claro" : "Tema Escuro");
                break;
            case "openLogin":
                var svc = GetString(p, "value", "youtube").ToLowerInvariant();
                if (LoginUrls.TryGetValue(svc, out var loginUrl))
                {
                    _state.Mode = svc;
                    _state.Streaming = new StreamingState { Service = svc, Url = loginUrl, LoginMode = true };
                    ShowMediaLayer(loginUrl);
                    ShowToast($"Login {FormatServiceName(svc)} — use o teclado no celular");
                }
                break;
            case "btAudioReconnect":
                _system.OpenBluetoothAudioConnect();
                ShowToast("Abrindo painel Bluetooth...");
                break;
            case "sleep":
                ShowToast("Suspendendo CarPC...");
                await BroadcastStateAsync();
                _system.SleepPc();
                return;
            case "shutdown":
                ShowToast("Desligando CarPC...");
                await BroadcastStateAsync();
                _system.ShutdownPc();
                return;
        }
        await BroadcastStateAsync();
    }

    private async Task HandleThumbRequestAsync(string key, string url)
    {
        if (string.IsNullOrWhiteSpace(key)) return;
        string? localCover = null;
        if (key.StartsWith("game_"))
        {
            localCover = _emulators.FindGameByThumbKey(key)?.CoverPath;
        }

        var b64 = await _youtube.GetCompressedThumbBase64Async(key, url, localCover);
        if (!string.IsNullOrEmpty(b64))
        {
            await _hub.BroadcastAsync("thumb.data", new { key, mime = "image/jpeg", base64 = b64 });
        }
    }

    private async Task PollMediaPlayerAsync()
    {
        if (!_mediaWebViewReady) return;
        if (_state.Mode is not ("ytmusic" or "youtube" or "netflix" or "prime" or "disney")) return;

        try
        {
            var raw = await MediaWebView.CoreWebView2.ExecuteScriptAsync("window.__cardroidMedia?.getStatus()");
            if (string.IsNullOrWhiteSpace(raw) || raw == "null") return;

            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            if (!root.TryGetProperty("hasMedia", out var hm) || !hm.GetBoolean()) return;

            bool paused = root.TryGetProperty("paused", out var pa) && pa.GetBoolean();
            bool ended = root.TryGetProperty("ended", out var en) && en.GetBoolean();
            double cur = root.TryGetProperty("currentTime", out var ct) ? ct.GetDouble() : 0;
            double dur = root.TryGetProperty("duration", out var du) ? du.GetDouble() : 0;

            bool changed =
                _state.NowPlaying.IsPlaying != !paused ||
                Math.Abs(_state.NowPlaying.PositionSec - cur) >= 1.5 ||
                Math.Abs(_state.NowPlaying.DurationSec - dur) >= 1.5;

            _state.NowPlaying.IsPlaying = !paused;
            _state.NowPlaying.PositionSec = cur;
            _state.NowPlaying.DurationSec = dur;

            // Karaoke / Video end-of-track handler (advances queue OR shows suggestions / autoplay!)
            if (ended && (DateTime.UtcNow - _lastTrackAdvanceUtc).TotalSeconds >= 3.5 &&
                (_state.Mode == "ytmusic" || _state.Mode == "youtube"))
            {
                await HandleTrackEndedAsync();
                return;
            }

            if (changed) await BroadcastStateAsync();
        }
        catch { }
    }

    private async Task RefreshSystemStatusAsync(bool broadcast)
    {
        var (wifiOk, ssid) = await Task.Run(() => _system.GetWifiStatus());
        var (audioName, gamepads) = await Task.Run(() => _system.GetAudioAndBluetoothDevices());

        _state.System.Volume = _system.GetMasterVolume();
        _state.System.Muted = _system.GetMuted();
        _state.System.Brightness = _system.GetBrightness();
        _state.System.WifiConnected = wifiOk;
        _state.System.WifiSsid = ssid;
        _state.System.BtAudioName = audioName;
        _state.System.BtGamepads = gamepads;
        _state.System.BtServerActive = _hub.Bluetooth.IsAdvertising;
        _state.System.BtClientConnected = _hub.Bluetooth.IsClientConnected;
        _state.System.WsClientsCount = _hub.WebSocket.ClientsCount;

        if (broadcast) await BroadcastStateAsync();
    }

    private void ShowTvShell()
    {
        // Keep MediaWebView Visible & full-sized off-canvas so its Win32 HWND NEVER covers TvWebView
        // while YouTube Music audio & JS bridge stay 100% active and unthrottled!
        MediaWebView.Visibility = Visibility.Visible;
        MediaWebView.Margin = new Thickness(-5000, 0, 5000, 0);
        TvWebView.Visibility = Visibility.Visible;
    }

    private void ShowMediaLayer(string url)
    {
        MediaWebView.Visibility = Visibility.Visible;
        MediaWebView.Margin = new Thickness(0);
        if (_mediaWebViewReady) MediaWebView.CoreWebView2.Navigate(url);
        TvWebView.Visibility = Visibility.Collapsed;
    }

    private void ShowToast(string text)
    {
        _state.Toast = new ToastState
        {
            Text = text,
            Ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        };

        // Also show WPF HUD toast when streaming full-screen covers the TV shell!
        if (TvWebView.Visibility != Visibility.Visible)
        {
            StreamingToastText.Text = text;
            StreamingToastBorder.Visibility = Visibility.Visible;
            _toastTimer.Stop();
            _toastTimer.Start();
        }
    }

    private async Task BroadcastStateAsync() => await _hub.BroadcastAsync("state.snapshot", _state);

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F11)
        {
            ApplyFullscreen(!_isFullscreen);
        }
        else if (e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.Control)
        {
            Close();
        }
    }

    private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        _mediaPollTimer.Stop();
        _systemPollTimer.Stop();
        _emulators.QuitActiveGame();
        _hub.Dispose();
        _youtube.Dispose();
        _ota.Dispose();
    }

    private static string FormatServiceName(string s) => s switch
    {
        "ytmusic" => "YouTube Music",
        "youtube" => "YouTube",
        "netflix" => "Netflix",
        "prime" => "Prime Video",
        "disney" => "Disney+",
        _ => s
    };

    private static string GetString(JsonElement? el, string key, string fallback = "") =>
        el != null && el.Value.ValueKind == JsonValueKind.Object && el.Value.TryGetProperty(key, out var v)
            ? (v.ValueKind == JsonValueKind.String ? v.GetString() ?? fallback : v.ToString())
            : fallback;

    private static int GetInt(JsonElement? el, string key, int fallback = 0) =>
        el != null && el.Value.ValueKind == JsonValueKind.Object && el.Value.TryGetProperty(key, out var v) && v.TryGetInt32(out var i)
            ? i : fallback;

    private static double GetDouble(JsonElement? el, string key, double fallback = 0) =>
        el != null && el.Value.ValueKind == JsonValueKind.Object && el.Value.TryGetProperty(key, out var v) && v.TryGetDouble(out var d)
            ? d : fallback;

    private static bool GetBool(JsonElement? el, string key, bool fallback = false) =>
        el != null && el.Value.ValueKind == JsonValueKind.Object && el.Value.TryGetProperty(key, out var v) &&
        (v.ValueKind == JsonValueKind.True || v.ValueKind == JsonValueKind.False)
            ? v.GetBoolean() : fallback;
}
