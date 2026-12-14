using System.Text.Json;
using System.Text.RegularExpressions;
using CardroidHost.Protocol;
using CardroidHost.Services;

namespace CardroidHost;

/// <summary>
/// Passenger phones (cardroid.leesugano.space). Guests reach the car only through the relay and only
/// through this file: they may search, add songs/videos to the queues and remove the items they added
/// themselves. Volume, playback, streaming logins, games, system power and OTA stay with the MI 8 Lite.
/// </summary>
public partial class MainWindow
{
    private const int MaxPendingPerGuest = 15;
    private const int MaxQueueLength = 300;
    private static readonly TimeSpan GuestSearchInterval = TimeSpan.FromSeconds(1);
    private static readonly Regex VideoIdRegex = new("^[A-Za-z0-9_-]{11}$", RegexOptions.Compiled);

    private sealed class GuestSession
    {
        public required string Sid { get; init; }
        public required string DeviceId { get; init; }
        public required string Name { get; init; }
        public DateTime LastSearchUtc { get; set; } = DateTime.MinValue;
    }

    private GuestAccessService _guests = null!;
    private readonly Dictionary<string, GuestSession> _guestSessions = new();

    private void InitializeGuestAccess()
    {
        _guests = new GuestAccessService(_config);
        _hub.Relay.Configure(_config.Current.RelayUrl, _config.Current.RelaySecret);

        _hub.Relay.ConnectionChanged += connected => Dispatcher.Invoke(async () =>
        {
            if (!connected) _guestSessions.Clear(); // the relay replays every open phone on reconnect
            RefreshGuestState();
            await BroadcastStateAsync();
        });
        _hub.Relay.GuestOpened += (sid, token) => Dispatcher.Invoke(() => _ = OnGuestOpenedAsync(sid, token));
        _hub.Relay.GuestMessage += (sid, msg) => Dispatcher.Invoke(() => _ = HandleGuestMessageAsync(sid, msg));
        _hub.Relay.GuestClosed += sid => Dispatcher.Invoke(async () =>
        {
            if (!_guestSessions.Remove(sid)) return;
            RefreshGuestState();
            await BroadcastStateAsync();
        });

        RefreshGuestState();
    }

    private void RefreshGuestState()
    {
        var onlineIds = _guestSessions.Values.Select(s => s.DeviceId).ToHashSet();
        _state.Guests = new GuestAccessState
        {
            Enabled = _guests.Enabled,
            RelayConfigured = _hub.Relay.IsConfigured,
            RelayConnected = _hub.Relay.IsConnected,
            PublicUrl = _guests.PublicUrl,
            PairingUrl = _guests.PairingUrl,
            OnlineCount = onlineIds.Count,
            Devices = _guests.Devices
                .OrderByDescending(d => onlineIds.Contains(d.Id))
                .ThenByDescending(d => d.LastSeenUtc)
                .Select(d => new GuestDeviceInfo
                {
                    Id = d.Id,
                    Name = d.Name,
                    CreatedUtc = new DateTimeOffset(DateTime.SpecifyKind(d.CreatedUtc, DateTimeKind.Utc)).ToUnixTimeMilliseconds(),
                    LastSeenUtc = new DateTimeOffset(DateTime.SpecifyKind(d.LastSeenUtc, DateTimeKind.Utc)).ToUnixTimeMilliseconds(),
                    Online = onlineIds.Contains(d.Id)
                })
                .ToList()
        };
    }

    // ------------------------------------------------------------------------------------------
    // Admission
    // ------------------------------------------------------------------------------------------

    private async Task OnGuestOpenedAsync(string sid, string token)
    {
        _guestSessions.Remove(sid);
        if (string.IsNullOrEmpty(token)) return; // new phone: waits on the page for the QR pairing
        if (!_guests.Enabled)
        {
            await _hub.Relay.SendToGuestAsync(sid, "guest.error", new { code = "disabled" });
            return;
        }

        var device = _guests.Authenticate(token);
        if (device == null)
        {
            await _hub.Relay.SendToGuestAsync(sid, "guest.error", new { code = "revoked" });
            return;
        }
        await AdmitGuestAsync(sid, device);
    }

    private async Task AdmitGuestAsync(string sid, GuestDevice device)
    {
        _guestSessions[sid] = new GuestSession { Sid = sid, DeviceId = device.Id, Name = device.Name };
        await _hub.Relay.AuthorizeGuestAsync(sid, device.Id);
        await _hub.Relay.SendToGuestAsync(sid, "guest.welcome", new { deviceId = device.Id, name = device.Name });
        await _hub.Relay.SendToGuestAsync(sid, "state.snapshot", GuestStateView.Build(_state));
        RefreshGuestState();
        await BroadcastStateAsync();
    }

