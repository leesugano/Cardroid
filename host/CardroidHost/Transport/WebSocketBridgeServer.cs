using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.WebSockets;
using System.Text;

namespace CardroidHost.Transport;

/// <summary>
/// Lightweight WebSocket server on port 48291 (/ws) for USB 'adb reverse' live testing and optional LAN fallback.
/// Uses the exact same NDJSON protocol as BluetoothRfcommServer.
/// </summary>
public sealed class WebSocketBridgeServer : IDisposable
{
    public const int DefaultPort = 48291;
    private readonly HttpListener _listener = new();
    private readonly ConcurrentDictionary<string, WebSocket> _clients = new();
    private readonly CancellationTokenSource _cts = new();

    public int ClientsCount => _clients.Count;
    public event Action<string>? MessageReceived;
    public event Action<int>? ClientsChanged;

    public void Start(int port = DefaultPort)
    {
        try
        {
            _listener.Prefixes.Add($"http://127.0.0.1:{port}/ws/");
            _listener.Start();
            _ = AcceptLoopAsync(_cts.Token);
        }
        catch
        {
            // Port busy
        }
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener.IsListening)
        {
            try
            {
                var ctx = await _listener.GetContextAsync();
                if (!ctx.Request.IsWebSocketRequest)
                {
                    ctx.Response.StatusCode = 200;
                    var bytes = Encoding.UTF8.GetBytes("CardroidHost WS Bridge OK");
                    await ctx.Response.OutputStream.WriteAsync(bytes, ct);
                    ctx.Response.Close();
                    continue;
                }

                var wsCtx = await ctx.AcceptWebSocketAsync(null);
                var id = Guid.NewGuid().ToString("N");
                _clients[id] = wsCtx.WebSocket;
                ClientsChanged?.Invoke(_clients.Count);
                _ = ReceiveLoopAsync(id, wsCtx.WebSocket, ct);
            }
            catch when (ct.IsCancellationRequested)
            {
                break;
            }
            catch
            {
                await Task.Delay(300, ct);
            }
        }
    }

    private async Task ReceiveLoopAsync(string id, WebSocket ws, CancellationToken ct)
    {
        var buffer = new byte[16 * 1024];
        try
        {
            while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                using var ms = new MemoryStream();
                WebSocketReceiveResult result;
                do
                {
                    result = await ws.ReceiveAsync(buffer, ct);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", ct);
                        return;
                    }
                    ms.Write(buffer, 0, result.Count);
                } while (!result.EndOfMessage);

                var text = Encoding.UTF8.GetString(ms.ToArray());
                foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                {
                    var trimmed = line.Trim();
                    if (!string.IsNullOrEmpty(trimmed))
                        MessageReceived?.Invoke(trimmed);
                }
            }
        }
        catch
        {
            // Client disconnected
        }
        finally
        {
            _clients.TryRemove(id, out _);
            try { ws.Dispose(); } catch { }
            ClientsChanged?.Invoke(_clients.Count);
        }
    }

    public async Task BroadcastAsync(string jsonLine)
    {
        if (_clients.IsEmpty) return;
        var bytes = Encoding.UTF8.GetBytes(jsonLine);
        var seg = new ArraySegment<byte>(bytes);

        foreach (var kv in _clients.ToArray())
        {
            if (kv.Value.State != WebSocketState.Open) continue;
            try
            {
                await kv.Value.SendAsync(seg, WebSocketMessageType.Text, true, _cts.Token);
            }
            catch
            {
                _clients.TryRemove(kv.Key, out _);
            }
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        foreach (var kv in _clients.ToArray())
        {
            try { kv.Value.Dispose(); } catch { }
        }
        _clients.Clear();
        try { _listener.Stop(); _listener.Close(); } catch { }
        _cts.Dispose();
    }
}
