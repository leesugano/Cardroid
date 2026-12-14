import { ProtocolMessage } from '../protocol/types';

/**
 * Passenger phone ⇄ Cardroid relay (same origin: wss://cardroid.leesugano.space/guest).
 * The device token is never kept in JS storage: after pairing it is handed to the relay, which stores it
 * as an HttpOnly cookie, so every later visit (and every reconnect) is recognised automatically.
 */
type Handler = (msg: ProtocolMessage) => void;
type OpenHandler = (open: boolean) => void;

class GuestClient {
  private ws: WebSocket | null = null;
  private handlers = new Set<Handler>();
  private openHandlers = new Set<OpenHandler>();
  private retryMs = 1000;
  private retryTimer: number | null = null;
  private started = false;

  start() {
    if (this.started) return;
    this.started = true;
    this.connect();
    // Phones freeze background tabs: reconnect right away when the page becomes visible again
    document.addEventListener('visibilitychange', () => {
      if (document.visibilityState === 'visible' && (!this.ws || this.ws.readyState > WebSocket.OPEN)) {
        this.reconnectNow();
      }
    });
    window.addEventListener('online', () => this.reconnectNow());
  }

  /** Re-open the socket so the relay picks up a freshly set cookie (right after pairing). */
  reconnectNow() {
    if (this.retryTimer) window.clearTimeout(this.retryTimer);
    this.retryTimer = null;
    this.retryMs = 1000;
    const old = this.ws;
    this.ws = null;
    if (old) {
      old.onclose = null;
      try {
        old.close();
      } catch {
        /* ignore */
      }
      this.openHandlers.forEach((h) => h(false));
    }
    this.connect();
  }

  private connect() {
    const proto = location.protocol === 'https:' ? 'wss' : 'ws';
    let ws: WebSocket;
    try {
      ws = new WebSocket(`${proto}://${location.host}/guest`);
    } catch {
      this.scheduleRetry();
      return;
    }
    this.ws = ws;
    ws.onopen = () => {
      this.retryMs = 1000;
      this.openHandlers.forEach((h) => h(true));
    };
    ws.onmessage = (ev) => {
      try {
        const msg = JSON.parse(String(ev.data)) as ProtocolMessage;
        if (msg && typeof msg.type === 'string') this.handlers.forEach((h) => h(msg));
      } catch {
        /* ignore */
      }
    };
    ws.onclose = () => {
      if (this.ws !== ws) return;
      this.ws = null;
      this.openHandlers.forEach((h) => h(false));
      this.scheduleRetry();
    };
    ws.onerror = () => {
      /* onclose follows */
    };
  }

  private scheduleRetry() {
    if (this.retryTimer) return;
    const wait = this.retryMs;
    this.retryMs = Math.min(15000, this.retryMs * 2);
    this.retryTimer = window.setTimeout(() => {
      this.retryTimer = null;
      this.connect();
    }, wait);
  }

  get isOpen() {
    return this.ws?.readyState === WebSocket.OPEN;
  }

  send(type: string, payload: Record<string, unknown> = {}) {
    if (this.ws?.readyState === WebSocket.OPEN) {
      this.ws.send(JSON.stringify({ type, payload }));
      return true;
    }
    return false;
  }

  onMessage(h: Handler) {
    this.handlers.add(h);
    return () => {
      this.handlers.delete(h);
    };
  }

  onOpenChange(h: OpenHandler) {
    this.openHandlers.add(h);
    return () => {
      this.openHandlers.delete(h);
    };
  }
}

export const guestClient = new GuestClient();

export async function saveDeviceCookie(token: string): Promise<boolean> {
  try {
    const res = await fetch('/api/session', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      credentials: 'same-origin',
      body: JSON.stringify({ token }),
    });
    return res.ok;
  } catch {
    return false;
  }
}

export async function clearDeviceCookie(): Promise<void> {
  try {
    await fetch('/api/session/clear', { method: 'POST', credentials: 'same-origin' });
  } catch {
    /* ignore */
  }
}