    // ------------------------------------------------------------------------------------------
    // Guest commands (whitelist)
    // ------------------------------------------------------------------------------------------

    private async Task HandleGuestMessageAsync(string sid, ProtocolMessage msg)
    {
        var p = msg.Payload;

        if (msg.Type == "guest.pair")
        {
            if (!_guests.Enabled)
            {
                await _hub.Relay.SendToGuestAsync(sid, "guest.error", new { code = "disabled" });
                return;
            }
            var paired = _guests.TryPair(GetString(p, "code"), GetString(p, "name"));
            if (paired == null)
            {
                await _hub.Relay.SendToGuestAsync(sid, "guest.error", new { code = "bad_code" });
                return;
            }
            var (device, token) = paired.Value;
            await _hub.Relay.SendToGuestAsync(sid, "guest.paired", new { token, deviceId = device.Id, name = device.Name });
            ShowToast($"{device.Name} conectou o celular ao Cardroid");
            await AdmitGuestAsync(sid, device);
            return;
        }

        if (!_guestSessions.TryGetValue(sid, out var session) || !_guests.IsValidDevice(session.DeviceId))
        {
            _guestSessions.Remove(sid);
            await _hub.Relay.SendToGuestAsync(sid, "guest.error", new { code = "unauthorized" });
            return;
        }

        switch (msg.Type)
        {
            case "state.request":
                await _hub.Relay.SendToGuestAsync(sid, "state.snapshot", GuestStateView.Build(_state));
                break;

            case "ping":
                await _hub.Relay.SendToGuestAsync(sid, "pong", new { ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() });
                break;

            case "youtube.search":
                await HandleGuestSearchAsync(session, p);
                break;

            case "queue.add":
                await HandleGuestQueueAddAsync(session, p);
                break;

            case "queue.remove":
                await HandleGuestQueueRemoveAsync(session, p);
                break;

            case "guest.leave":
                // The passenger removed this phone themselves ("Sair deste carro")
                _guests.Revoke(session.DeviceId);
                foreach (var other in _guestSessions.Where(kv => kv.Value.DeviceId == session.DeviceId).Select(kv => kv.Key).ToList())
                    _guestSessions.Remove(other);
                await _hub.Relay.KickAsync(session.DeviceId, all: false, "left");
                RefreshGuestState();
                await BroadcastStateAsync();
                break;
        }
    }

    private async Task HandleGuestSearchAsync(GuestSession session, JsonElement? p)
    {
        var reqId = ClipText(GetString(p, "requestId"), 40);
        var source = NormalizeChannel(GetString(p, "source", "ytmusic"));
        var query = ClipText(GetString(p, "query").Trim(), 120);
        if (query.Length == 0) return;

        if (DateTime.UtcNow - session.LastSearchUtc < GuestSearchInterval)
        {
            await _hub.Relay.SendToGuestAsync(session.Sid, "search.results",
                new { requestId = reqId, source, query, items = Array.Empty<object>(), error = "slow_down" });
            return;
        }
        session.LastSearchUtc = DateTime.UtcNow;

        var items = await _youtube.SearchAsync(query, source);
        // Results go back to this phone only (other phones and the MI 8 Lite keep their own lists)
        await _hub.Relay.SendToGuestAsync(session.Sid, "search.results", new { requestId = reqId, source, query, items });
    }

