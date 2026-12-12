import {
  ConnectionStatus,
  PairedBluetoothDevice,
  ProtocolMessage,
} from './types';

declare global {
  interface Window {
    // Injected by Android Kotlin WebBridge
    CardroidNative?: {
      sendMessage(json: string): void;
      getConnectionStatus(): string;
      getPairedBluetoothDevices(): string;
      connectBluetooth(address: string): void;
      connectUsbDev(url: string): void;
      disconnect(): void;
      haptic(kind: string): void;
      getCachedThumb(key: string): string;
      saveCachedThumb(key: string, dataUrl: string): void;
      exitKiosk(): void;
      isKioskActive(): boolean;
    };
    // Injected by Windows WebView2 (CardroidHost)
    chrome?: {
      webview?: {
        postMessage(msg: any): void;
        addEventListener(type: string, listener: (ev: { data: any }) => void): void;
        removeEventListener(type: string, listener: (ev: { data: any }) => void): void;
      };
    };
    // Callback invoked from Android native layer
    __cardroidOnMessage?: (json: string) => void;
    __cardroidOnStatus?: (json: string) => void;
  }
}

type MessageHandler = (msg: ProtocolMessage) => void;
type StatusHandler = (status: ConnectionStatus) => void;

class CardroidTransport {
  private msgHandlers = new Set<MessageHandler>();
  private statusHandlers = new Set<StatusHandler>();
  private thumbCache = new Map<string, string>();
  private pendingThumbs = new Set<string>();
  private ws: WebSocket | null = null;
  private wsUrl = 'ws://127.0.0.1:48291/ws';
  private reconnectTimer: number | null = null;
  private isTvHost = false;

  private currentStatus: ConnectionStatus = {
    connected: false,
    transport: 'disconnected',
    peerName: '',
    detail: 'Aguardando conexão...',
  };

  init(role: 'tv' | 'remote') {
    this.isTvHost = role === 'tv';

    // 1. Windows WebView2 Host Bridge (TV UI running inside CardroidHost)
    if (window.chrome?.webview) {
      window.chrome.webview.addEventListener('message', (ev) => {
        try {
          const data = typeof ev.data === 'string' ? JSON.parse(ev.data) : ev.data;
          this.dispatchMessage(data);
        } catch (err) {
          console.error('WebView2 parse error', err);
        }
      });
      this.updateStatus({
        connected: true,
        transport: 'webview2',
        peerName: 'Cardroid Host',
        detail: 'Conectado localmente',
      });
      this.send('state.request', {});
      return;
    }

    // 2. Android Native Bridge (MI 8 Lite APK — Bluetooth RFCOMM + USB WS)
    if (window.CardroidNative) {
      window.__cardroidOnMessage = (json: string) => {
        try {
          const msg = JSON.parse(json) as ProtocolMessage;
          this.dispatchMessage(msg);
        } catch (err) {
          console.error('Native message parse error', err);
        }
      };
      window.__cardroidOnStatus = (json: string) => {
        try {
          const status = JSON.parse(json) as ConnectionStatus;
          this.updateStatus(status);
        } catch (err) {
          console.error('Native status parse error', err);
        }
      };
      try {
        const initStatus = JSON.parse(window.CardroidNative.getConnectionStatus());
        this.updateStatus(initStatus);
      } catch {
        // ignore
      }
      return;
    }

    // 3. Browser Fallback (Dev mode over localhost WebSocket)
    this.connectBrowserWebSocket(this.wsUrl);
  }

  private connectBrowserWebSocket(url: string) {
    this.wsUrl = url;
    if (this.ws) {
      try { this.ws.close(); } catch { /* ignore */ }
    }
    try {
      const ws = new WebSocket(url);
      this.ws = ws;
      ws.onopen = () => {
        this.updateStatus({
          connected: true,
          transport: 'usb',
          peerName: 'Cardroid Host (WS)',
          detail: url,
        });
        this.send('state.request', {});
        this.send('games.list', {});
      };
      ws.onmessage = (ev) => {
        try {
          const msg = JSON.parse(String(ev.data)) as ProtocolMessage;
          this.dispatchMessage(msg);
        } catch {
          // ignore
        }
      };
      ws.onclose = () => {
        this.updateStatus({
          connected: false,
          transport: 'disconnected',
          peerName: '',
          detail: 'Reconectando ao Cardroid Host...',
        });
        if (this.reconnectTimer) window.clearTimeout(this.reconnectTimer);
        this.reconnectTimer = window.setTimeout(() => this.connectBrowserWebSocket(this.wsUrl), 2000);
      };
      ws.onerror = () => {
        // handled by onclose
      };
    } catch {
      // retry
    }
  }

