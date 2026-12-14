using CardroidHost.Protocol;

namespace CardroidHost.Transport;

public sealed class TransportHub : IDisposable
{
    public BluetoothRfcommServer Bluetooth { get; } = new();
    public WebSocketBridgeServer WebSocket { get; } = new();

    /// <summary>
    /// Passengers' phones via cardroid.leesugano.space. Deliberately NOT wired into CommandReceived:
    /// guest traffic arrives through its own events and only reaches the car's guest whitelist.
    /// </summary>
    public CloudRelayClient Relay { get; } = new();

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
        Relay.Start();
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

        // Phones only get the guest view of the state (never OTA chunks, thumbnails, games or pairing info)
        var relayTask = type == "state.snapshot" && payload is CardroidState state
            ? Relay.BroadcastGuestStateAsync(state)
            : Task.CompletedTask;

        LocalUiOutbound?.Invoke(line);
        await Task.WhenAll(
            Bluetooth.SendLineAsync(line),
            WebSocket.BroadcastAsync(line),
            relayTask
        );
    }

    public void Dispose()
    {
        Bluetooth.Dispose();
        WebSocket.Dispose();
        Relay.Dispose();
    }
}
