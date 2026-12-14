using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using CardroidHost.Protocol;

namespace CardroidHost.Transport;

/// <summary>
/// Outbound WebSocket from the car to the Cardroid relay (wss://cardroid.leesugano.space/host).
/// The CHUWI is on mobile internet / CGNAT, so passengers' phones can never reach it directly: the car
/// dials out, authenticates with a shared secret, and the relay forwards guest traffic both ways.
/// Owner phones are full remotes: they receive everything the car broadcasts (see BroadcastToOwnersAsync).
/// Reconnects forever with backoff; a watchdog drops links that die silently (tunnels, dead hotspots).
/// </summary>
public sealed class CloudRelayClient : IDisposable
{
    private static readonly TimeSpan SilenceTimeout = TimeSpan.FromSeconds(75); // relay pings every 25s
    private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan GuestStateRefresh = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan OwnerStateRefresh = TimeSpan.FromSeconds(15);

    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private ClientWebSocket? _ws;
    private Uri? _url;
    private string _secret = "";
    private bool _started;
    private DateTime _lastReceiveUtc = DateTime.UtcNow;

    private string _lastGuestStateKey = "";
    private DateTime _lastGuestStateUtc = DateTime.MinValue;
    private string _lastOwnerStateKey = "";
    private DateTime _lastOwnerStateUtc = DateTime.MinValue;

    /// <summary>Owner phones currently admitted (kept up to date by the car); nothing is sent to owners while 0.</summary>
    public int OwnersOnline { get; set; }

    public bool IsConfigured => _url != null && _secret.Length >= 24;
    public bool IsConnected => _ws?.State == WebSocketState.Open;

    public event Action<bool>? ConnectionChanged;
    /// <summary>A phone opened the guest page (token is empty until it has paired once).</summary>
    public event Action<string, string>? GuestOpened;
    public event Action<string, ProtocolMessage>? GuestMessage;
    public event Action<string>? GuestClosed;

    public void Configure(string? url, string? secret)
    {
        _secret = (secret ?? "").Trim();
        _url = Uri.TryCreate((url ?? "").Trim(), UriKind.Absolute, out var u) && (u.Scheme == "wss" || u.Scheme == "ws")
            ? u
            : null;
    }

    public void Start()
    {
        if (_started || !IsConfigured) return;
        _started = true;
        _ = RunAsync(_cts.Token);
    }

