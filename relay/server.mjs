// Cardroid Relay — cardroid.leesugano.space
//
// The car PC (CardroidHost on the CHUWI) sits behind mobile internet / CGNAT, so nothing can reach it
// from outside. Instead the car dials OUT to this relay (/host, shared secret), and passengers' phones
// open the guest page served here and connect to /guest. The relay only moves messages around:
// every pairing/authorization decision is taken by the car itself.
//
//   phone ──wss /guest──►  relay  ◄──wss /host── CHUWI (CardroidHost)
//
// Two kinds of phones use /guest. Passengers may only search and queue songs (GUEST_TYPES_AUTHORIZED).
// Owner phones (the car decides, via relay.auth role "owner") are the full remote control over the
// internet: any command type reaches the car, which applies its own checks, and they receive the car's
// full broadcasts (relay.broadcast to "owners"). The full remote page lives at /controle.
//
// Guest identity: after pairing once (QR code), the phone gets a random device token that the relay
// stores as an HttpOnly first-party cookie (400 days, renewed on every visit). Server-set cookies are
// not wiped by Safari's 7-day script-storage cap, so "scan once" also holds on iPhones.

import { createServer } from 'node:http';
import { createReadStream } from 'node:fs';
import { stat } from 'node:fs/promises';
import { createHash, randomBytes, timingSafeEqual } from 'node:crypto';
import { extname, resolve, sep } from 'node:path';
import { fileURLToPath } from 'node:url';
import { WebSocketServer } from 'ws';

const PORT = Number(process.env.PORT || 3000);
const HOST_SECRET = process.env.HOST_SECRET || '';
const PUBLIC_DIR = resolve(process.env.PUBLIC_DIR || fileURLToPath(new URL('./public', import.meta.url)));
const EXTRA_ORIGINS = new Set(
  (process.env.ALLOWED_ORIGINS || '')
    .split(',')
    .map((s) => s.trim())
    .filter(Boolean)
);

const COOKIE_NAME = 'cardroid_guest';
const COOKIE_MAX_AGE = 400 * 24 * 60 * 60; // browsers cap cookie lifetime at 400 days
const TOKEN_RE = /^[A-Za-z0-9_-]{43}$/; // 32 random bytes, base64url

const MAX_GUESTS = 80;
const MAX_GUESTS_PER_IP = 12;
const GUEST_MAX_PAYLOAD = 16 * 1024;
const HOST_MAX_PAYLOAD = 4 * 1024 * 1024;
const BUCKET_SIZE = 20; // burst of guest messages
const BUCKET_REFILL_PER_SEC = 6;
const OWNER_BUCKET_SIZE = 80; // the owner's touchpad and volume slider send bursts
const OWNER_BUCKET_REFILL_PER_SEC = 40;
const PAIR_ATTEMPTS_PER_WINDOW = 8;
const PAIR_WINDOW_MS = 10 * 60 * 1000;
const HEARTBEAT_MS = 25_000;
const SLOW_CLIENT_BYTES = 1024 * 1024;

// What a guest may ask the car. The car enforces the same list (and ownership rules) on its side.
const GUEST_TYPES_AUTHORIZED = new Set(['state.request', 'youtube.search', 'queue.add', 'queue.remove', 'guest.leave', 'ping']);
const GUEST_TYPES_UNAUTHORIZED = new Set(['guest.pair']);
// Owners may send any well-formed type except the relay's own control messages.
const OWNER_TYPE_RE = /^[a-z][A-Za-z0-9._-]{0,47}$/;

const log = (...args) => console.log(new Date().toISOString(), ...args);

if (HOST_SECRET.length < 24) {
  log('WARNING: HOST_SECRET is missing or shorter than 24 chars — the car will not be able to connect.');
}

/** @type {import('ws').WebSocket | null} */
let host = null;
/** @type {Map<string, {ws: import('ws').WebSocket, sid: string, ip: string, token: string, authorized: boolean, owner: boolean, deviceId: string, tokens: number, refillTs: number, strikes: number}>} */
const guests = new Map();
/** @type {Map<string, {count: number, resetAt: number}>} */
const pairAttempts = new Map();

// ---------------------------------------------------------------------------------------------
// Helpers
// ---------------------------------------------------------------------------------------------

function sha256(s) {
  return createHash('sha256').update(String(s)).digest();
}

