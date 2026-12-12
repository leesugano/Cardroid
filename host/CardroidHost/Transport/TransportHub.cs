using CardroidHost.Protocol;

namespace CardroidHost.Transport;

public sealed class TransportHub : IDisposable
{
    public BluetoothRfcommServer Bluetooth { get; } = new();
    public WebSocketBridgeServer WebSocket { get; } = new();

    public event Action<ProtocolMessage>? CommandReceived;
    public event Action<string>? LocalUiOutbound;
    public event Action? ConnectionStateChanged;

    public async Task StartAsync()
    {
        Bluetooth.MessageReceived += OnRawMessage;
        Bluetooth.ClientConnectionChanged += (_, _) => ConnectionStateChanged?.Invoke();

        WebSocket.MessageReceived += OnRawMessage;
        WebSocket.ClientsChanged += _ => ConnectionStateChanged?.Invoke();

        WebSocket.Start();
        await Bluetooth.StartAsync();
        ConnectionStateChanged?.Invoke();
    }

    public void HandleLocalUiMessage(string json) => OnRawMessage(json);

    private void OnRawMessage(string json)
    {
        try
        {
            var msg = ProtocolJson.Deserialize<ProtocolMessage>(json);
            if (msg != null && !string.IsNullOrWhiteSpace(msg.Type))
            {
                CommandReceived?.Invoke(msg);
            }
        }
        catch
        {
            // Malformed line ignored safely
        }
    }

    public async Task BroadcastAsync(string type, object? payload, string? id = null)
    {
        var line = ProtocolJson.Serialize(new OutboundMessage
        {
            Type = type,
            Id = id,
            Payload = payload
        });

        LocalUiOutbound?.Invoke(line);
        await Task.WhenAll(
            Bluetooth.SendLineAsync(line),
            WebSocket.BroadcastAsync(line)
        );
    }

    public void Dispose()
    {
        Bluetooth.Dispose();
        WebSocket.Dispose();
    }
}