  private dispatchMessage(msg: ProtocolMessage) {
    if (msg.type === 'thumb.data' && msg.payload?.key && msg.payload?.base64) {
      const mime = msg.payload.mime || 'image/jpeg';
      const dataUrl = `data:${mime};base64,${msg.payload.base64}`;
      this.thumbCache.set(msg.payload.key, dataUrl);
      this.pendingThumbs.delete(msg.payload.key);
      if (window.CardroidNative) {
        try {
          window.CardroidNative.saveCachedThumb(msg.payload.key, dataUrl);
        } catch { /* ignore */ }
      }
    }
    this.msgHandlers.forEach((h) => h(msg));
  }

  private updateStatus(status: ConnectionStatus) {
    this.currentStatus = status;
    this.statusHandlers.forEach((h) => h(status));
    if (status.connected) {
      this.send('state.request', {});
    }
  }

  onMessage(handler: MessageHandler): () => void {
    this.msgHandlers.add(handler);
    return () => this.msgHandlers.delete(handler);
  }

  onStatus(handler: StatusHandler): () => void {
    this.statusHandlers.add(handler);
    handler(this.currentStatus);
    return () => this.statusHandlers.delete(handler);
  }

  send(type: string, payload?: any, id?: string) {
    const msg: ProtocolMessage = { type, payload: payload ?? {} };
    if (id) msg.id = id;
    const json = JSON.stringify(msg);

    if (window.chrome?.webview) {
      window.chrome.webview.postMessage(json);
      return;
    }
    if (window.CardroidNative) {
      window.CardroidNative.sendMessage(json);
      return;
    }
    if (this.ws && this.ws.readyState === WebSocket.OPEN) {
      this.ws.send(json);
    }
  }

  haptic(kind: 'light' | 'medium' | 'heavy' | 'selection' = 'light') {
    if (window.CardroidNative) {
      try {
        window.CardroidNative.haptic(kind);
      } catch { /* ignore */ }
    } else if (navigator.vibrate) {
      navigator.vibrate(kind === 'heavy' ? 20 : kind === 'medium' ? 12 : 6);
    }
  }

  getCachedThumb(key: string): string | null {
    if (!key) return null;
    const mem = this.thumbCache.get(key);
    if (mem) return mem;
    if (window.CardroidNative) {
      try {
        const disk = window.CardroidNative.getCachedThumb(key);
        if (disk && disk.startsWith('data:')) {
          this.thumbCache.set(key, disk);
          return disk;
        }
      } catch { /* ignore */ }
    }
    return null;
  }

  requestThumb(key: string, url?: string) {
    if (!key || this.getCachedThumb(key) || this.pendingThumbs.has(key)) return;
    // On TV Host running inside WebView2 with internet, direct URL is fast; over BT remote, request proxied thumb
    if (this.isTvHost && url && url.startsWith('http')) {
      this.thumbCache.set(key, url);
      return;
    }
    this.pendingThumbs.add(key);
    this.send('thumb.request', { key, url: url || '' });
  }

  getPairedBluetoothDevices(): PairedBluetoothDevice[] {
    if (!window.CardroidNative) return [];
    try {
      return JSON.parse(window.CardroidNative.getPairedBluetoothDevices());
    } catch {
      return [];
    }
  }

  connectBluetooth(address: string) {
    window.CardroidNative?.connectBluetooth(address);
  }

  connectUsbDev(url = 'ws://127.0.0.1:48291/ws') {
    if (window.CardroidNative) {
      window.CardroidNative.connectUsbDev(url);
    } else {
      this.connectBrowserWebSocket(url);
    }
  }

  disconnect() {
    window.CardroidNative?.disconnect();
  }

  exitKiosk() {
    window.CardroidNative?.exitKiosk();
  }

  isNativeAndroid(): boolean {
    return Boolean(window.CardroidNative);
  }
}

export const transport = new CardroidTransport();
