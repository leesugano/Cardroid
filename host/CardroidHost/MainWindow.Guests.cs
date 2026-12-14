using System.Text.Json;
using System.Text.RegularExpressions;
using CardroidHost.Protocol;
using CardroidHost.Services;

namespace CardroidHost;

/// <summary>
/// Phones on cardroid.leesugano.space. They reach the car only through the relay and only through this
/// file. Passengers may search, add songs/videos to the queues and remove the items they added
/// themselves. Owner phones are full remotes (they replace the MI 8 Lite): their commands go to the same
/// handler as Bluetooth, minus the few that only make sense on the CHUWI itself (OtaBlockedForOwners).
/// </summary>
public partial class MainWindow
{
    private const int MaxPendingPerGuest = 15;
    private const int MaxQueueLength = 300;
    private static readonly TimeSpan GuestSearchInterval = TimeSpan.FromSeconds(1);
    private static readonly Regex VideoIdRegex = new("^[A-Za-z0-9_-]{11}$", RegexOptions.Compiled);

    // Changing where updates come from, or pushing local files, stays a local (CHUWI / Bluetooth) action:
    // a stolen phone cookie must never be able to point the car at someone else's update server.
    private static readonly HashSet<string> OtaBlockedForOwners = ["ota.setRepo", "ota.pushLocalUi", "ota.hello", "ota.transfer.ack"];