    private async Task RunAsync(CancellationToken ct)
    {
        var delay = TimeSpan.FromSeconds(2);
        while (!ct.IsCancellationRequested)
        {
            bool wasConnected = false;
            using var ws = new ClientWebSocket();
            ws.Options.SetRequestHeader("Authorization", "Bearer " + _secret);
            ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
            try
            {
                using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    connectCts.CancelAfter(TimeSpan.FromSeconds(15));
                    await ws.ConnectAsync(_url!, connectCts.Token);
                }

                _ws = ws;
                wasConnected = true;
                _lastReceiveUtc = DateTime.UtcNow;
                _lastGuestStateKey = "";
                _lastOwnerStateKey = "";
                delay = TimeSpan.FromSeconds(2);
                ConnectionChanged?.Invoke(true);

                using var linkCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var watchdog = WatchdogAsync(ws, linkCts.Token);
                await ReceiveLoopAsync(ws, ct);
                linkCts.Cancel();
                try { await watchdog; } catch { }
            }
            catch when (ct.IsCancellationRequested)
            {
                break;
            }
            catch
            {
                // Offline, DNS failure, relay restarting or bad secret (401): retry with backoff
            }
            finally
            {
                if (ReferenceEquals(_ws, ws)) _ws = null;
                if (wasConnected) ConnectionChanged?.Invoke(false);
            }

            try { await Task.Delay(delay, ct); }
            catch { break; }
            delay = TimeSpan.FromSeconds(Math.Min(30, delay.TotalSeconds * 2));
        }
    }

    private async Task WatchdogAsync(ClientWebSocket ws, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && ws.State == WebSocketState.Open)
        {
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
            if (DateTime.UtcNow - _lastReceiveUtc > SilenceTimeout)
            {
                ws.Abort(); // unblocks ReceiveAsync → reconnect loop
                return;
            }
        }
    }

    private async Task ReceiveLoopAsync(ClientWebSocket ws, CancellationToken ct)
    {
        var buffer = new byte[32 * 1024];
        while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
        {
            using var ms = new MemoryStream();
            WebSocketReceiveResult result;
            do
            {
                result = await ws.ReceiveAsync(buffer, ct);
                if (result.MessageType == WebSocketMessageType.Close) return;
                ms.Write(buffer, 0, result.Count);
                if (ms.Length > 256 * 1024) return; // relay never sends anything this big
            } while (!result.EndOfMessage);

            _lastReceiveUtc = DateTime.UtcNow;
            if (result.MessageType != WebSocketMessageType.Text) continue;
            try
            {
                HandleRelayMessage(Encoding.UTF8.GetString(ms.ToArray()));
            }
            catch
            {
                // Malformed relay message ignored safely
            }
        }
    }

    private void HandleRelayMessage(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (!root.TryGetProperty("type", out var typeEl) || typeEl.ValueKind != JsonValueKind.String) return;
        if (!root.TryGetProperty("payload", out var p) || p.ValueKind != JsonValueKind.Object) return;
        string Sid() => p.TryGetProperty("sid", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() ?? "" : "";

        switch (typeEl.GetString())
        {
            case "relay.guest.open":
            {
                var token = p.TryGetProperty("token", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() ?? "" : "";
                var sid = Sid();
                if (sid.Length > 0) GuestOpened?.Invoke(sid, token);
                break;
            }
            case "relay.guest.msg":
            {
                var sid = Sid();
                if (sid.Length == 0 || !p.TryGetProperty("msg", out var msgEl) || msgEl.ValueKind != JsonValueKind.Object) return;
                var msg = ProtocolJson.Deserialize<ProtocolMessage>(msgEl.GetRawText());
                if (msg != null && !string.IsNullOrWhiteSpace(msg.Type)) GuestMessage?.Invoke(sid, msg);
                break;
            }
            case "relay.guest.close":
            {
                var sid = Sid();
                if (sid.Length > 0) GuestClosed?.Invoke(sid);
                break;
            }
            // "relay.ping" only refreshes the watchdog
        }
    }

    // ------------------------------------------------------------------------------------------
    // Outbound (all payloads are serialized synchronously on the caller's thread, before any await)
    // ------------------------------------------------------------------------------------------

    public Task SendToGuestAsync(string sid, string type, object? payload) =>
        SendRawAsync(ProtocolJson.Serialize(new
        {
            type = "relay.to",
            payload = new { sid, msg = new OutboundMessage { Type = type, Payload = payload } }
        }));

    public Task AuthorizeGuestAsync(string sid, string deviceId, bool owner) =>
        SendRawAsync(ProtocolJson.Serialize(new
        {
            type = "relay.auth",
            payload = new { sid, deviceId, role = owner ? "owner" : "guest" }
        }));

    /// <summary>De-authorizes the matching phones on the relay and tells them why.</summary>
    public Task KickAsync(string? deviceId, bool all, string reasonCode, bool keepOwners = false) =>
        SendRawAsync(ProtocolJson.Serialize(new
        {
            type = "relay.kick",
            payload = new
            {
                deviceId,
                all,
                keepOwners,
                msg = new OutboundMessage { Type = "guest.error", Payload = new { code = reasonCode } }
            }
        }));

    /// <summary>
    /// Owner phones get everything the car broadcasts to its trusted remotes, except the OTA file transfer
    /// meant for the MI 8 Lite. Snapshots that only differ in playback position are thinned to one every
    /// 15s (the web remote interpolates the progress bar), so an idle song costs almost no mobile data.
    /// </summary>
    public Task BroadcastToOwnersAsync(string type, object? payload, string? id = null)
    {
        if (OwnersOnline <= 0 || !IsConnected) return Task.CompletedTask;
        if (type.StartsWith("ota.transfer", StringComparison.Ordinal)) return Task.CompletedTask;

        if (type == "state.snapshot" && payload is CardroidState state)
        {
            var key = StateKeyWithoutPosition(state);
            var now = DateTime.UtcNow;
            if (key == _lastOwnerStateKey && now - _lastOwnerStateUtc < OwnerStateRefresh) return Task.CompletedTask;
            _lastOwnerStateKey = key;
            _lastOwnerStateUtc = now;
        }

        return SendRawAsync(ProtocolJson.Serialize(new
        {
            type = "relay.broadcast",
            payload = new { to = "owners", msg = new OutboundMessage { Type = type, Id = id, Payload = payload } }
        }));
    }

    private static string StateKeyWithoutPosition(CardroidState state)
    {
        var np = state.NowPlaying;
        var pos = np.PositionSec;
        np.PositionSec = 0;
        try { return ProtocolJson.Serialize(state); }
        finally { np.PositionSec = pos; }
    }

    /// <summary>
    /// Fans the car's state out to every admitted phone. Snapshots that only differ in playback position
    /// are skipped (phones interpolate the progress bar), saving mobile data on both ends.
    /// </summary>
    public Task BroadcastGuestStateAsync(CardroidState state)
    {
        if (!IsConnected) return Task.CompletedTask;
        var key = ProtocolJson.Serialize(GuestStateView.Build(state, includePosition: false));
        var now = DateTime.UtcNow;
        if (key == _lastGuestStateKey && now - _lastGuestStateUtc < GuestStateRefresh) return Task.CompletedTask;
        _lastGuestStateKey = key;
        _lastGuestStateUtc = now;

        var line = ProtocolJson.Serialize(new
        {
            type = "relay.broadcast",
            payload = new { to = "guests", msg = new OutboundMessage { Type = "state.snapshot", Payload = GuestStateView.Build(state) } }
        });
        return SendRawAsync(line);
    }

    private async Task SendRawAsync(string json)
    {
        var ws = _ws;
        if (ws == null || ws.State != WebSocketState.Open) return;
        var bytes = Encoding.UTF8.GetBytes(json);

        await _sendLock.WaitAsync();
        try
        {
            if (ws.State != WebSocketState.Open) return;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
            timeout.CancelAfter(SendTimeout);
            await ws.SendAsync(bytes, WebSocketMessageType.Text, true, timeout.Token);
        }
        catch
        {
            try { ws.Abort(); } catch { } // stalled uplink: force a clean reconnect
        }
        finally
        {
            _sendLock.Release();
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _ws?.Abort(); } catch { }
        _cts.Dispose();
    }
}