function hostAuthorized(req) {
  if (HOST_SECRET.length < 24) return false;
  const auth = String(req.headers.authorization || '');
  const presented = auth.startsWith('Bearer ') ? auth.slice(7) : '';
  return timingSafeEqual(sha256(presented), sha256(HOST_SECRET));
}

function clientIp(req) {
  const cf = req.headers['cf-connecting-ip'];
  if (typeof cf === 'string' && cf) return cf.trim();
  const real = req.headers['x-real-ip'];
  if (typeof real === 'string' && real) return real.trim();
  const xff = req.headers['x-forwarded-for'];
  if (typeof xff === 'string' && xff) {
    const parts = xff.split(',');
    return parts[parts.length - 1].trim();
  }
  return req.socket.remoteAddress || 'unknown';
}

function isLocalHost(hostHeader) {
  const h = String(hostHeader || '').split(':')[0];
  return h === 'localhost' || h === '127.0.0.1' || h === '[::1]';
}

function originAllowed(req) {
  const origin = req.headers.origin;
  if (!origin) return false;
  if (EXTRA_ORIGINS.has(origin)) return true;
  try {
    return new URL(origin).host === req.headers.host;
  } catch {
    return false;
  }
}

function readCookieToken(req) {
  const raw = String(req.headers.cookie || '');
  for (const part of raw.split(';')) {
    const idx = part.indexOf('=');
    if (idx < 0) continue;
    if (part.slice(0, idx).trim() === COOKIE_NAME) {
      const val = part.slice(idx + 1).trim();
      return TOKEN_RE.test(val) ? val : '';
    }
  }
  return '';
}

function sessionCookie(req, token, maxAge = COOKIE_MAX_AGE) {
  const secure = isLocalHost(req.headers.host) ? '' : '; Secure';
  return `${COOKIE_NAME}=${token}; Path=/; Max-Age=${maxAge}; HttpOnly; SameSite=Lax${secure}`;
}

function sendJson(ws, obj) {
  if (!ws || ws.readyState !== ws.OPEN) return;
  if (ws.bufferedAmount > SLOW_CLIENT_BYTES) return; // drop for stalled phones instead of buffering forever
  try {
    ws.send(typeof obj === 'string' ? obj : JSON.stringify(obj));
  } catch {
    /* socket closing */
  }
}

function sendHost(obj) {
  if (host) sendJson(host, obj);
}

// `paired` tells a page whether this browser carries a device cookie at all (no cookie → scan the QR).
function hostStatusMessage(g) {
  return JSON.stringify({ type: 'relay.status', payload: { hostOnline: Boolean(host), paired: Boolean(g.token) } });
}

function broadcastHostStatus() {
  for (const g of guests.values()) sendJson(g.ws, hostStatusMessage(g));
}

function deauthorize(g) {
  g.authorized = false;
  g.owner = false;
  g.deviceId = '';
}

function takeToken(g) {
  const now = Date.now();
  const size = g.owner ? OWNER_BUCKET_SIZE : BUCKET_SIZE;
  const refill = g.owner ? OWNER_BUCKET_REFILL_PER_SEC : BUCKET_REFILL_PER_SEC;
  g.tokens = Math.min(size, g.tokens + ((now - g.refillTs) / 1000) * refill);
  g.refillTs = now;
  if (g.tokens < 1) return false;
  g.tokens -= 1;
  return true;
}

function allowPairAttempt(ip) {
  const now = Date.now();
  const entry = pairAttempts.get(ip);
  if (!entry || entry.resetAt <= now) {
    pairAttempts.set(ip, { count: 1, resetAt: now + PAIR_WINDOW_MS });
    return true;
  }
  entry.count += 1;
  return entry.count <= PAIR_ATTEMPTS_PER_WINDOW;
}

function guestsFromIp(ip) {
  let n = 0;
  for (const g of guests.values()) if (g.ip === ip) n++;
  return n;
}

function announceGuestToHost(g) {
  sendHost({ type: 'relay.guest.open', payload: { sid: g.sid, token: g.token } });
}

// ---------------------------------------------------------------------------------------------
// Car (host) connection
// ---------------------------------------------------------------------------------------------

const hostWss = new WebSocketServer({ noServer: true, maxPayload: HOST_MAX_PAYLOAD });