    private sealed class GuestSession
    {
        public required string Sid { get; init; }
        public required string DeviceId { get; init; }
        public required string Name { get; init; }
        public bool IsOwner { get; init; }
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
        _hub.Relay.OwnersOnline = _guestSessions.Values.Count(s => s.IsOwner);
        _state.Guests = new GuestAccessState
        {
            Enabled = _guests.Enabled,
            RelayConfigured = _hub.Relay.IsConfigured,
            RelayConnected = _hub.Relay.IsConnected,
            PublicUrl = _guests.PublicUrl,
            PairingUrl = _guests.PairingUrl,
            OwnerSetupUrl = _guests.OwnerSetupUrl,
            OnlineCount = onlineIds.Count,
            Devices = _guests.Devices
                .OrderByDescending(d => d.IsOwner)
                .ThenByDescending(d => onlineIds.Contains(d.Id))
                .ThenByDescending(d => d.LastSeenUtc)
                .Select(d => new GuestDeviceInfo
                {
                    Id = d.Id,
                    Name = d.Name,
                    CreatedUtc = new DateTimeOffset(DateTime.SpecifyKind(d.CreatedUtc, DateTimeKind.Utc)).ToUnixTimeMilliseconds(),
                    LastSeenUtc = new DateTimeOffset(DateTime.SpecifyKind(d.LastSeenUtc, DateTimeKind.Utc)).ToUnixTimeMilliseconds(),
                    Online = onlineIds.Contains(d.Id),
                    IsOwner = d.IsOwner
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

        var device = _guests.Authenticate(token);
        if (device == null)
        {
            await _hub.Relay.SendToGuestAsync(sid, "guest.error", new { code = "revoked" });
            return;
        }
        if (!device.IsOwner && !_guests.Enabled) // turning passengers off never locks the owner out
        {
            await _hub.Relay.SendToGuestAsync(sid, "guest.error", new { code = "disabled" });
            return;
        }
        await AdmitGuestAsync(sid, device);
    }

    private async Task AdmitGuestAsync(string sid, GuestDevice device)
    {
        _guestSessions[sid] = new GuestSession { Sid = sid, DeviceId = device.Id, Name = device.Name, IsOwner = device.IsOwner };
        await _hub.Relay.AuthorizeGuestAsync(sid, device.Id, device.IsOwner);
        await _hub.Relay.SendToGuestAsync(sid, "guest.welcome",
            new { deviceId = device.Id, name = device.Name, role = device.IsOwner ? "owner" : "guest" });
        RefreshGuestState();
        if (device.IsOwner) await _hub.Relay.SendToGuestAsync(sid, "state.snapshot", _state);
        else await _hub.Relay.SendToGuestAsync(sid, "state.snapshot", GuestStateView.Build(_state));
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
            var outcome = _guests.TryPair(GetString(p, "code"), GetString(p, "name"), _guests.Enabled, out var device, out var token);
            if (outcome != PairOutcome.Ok || device == null)
            {
                await _hub.Relay.SendToGuestAsync(sid, "guest.error",
                    new { code = outcome == PairOutcome.GuestsDisabled ? "disabled" : "bad_code" });
                return;
            }
            await _hub.Relay.SendToGuestAsync(sid, "guest.paired",
                new { token, deviceId = device.Id, name = device.Name, role = device.IsOwner ? "owner" : "guest" });
            ShowToast(device.IsOwner
                ? $"{device.Name} agora controla o Cardroid pelo celular"
                : $"{device.Name} conectou o celular ao Cardroid");
            await AdmitGuestAsync(sid, device);
            return;
        }

        if (!_guestSessions.TryGetValue(sid, out var session) || !_guests.IsValidDevice(session.DeviceId))
        {
            _guestSessions.Remove(sid);
            await _hub.Relay.SendToGuestAsync(sid, "guest.error", new { code = "unauthorized" });
            return;
        }

        if (msg.Type == "guest.leave")
        {
            // The phone removed itself ("Sair deste carro")
            await RemoveDeviceAsync(session.DeviceId, "left");
            return;
        }

        if (session.IsOwner && _guests.IsOwnerDevice(session.DeviceId))
        {
            await HandleOwnerMessageAsync(session, msg);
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
        }
    }

    /// <summary>Owner phone = the MI 8 Lite over the internet: same command handler, same broadcasts.</summary>
    private async Task HandleOwnerMessageAsync(GuestSession session, ProtocolMessage msg)
    {
        if (msg.Type.StartsWith("guest.", StringComparison.Ordinal) || OtaBlockedForOwners.Contains(msg.Type)) return;

        if (msg.Type == "state.request")
        {
            // Answer this phone directly: the owner broadcast skips snapshots that did not change
            await _hub.Relay.SendToGuestAsync(session.Sid, "state.snapshot", _state);
            return;
        }
        await HandleCommandAsync(msg);
    }

    private async Task RemoveDeviceAsync(string deviceId, string reasonCode)
    {
        _guests.Revoke(deviceId);
        foreach (var sid in _guestSessions.Where(kv => kv.Value.DeviceId == deviceId).Select(kv => kv.Key).ToList())
            _guestSessions.Remove(sid);
        await _hub.Relay.KickAsync(deviceId, all: false, reasonCode);
        RefreshGuestState();
        await BroadcastStateAsync();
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
    // Management from trusted controls only (owner phones, MI 8 Lite, local WebSocket)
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
                    RemovePassengerSessions();
                    await _hub.Relay.KickAsync(null, all: true, "disabled", keepOwners: true);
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
                _guests.RevokeAllGuests();
                RemovePassengerSessions();
                await _hub.Relay.KickAsync(null, all: true, "revoked", keepOwners: true);
                ShowToast("Todos os passageiros foram removidos");
                break;

            case "guests.setOwner":
            {
                var deviceId = GetString(p, "deviceId");
                bool owner = GetBool(p, "owner", false);
                var result = _guests.SetOwner(deviceId, owner);
                if (result == "last_owner")
                {
                    ShowToast("O carro precisa de pelo menos um celular dono");
                    break;
                }
                var device = _guests.Devices.FirstOrDefault(d => d.Id == deviceId);
                if (result != "ok" || device == null) return;

                // Phones that are open right now switch role immediately (the page reloads as remote or guest)
                foreach (var s in _guestSessions.Values.Where(s => s.DeviceId == deviceId).ToList())
                {
                    if (!owner && !_guests.Enabled)
                    {
                        _guestSessions.Remove(s.Sid);
                        await _hub.Relay.KickAsync(deviceId, all: false, "disabled");
                    }
                    else
                    {
                        await AdmitGuestAsync(s.Sid, device);
                    }
                }
                ShowToast(owner ? $"{device.Name} agora é dono do Cardroid" : $"{device.Name} voltou a ser passageiro");
                break;
            }
        }

        RefreshGuestState();
        await BroadcastStateAsync();
    }

    private void RemovePassengerSessions()
    {
        foreach (var sid in _guestSessions.Where(kv => !kv.Value.IsOwner).Select(kv => kv.Key).ToList())
            _guestSessions.Remove(sid);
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