    private async Task HandleGuestQueueAddAsync(GuestSession session, JsonElement? p)
    {
        if (p == null || !p.Value.TryGetProperty("item", out var itemEl) || itemEl.ValueKind != JsonValueKind.Object) return;
        JsonElement? item = itemEl;

        var videoId = GetString(item, "videoId");
        if (!VideoIdRegex.IsMatch(videoId)) return;

        var channel = NormalizeChannel(GetString(p, "channel", GetString(item, "source", "ytmusic")));
        var q = GetChannelQueue(channel);
        int cur = GetChannelIndex(channel);
        var pending = q.Skip(Math.Max(cur + 1, 0)).ToList();

        string? notice = null;
        if (q.Count >= MaxQueueLength) notice = "queue_full";
        else if (pending.Any(x => x.VideoId == videoId)) notice = "already_queued";
        else if (pending.Count(x => x.AddedById == session.DeviceId) >= MaxPendingPerGuest) notice = "guest_limit";
        if (notice != null)
        {
            await _hub.Relay.SendToGuestAsync(session.Sid, "guest.notice", new { code = notice, videoId });
            return;
        }

        var queued = new QueueItem
        {
            Id = Guid.NewGuid().ToString("N")[..10],
            VideoId = videoId,
            Title = ClipText(GetString(item, "title"), 160),
            Artist = ClipText(GetString(item, "artist"), 120),
            Duration = ClipText(GetString(item, "duration"), 12),
            Source = channel,
            ThumbKey = YouTubeService.MakeThumbKey(videoId),
            // Never let a phone make the car fetch arbitrary URLs: thumbnails come from YouTube's CDN only
            ThumbUrl = SafeYouTubeThumb(GetString(item, "thumbUrl"), videoId),
            AddedBy = session.Name,
            AddedById = session.DeviceId
        };
        if (string.IsNullOrWhiteSpace(queued.Title)) queued.Title = "Sem título";
        _youtube.RegisterThumbUrl(queued.ThumbKey, queued.ThumbUrl!);

        // A guest may start the music only when nothing else is going on (no movie, game or other channel)
        bool carBusy =
            _state.Mode is "netflix" or "prime" or "disney" or "games" or "game_running" or "settings" ||
            (_state.NowPlaying.IsPlaying && !string.Equals(_state.NowPlaying.Source, channel, StringComparison.OrdinalIgnoreCase));

        await EnqueueAsync(channel, queued, playNow: false, allowAutoStart: !carBusy,
            toastText: $"{session.Name} adicionou: {queued.Title}");
        await _hub.Relay.SendToGuestAsync(session.Sid, "guest.notice", new { code = "added", videoId, channel });
    }

    private async Task HandleGuestQueueRemoveAsync(GuestSession session, JsonElement? p)
    {
        var channel = NormalizeChannel(GetString(p, "channel"));
        var id = GetString(p, "id");
        var q = GetChannelQueue(channel);
        int idx = q.FindIndex(x => x.Id == id);
        if (idx < 0 || q[idx].AddedById != session.DeviceId) return; // only their own songs
        if (idx == GetChannelIndex(channel)) return;                  // and never the one playing now
        await HandleQueueRemoveAsync(channel, id);
    }

    // ------------------------------------------------------------------------------------------
    // Management from the MI 8 Lite (trusted transports only)
    // ------------------------------------------------------------------------------------------

    private async Task HandleGuestAdminCommandAsync(string type, JsonElement? p)
    {
        switch (type)
        {
            case "guests.setEnabled":
            {
                bool enabled = GetBool(p, "enabled", true);
                _guests.SetEnabled(enabled);
                if (!enabled)
                {
                    _guestSessions.Clear();
                    await _hub.Relay.KickAsync(null, all: true, "disabled");
                }
                ShowToast(enabled ? "Celulares dos passageiros liberados" : "Acesso dos passageiros desligado");
                break;
            }
            case "guests.rotateCode":
                _guests.RotatePairingCode();
                ShowToast("Novo QR code gerado — quem já entrou continua conectado");
                break;

            case "guests.revoke":
            {
                var deviceId = GetString(p, "deviceId");
                var name = _guests.Devices.FirstOrDefault(d => d.Id == deviceId)?.Name;
                if (!_guests.Revoke(deviceId)) return;
                foreach (var sid in _guestSessions.Where(kv => kv.Value.DeviceId == deviceId).Select(kv => kv.Key).ToList())
                    _guestSessions.Remove(sid);
                await _hub.Relay.KickAsync(deviceId, all: false, "revoked");
                ShowToast($"{name ?? "Celular"} removido do Cardroid");
                break;
            }
            case "guests.revokeAll":
                _guests.RevokeAll();
                _guestSessions.Clear();
                await _hub.Relay.KickAsync(null, all: true, "revoked");
                ShowToast("Todos os celulares foram removidos");
                break;
        }

        RefreshGuestState();
        await BroadcastStateAsync();
    }

    // ------------------------------------------------------------------------------------------

    private static string ClipText(string? s, int max)
    {
        s = (s ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (s.Length <= max) return s;
        int cut = max;
        if (char.IsHighSurrogate(s[cut - 1])) cut--;
        return s[..cut];
    }

    private static string SafeYouTubeThumb(string? url, string videoId)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps &&
            (u.Host == "i.ytimg.com" || u.Host.EndsWith(".ytimg.com", StringComparison.OrdinalIgnoreCase) ||
             u.Host.EndsWith(".googleusercontent.com", StringComparison.OrdinalIgnoreCase) ||
             u.Host.EndsWith(".ggpht.com", StringComparison.OrdinalIgnoreCase)))
        {
            return u.ToString();
        }
        return $"https://i.ytimg.com/vi/{videoId}/mqdefault.jpg";
    }
}