hostWss.on('connection', (ws, req) => {
  if (host) {
    try {
      host.close(4000, 'replaced');
    } catch {
      /* ignore */
    }
  }
  host = ws;
  ws.isAlive = true;
  log('car connected from', clientIp(req));

  // Every phone must be re-admitted by the car after a reconnect (it may have revoked someone meanwhile).
  for (const g of guests.values()) {
    deauthorize(g);
    announceGuestToHost(g);
  }
  broadcastHostStatus();

  ws.on('pong', () => {
    ws.isAlive = true;
  });
  ws.on('error', () => {});
  ws.on('message', (data, isBinary) => {
    if (isBinary) return;
    handleHostMessage(data.toString());
  });
  ws.on('close', () => {
    if (host !== ws) return;
    host = null;
    log('car disconnected');
    for (const g of guests.values()) deauthorize(g);
    broadcastHostStatus();
  });
});

function handleHostMessage(text) {
  let m;
  try {
    m = JSON.parse(text);
  } catch {
    return;
  }
  if (!m || typeof m.type !== 'string') return;
  const p = m.payload || {};

  switch (m.type) {
    case 'relay.to': {
      const g = guests.get(String(p.sid || ''));
      if (g && p.msg) sendJson(g.ws, p.msg);
      break;
    }
    case 'relay.auth': {
      const g = guests.get(String(p.sid || ''));
      if (g) {
        g.authorized = true;
        g.owner = p.role === 'owner';
        g.deviceId = String(p.deviceId || '');
      }
      break;
    }
    case 'relay.kick': {
      const line = p.msg ? JSON.stringify(p.msg) : null;
      for (const g of guests.values()) {
        const hit =
          (p.all === true && !(p.keepOwners === true && g.owner)) ||
          (p.deviceId && g.deviceId === p.deviceId) ||
          (p.sid && g.sid === p.sid);
        if (!hit) continue;
        deauthorize(g);
        if (line) sendJson(g.ws, line);
      }
      break;
    }
    case 'relay.broadcast': {
      if (!p.msg) break;
      const line = JSON.stringify(p.msg);
      // Passengers get the guest view of the state; owners get everything the car's own remotes get.
      const toOwners = p.to === 'owners';
      for (const g of guests.values()) if (g.authorized && g.owner === toOwners) sendJson(g.ws, line);
      break;
    }
    default:
      break;
  }
}

// ---------------------------------------------------------------------------------------------
// Guest (phone) connections
// ---------------------------------------------------------------------------------------------

const guestWss = new WebSocketServer({ noServer: true, maxPayload: GUEST_MAX_PAYLOAD });

guestWss.on('connection', (ws, req, ctx) => {
  const sid = randomBytes(9).toString('base64url');
  const g = {
    ws,
    sid,
    ip: ctx.ip,
    token: ctx.token,
    authorized: false,
    owner: false,
    deviceId: '',
    tokens: BUCKET_SIZE,
    refillTs: Date.now(),
    strikes: 0,
  };
  guests.set(sid, g);
  ws.isAlive = true;

  sendJson(ws, hostStatusMessage(g));
  announceGuestToHost(g);

  ws.on('pong', () => {
    ws.isAlive = true;
  });
  ws.on('error', () => {});
  ws.on('message', (data, isBinary) => onGuestMessage(g, data, isBinary));
  ws.on('close', () => {
    guests.delete(sid);
    sendHost({ type: 'relay.guest.close', payload: { sid } });
  });
});

function onGuestMessage(g, data, isBinary) {
  if (isBinary) return;
  if (!takeToken(g)) {
    g.strikes += 1;
    if (g.strikes > 60) g.ws.close(1008, 'rate limit');
    return;
  }

  let m;
  try {
    m = JSON.parse(data.toString());
  } catch {
    return;
  }
  if (!m || typeof m.type !== 'string') return;

  const allowed = !g.authorized
    ? GUEST_TYPES_UNAUTHORIZED.has(m.type)
    : g.owner
      ? OWNER_TYPE_RE.test(m.type) && !m.type.startsWith('relay.')
      : GUEST_TYPES_AUTHORIZED.has(m.type);
  if (!allowed) {
    if (!g.authorized) sendJson(g.ws, { type: 'guest.error', payload: { code: 'unauthorized' } });
    return;
  }
  if (m.type === 'guest.pair' && !allowPairAttempt(g.ip)) {
    sendJson(g.ws, { type: 'guest.error', payload: { code: 'too_many_attempts' } });
    return;
  }
  if (!host) {
    sendJson(g.ws, hostStatusMessage(g));
    return;
  }

  const msg = {
    type: m.type,
    payload: m.payload && typeof m.payload === 'object' ? m.payload : {},
  };
  if (typeof m.id === 'string') msg.id = m.id.slice(0, 64);
  sendHost({ type: 'relay.guest.msg', payload: { sid: g.sid, msg } });
}

