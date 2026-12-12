using System.IO;
using System.Text;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Rfcomm;
using Windows.Networking.Sockets;
using Windows.Storage.Streams;

namespace CardroidHost.Transport;

/// <summary>
/// Native Windows WinRT Bluetooth Classic RFCOMM (SPP) server.
/// Allows the MI 8 Lite Android app to connect 100% via Bluetooth with zero Wi-Fi required.
/// Gracefully disables itself on PCs without a Bluetooth adapter (e.g. dev desktop).
/// </summary>
public sealed class BluetoothRfcommServer : IDisposable
{
    public static readonly Guid ServiceUuid = Guid.Parse("e7c4a1b0-5d9f-4c8e-9a21-6b8d7f3e2c10");
    private const uint SdpServiceNameAttributeId = 0x100;
    private const byte SdpServiceNameAttributeType = (4 << 3) | 5;
    private const string SdpServiceName = "CardroidHost";

    private RfcommServiceProvider? _provider;
    private StreamSocketListener? _listener;
    private StreamSocket? _clientSocket;
    private StreamWriter? _writer;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private CancellationTokenSource? _cts;

    public bool IsAdvertising { get; private set; }
    public bool IsClientConnected => _clientSocket != null;
    public string? ConnectedPeerName { get; private set; }

    public event Action<string>? MessageReceived;
    public event Action<bool, string?>? ClientConnectionChanged;

    public async Task StartAsync()
    {
        try
        {
            var adapter = await BluetoothAdapter.GetDefaultAsync();
            if (adapter == null || !adapter.IsClassicSupported)
            {
                IsAdvertising = false;
                return;
            }

            _cts = new CancellationTokenSource();
            _provider = await RfcommServiceProvider.CreateAsync(RfcommServiceId.FromUuid(ServiceUuid));
            _listener = new StreamSocketListener();
            _listener.ConnectionReceived += OnConnectionReceived;

            await _listener.BindServiceNameAsync(
                _provider.ServiceId.AsString(),
                SocketProtectionLevel.BluetoothEncryptionAllowNullAuthentication);

            InitializeServiceSdpAttributes(_provider);
            _provider.StartAdvertising(_listener, radioDiscoverable: true);
            IsAdvertising = true;
        }
        catch
        {
            // No Bluetooth radio or disabled on this machine — WebSocket/USB mode stays active.
            IsAdvertising = false;
        }
    }

    private static void InitializeServiceSdpAttributes(RfcommServiceProvider provider)
    {
        var sdpWriter = new DataWriter();
        sdpWriter.WriteByte(SdpServiceNameAttributeType);
        sdpWriter.WriteByte((byte)SdpServiceName.Length);
        sdpWriter.UnicodeEncoding = Windows.Storage.Streams.UnicodeEncoding.Utf8;
        sdpWriter.WriteString(SdpServiceName);
        provider.SdpRawAttributes.Add(SdpServiceNameAttributeId, sdpWriter.DetachBuffer());
    }

    private void OnConnectionReceived(StreamSocketListener sender, StreamSocketListenerConnectionReceivedEventArgs args)
    {
        _ = HandleClientAsync(args.Socket);
    }

    private async Task HandleClientAsync(StreamSocket socket)
    {
        CloseClient();

        _clientSocket = socket;
        string peerName = "MI 8 Lite";
        try
        {
            var btDev = await BluetoothDevice.FromHostNameAsync(socket.Information.RemoteHostName);
            if (!string.IsNullOrWhiteSpace(btDev?.Name))
                peerName = btDev.Name;
        }
        catch { /* fallback name */ }

        ConnectedPeerName = peerName;
        var outStream = socket.OutputStream.AsStreamForWrite();
        _writer = new StreamWriter(outStream, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };

        ClientConnectionChanged?.Invoke(true, peerName);

        try
        {
            using var inStream = socket.InputStream.AsStreamForRead();
            using var reader = new StreamReader(inStream, Encoding.UTF8);
            while (_cts != null && !_cts.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync();
                if (line == null) break;
                if (!string.IsNullOrWhiteSpace(line))
                {
                    MessageReceived?.Invoke(line);
                }
            }
        }
        catch
        {
            // Remote disconnected
        }
        finally
        {
            CloseClient();
            ClientConnectionChanged?.Invoke(false, null);
        }
    }

    public async Task SendLineAsync(string jsonLine)
    {
        if (_writer == null) return;
        await _writeLock.WaitAsync();
        try
        {
            if (_writer != null)
            {
                await _writer.WriteLineAsync(jsonLine);
            }
        }
        catch
        {
            CloseClient();
            ClientConnectionChanged?.Invoke(false, null);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private void CloseClient()
    {
        try { _writer?.Dispose(); } catch { }
        try { _clientSocket?.Dispose(); } catch { }
        _writer = null;
        _clientSocket = null;
        ConnectedPeerName = null;
    }

    public void Dispose()
    {
        _cts?.Cancel();
        CloseClient();
        try { _provider?.StopAdvertising(); } catch { }
        try { _listener?.Dispose(); } catch { }
        _writeLock.Dispose();
    }
}