// ---------------------------------------------------------------------------------------------
// Heartbeat: drop dead sockets (car in a tunnel, phone locked) and keep proxies from idling out.
// ---------------------------------------------------------------------------------------------

const heartbeat = setInterval(() => {
  for (const wss of [hostWss, guestWss]) {
    for (const ws of wss.clients) {
      if (ws.isAlive === false) {
        ws.terminate();
        continue;
      }
      ws.isAlive = false;
      try {
        ws.ping();
      } catch {
        /* ignore */
      }
    }
  }
  // App-level ping lets the car notice a silently dead link (its socket API hides control frames).
  sendHost({ type: 'relay.ping', payload: { ts: Date.now() } });

  const now = Date.now();
  for (const [ip, entry] of pairAttempts) if (entry.resetAt <= now) pairAttempts.delete(ip);
}, HEARTBEAT_MS);

// ---------------------------------------------------------------------------------------------
// HTTP: guest page, cookie session API, health check
// ---------------------------------------------------------------------------------------------

const CONTENT_TYPES = {
  '.html': 'text/html; charset=utf-8',
  '.js': 'text/javascript; charset=utf-8',
  '.css': 'text/css; charset=utf-8',
  '.svg': 'image/svg+xml',
  '.png': 'image/png',
  '.jpg': 'image/jpeg',
  '.ico': 'image/x-icon',
  '.json': 'application/json; charset=utf-8',
  '.webmanifest': 'application/manifest+json; charset=utf-8',
  '.woff2': 'font/woff2',
  '.txt': 'text/plain; charset=utf-8',
};

function securityHeaders(req) {
  const h = req.headers.host || '';
  return {
    'Content-Security-Policy': [
      "default-src 'self'",
      "script-src 'self'",
      "style-src 'self' 'unsafe-inline'",
      "img-src 'self' data: https:",
      `connect-src 'self' wss://${h} ws://${h}`,
      "font-src 'self' data:",
      "base-uri 'none'",
      "form-action 'self'",
      "frame-ancestors 'none'",
    ].join('; '),
    'Referrer-Policy': 'no-referrer',
    'X-Content-Type-Options': 'nosniff',
    'X-Frame-Options': 'DENY',
    'Permissions-Policy': 'camera=(), microphone=(), geolocation=()',
  };
}

function reply(res, status, headers, body) {
  res.writeHead(status, headers);
  res.end(body);
}

function readBody(req, limit) {
  return new Promise((resolveBody, reject) => {
    let size = 0;
    const chunks = [];
    req.on('data', (c) => {
      size += c.length;
      if (size > limit) {
        reject(new Error('too large'));
        req.destroy();
        return;
      }
      chunks.push(c);
    });
    req.on('end', () => resolveBody(Buffer.concat(chunks).toString('utf8')));
    req.on('error', reject);
  });
}

async function handleSessionApi(req, res, url) {
  const base = { ...securityHeaders(req), 'Cache-Control': 'no-store' };
  if (req.method !== 'POST') return reply(res, 405, base, '');
  if (!originAllowed(req)) return reply(res, 403, base, '');

  if (url.pathname === '/api/session/clear') {
    return reply(res, 204, { ...base, 'Set-Cookie': sessionCookie(req, '', 0) }, '');
  }

  let token = '';
  try {
    token = String(JSON.parse(await readBody(req, 1024)).token || '');
  } catch {
    return reply(res, 400, base, '');
  }
  if (!TOKEN_RE.test(token)) return reply(res, 400, base, '');
  return reply(res, 204, { ...base, 'Set-Cookie': sessionCookie(req, token) }, '');
}

async function serveStatic(req, res, url) {
  if (req.method !== 'GET' && req.method !== 'HEAD') return reply(res, 405, securityHeaders(req), '');

  let pathname;
  try {
    pathname = decodeURIComponent(url.pathname);
  } catch {
    return reply(res, 400, securityHeaders(req), '');
  }
  if (pathname === '/' || pathname === '') pathname = '/index.html';
  if (pathname === '/controle' || pathname === '/controle/') pathname = '/controle.html'; // owner's full remote

  let filePath = resolve(PUBLIC_DIR, '.' + pathname);
  if (filePath !== PUBLIC_DIR && !filePath.startsWith(PUBLIC_DIR + sep)) {
    return reply(res, 403, securityHeaders(req), '');
  }

  let info = await stat(filePath).catch(() => null);
  if (!info || !info.isFile()) {
    // Unknown extension-less path → app shell; missing asset → 404
    if (extname(pathname)) return reply(res, 404, securityHeaders(req), 'Not found');
    filePath = resolve(PUBLIC_DIR, 'index.html');
    info = await stat(filePath).catch(() => null);
    if (!info) return reply(res, 503, securityHeaders(req), 'Guest UI not built');
  }

  const isHtml = extname(filePath) === '.html';
  const headers = {
    ...securityHeaders(req),
    'Content-Type': CONTENT_TYPES[extname(filePath)] || 'application/octet-stream',
    'Content-Length': info.size,
    'Cache-Control': isHtml ? 'no-cache' : 'public, max-age=31536000, immutable',
  };
  if (isHtml) {
    // Renew the device cookie on every visit so an occasionally used phone never expires.
    const token = readCookieToken(req);
    if (token) headers['Set-Cookie'] = sessionCookie(req, token);
  }

  res.writeHead(200, headers);
  if (req.method === 'HEAD') return res.end();
  createReadStream(filePath).on('error', () => res.destroy()).pipe(res);
}

const server = createServer(async (req, res) => {
  const url = new URL(req.url || '/', 'http://relay.local');
  try {
    if (url.pathname === '/healthz') {
      return reply(
        res,
        200,
        { 'Content-Type': 'application/json', 'Cache-Control': 'no-store' },
        JSON.stringify({ ok: true, carOnline: Boolean(host), guests: guests.size })
      );
    }
    if (url.pathname.startsWith('/api/session')) return await handleSessionApi(req, res, url);
    return await serveStatic(req, res, url);
  } catch (err) {
    log('http error', err?.message);
    if (!res.headersSent) reply(res, 500, {}, '');
    else res.destroy();
  }
});

function rejectUpgrade(socket, status, text) {
  try {
    socket.write(`HTTP/1.1 ${status} ${text}\r\nConnection: close\r\nContent-Length: 0\r\n\r\n`);
  } catch {
    /* ignore */
  }
  socket.destroy();
}

server.on('upgrade', (req, socket, head) => {
  socket.on('error', () => {});
  const { pathname } = new URL(req.url || '/', 'http://relay.local');

  if (pathname === '/host') {
    if (!hostAuthorized(req)) {
      log('rejected car connection (bad secret) from', clientIp(req));
      return rejectUpgrade(socket, 401, 'Unauthorized');
    }
    return hostWss.handleUpgrade(req, socket, head, (ws) => hostWss.emit('connection', ws, req));
  }

  if (pathname === '/guest') {
    if (!originAllowed(req)) return rejectUpgrade(socket, 403, 'Forbidden');
    const ip = clientIp(req);
    if (guests.size >= MAX_GUESTS || guestsFromIp(ip) >= MAX_GUESTS_PER_IP) {
      return rejectUpgrade(socket, 429, 'Too Many Requests');
    }
    const ctx = { ip, token: readCookieToken(req) };
    return guestWss.handleUpgrade(req, socket, head, (ws) => guestWss.emit('connection', ws, req, ctx));
  }

  rejectUpgrade(socket, 404, 'Not Found');
});

server.listen(PORT, () => log(`Cardroid relay listening on :${PORT} (public dir ${PUBLIC_DIR})`));

function shutdown() {
  clearInterval(heartbeat);
  for (const ws of [...hostWss.clients, ...guestWss.clients]) {
    try {
      ws.close(1001, 'restarting');
    } catch {
      /* ignore */
    }
  }
  server.close(() => process.exit(0));
  setTimeout(() => process.exit(0), 3000).unref();
}
process.on('SIGTERM', shutdown);
process.on('SIGINT', shutdown);
