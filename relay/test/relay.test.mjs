// End-to-end tests for the Cardroid relay: run with `npm test` inside relay/.
// Spawns server.mjs on a free port with a throwaway secret and plays both the car and the phones.

import { test, before, after } from 'node:test';
import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { mkdtempSync, writeFileSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { randomBytes } from 'node:crypto';
import { fileURLToPath } from 'node:url';
import { WebSocket } from 'ws';

const PORT = 39000 + Math.floor(Math.random() * 1000);
const BASE = `http://127.0.0.1:${PORT}`;
const WS_BASE = `ws://127.0.0.1:${PORT}`;
const ORIGIN = `http://127.0.0.1:${PORT}`;
const SECRET = randomBytes(24).toString('base64url');
const TOKEN = randomBytes(32).toString('base64url'); // 43 chars, like the car issues

let server;
let publicDir;

const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

/** WebSocket that records every JSON message it receives. */
function open(path, headers = {}) {
  return new Promise((resolve, reject) => {
    const ws = new WebSocket(`${WS_BASE}${path}`, { headers });
    ws.inbox = [];
    ws.on('message', (d) => ws.inbox.push(JSON.parse(d.toString())));
    ws.once('open', () => resolve(ws));
    ws.once('unexpected-response', (_req, res) => reject(new Error(`HTTP ${res.statusCode}`)));
    ws.once('error', reject);
  });
}

async function waitFor(ws, predicate, ms = 2000) {
  const end = Date.now() + ms;
  while (Date.now() < end) {
    const hit = ws.inbox.find(predicate);
    if (hit) return hit;
    await sleep(15);
  }
  throw new Error('timed out; inbox: ' + JSON.stringify(ws.inbox.map((m) => m.type)));
}

const send = (ws, type, payload = {}) => ws.send(JSON.stringify({ type, payload }));
const openHost = () => open('/host', { Authorization: `Bearer ${SECRET}` });
const openGuest = (cookie) => open('/guest', { Origin: ORIGIN, ...(cookie ? { Cookie: cookie } : {}) });
const close = async (ws) => {
  ws.close();
  await sleep(60);
};

before(async () => {
  publicDir = mkdtempSync(join(tmpdir(), 'cardroid-relay-'));
  writeFileSync(join(publicDir, 'index.html'), '<!doctype html><title>guest</title>');
  writeFileSync(join(publicDir, 'app.js'), 'console.log(1)');
  server = spawn(process.execPath, [fileURLToPath(new URL('../server.mjs', import.meta.url))], {
    env: { ...process.env, PORT: String(PORT), HOST_SECRET: SECRET, PUBLIC_DIR: publicDir },
    stdio: ['ignore', 'pipe', 'inherit'],
  });
  await new Promise((resolve) => server.stdout.on('data', (d) => String(d).includes('listening') && resolve()));
});

after(() => {
  server?.kill();
  rmSync(publicDir, { recursive: true, force: true });
});

test('health check and guest page are served with security headers', async () => {
  const health = await (await fetch(`${BASE}/healthz`)).json();
  assert.equal(health.ok, true);

  const page = await fetch(`${BASE}/`);
  assert.equal(page.status, 200);
  assert.match(page.headers.get('content-security-policy'), /frame-ancestors 'none'/);
  assert.equal(page.headers.get('x-content-type-options'), 'nosniff');
  assert.equal(page.headers.get('cache-control'), 'no-cache');

  const asset = await fetch(`${BASE}/app.js`);
  assert.match(asset.headers.get('cache-control'), /immutable/);
  assert.equal((await fetch(`${BASE}/missing.js`)).status, 404);
  assert.equal((await fetch(`${BASE}/some/route`)).status, 200); // app shell fallback
  assert.notEqual((await fetch(`${BASE}/%2e%2e/%2e%2e/server.mjs`)).status, 200);
});

test('the car needs the shared secret', async () => {
  await assert.rejects(open('/host'), /401/);
  await assert.rejects(open('/host', { Authorization: 'Bearer wrong-secret-wrong-secret-123' }), /401/);
  const host = await openHost();
  await close(host);
});

test('phones need a same-origin page', async () => {
  await assert.rejects(open('/guest'), /403/);
  await assert.rejects(open('/guest', { Origin: 'https://evil.example' }), /403/);
});

test('device cookie: set only from the page itself, HttpOnly, long-lived', async () => {
  const post = (body, origin = ORIGIN) =>
    fetch(`${BASE}/api/session`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json', ...(origin ? { Origin: origin } : {}) },
      body: JSON.stringify(body),
    });

  assert.equal((await post({ token: TOKEN }, null)).status, 403);
  assert.equal((await post({ token: TOKEN }, 'https://evil.example')).status, 403);
  assert.equal((await post({ token: 'short' })).status, 400);

  const ok = await post({ token: TOKEN });
  assert.equal(ok.status, 204);
  const cookie = ok.headers.get('set-cookie');
  assert.match(cookie, new RegExp(`^cardroid_guest=${TOKEN};`));
  assert.match(cookie, /HttpOnly/);
  assert.match(cookie, /SameSite=Lax/);
  assert.match(cookie, /Max-Age=34560000/);

  const renewed = await fetch(`${BASE}/`, { headers: { Cookie: `cardroid_guest=${TOKEN}` } });
  assert.match(renewed.headers.get('set-cookie') || '', /Max-Age=34560000/);

  const cleared = await fetch(`${BASE}/api/session/clear`, { method: 'POST', headers: { Origin: ORIGIN } });
  assert.match(cleared.headers.get('set-cookie'), /Max-Age=0/);
});

test('pairing, admission, whitelist, broadcast and revocation', async () => {
  const host = await openHost();

  // New phone (no cookie): announced to the car without a token, can only pair
  const fresh = await openGuest();
  assert.equal((await waitFor(fresh, (m) => m.type === 'relay.status')).payload.hostOnline, true);
  const openNew = await waitFor(host, (m) => m.type === 'relay.guest.open' && m.payload.token === '');

  send(fresh, 'state.request');
  await waitFor(fresh, (m) => m.type === 'guest.error' && m.payload.code === 'unauthorized');
  send(fresh, 'guest.pair', { code: 'ABCDEFGHJK', name: 'Ana' });
  const pair = await waitFor(host, (m) => m.type === 'relay.guest.msg' && m.payload.msg.type === 'guest.pair');
  assert.equal(pair.payload.sid, openNew.payload.sid);
  assert.equal(pair.payload.msg.payload.name, 'Ana');
  assert.equal(host.inbox.filter((m) => m.type === 'relay.guest.msg' && m.payload.msg.type === 'state.request').length, 0);

  // The car answers through relay.to
  send(host, 'relay.to', { sid: openNew.payload.sid, msg: { type: 'guest.paired', payload: { token: TOKEN } } });
  await waitFor(fresh, (m) => m.type === 'guest.paired');
  await close(fresh);
  await waitFor(host, (m) => m.type === 'relay.guest.close' && m.payload.sid === openNew.payload.sid);

  // Returning phone: the relay hands the cookie token to the car
  const phone = await openGuest(`cardroid_guest=${TOKEN}`);
  const back = await waitFor(host, (m) => m.type === 'relay.guest.open' && m.payload.token === TOKEN);
  const other = await openGuest(); // a second, unpaired phone
  await waitFor(host, (m) => m.type === 'relay.guest.open' && m.payload.sid !== back.payload.sid && m.payload.token === '');

  send(host, 'relay.auth', { sid: back.payload.sid, deviceId: 'dev1' });
  await sleep(50);
  send(phone, 'state.request');
  send(phone, 'media.command', { action: 'volumeUp' }); // not allowed for passengers
  send(phone, 'queue.add', { item: { videoId: 'dQw4w9WgXcQ' } });
  await waitFor(host, (m) => m.type === 'relay.guest.msg' && m.payload.msg.type === 'queue.add');
  await sleep(100);
  const fromPhone = host.inbox.filter((m) => m.type === 'relay.guest.msg' && m.payload.sid === back.payload.sid);
  assert.deepEqual(fromPhone.map((m) => m.payload.msg.type), ['state.request', 'queue.add']);

  // Broadcasts reach admitted phones only
  send(host, 'relay.broadcast', { msg: { type: 'state.snapshot', payload: { mode: 'ytmusic' } } });
  await waitFor(phone, (m) => m.type === 'state.snapshot');
  await sleep(100);
  assert.equal(other.inbox.some((m) => m.type === 'state.snapshot'), false);

  // Revocation: the phone is told and loses access immediately
  send(host, 'relay.kick', { deviceId: 'dev1', msg: { type: 'guest.error', payload: { code: 'revoked' } } });
  await waitFor(phone, (m) => m.type === 'guest.error' && m.payload.code === 'revoked');
  host.inbox.length = 0;
  send(phone, 'state.request');
  await waitFor(phone, (m) => m.type === 'guest.error' && m.payload.code === 'unauthorized');
  await sleep(100);
  assert.equal(host.inbox.some((m) => m.type === 'relay.guest.msg'), false);

  await close(phone);
  await close(other);
  await close(host);
});

test('a reconnecting car re-checks every open phone; phones see the car go offline', async () => {
  const host1 = await openHost();
  const phone = await openGuest(`cardroid_guest=${TOKEN}`);
  const first = await waitFor(host1, (m) => m.type === 'relay.guest.open' && m.payload.token === TOKEN);
  send(host1, 'relay.auth', { sid: first.payload.sid, deviceId: 'dev1' });

  const host2 = await openHost(); // e.g. the CHUWI reconnected after a tunnel
  await waitFor(host2, (m) => m.type === 'relay.guest.open' && m.payload.sid === first.payload.sid);
  phone.inbox.length = 0;
  send(phone, 'state.request'); // de-authorized until host2 admits it again
  await waitFor(phone, (m) => m.type === 'guest.error' && m.payload.code === 'unauthorized');

  await close(host2);
  await waitFor(phone, (m) => m.type === 'relay.status' && m.payload.hostOnline === false);
  await close(phone);
  await close(host1);
});

test('flooding and pairing brute force are throttled', async () => {
  const host = await openHost();
  const phone = await openGuest(`cardroid_guest=${TOKEN}`);
  const g = await waitFor(host, (m) => m.type === 'relay.guest.open' && m.payload.token === TOKEN);
  send(host, 'relay.auth', { sid: g.payload.sid, deviceId: 'dev1' });
  await sleep(50);
  host.inbox.length = 0;

  for (let i = 0; i < 60; i++) send(phone, 'ping');
  await sleep(300);
  const forwarded = host.inbox.filter((m) => m.type === 'relay.guest.msg').length;
  assert.ok(forwarded <= 24, `forwarded ${forwarded} of 60`);
  await close(phone);

  // Pairing attempts per IP: 8 per 10 minutes
  const guesser = await openGuest();
  for (let i = 0; i < 9; i++) {
    send(guesser, 'guest.pair', { code: `WRONG${i}`, name: 'x' });
    await sleep(170); // stay under the message rate limit
  }
  await waitFor(guesser, (m) => m.type === 'guest.error' && m.payload.code === 'too_many_attempts');
  await close(guesser);
  await close(host);
});

test('owner phones: full command set, full broadcasts, kept on "remove all passengers"', async () => {
  const host = await openHost();
  const OWNER_TOKEN = randomBytes(32).toString('base64url');
  const owner = await openGuest(`cardroid_guest=${OWNER_TOKEN}`);
  const guest = await openGuest(`cardroid_guest=${TOKEN}`);

  // A page knows whether it carries a device cookie at all (no cookie → "scan the QR")
  assert.equal((await waitFor(owner, (m) => m.type === 'relay.status')).payload.paired, true);
  const anon = await openGuest();
  assert.equal((await waitFor(anon, (m) => m.type === 'relay.status')).payload.paired, false);
  await close(anon);

  const ownerOpen = await waitFor(host, (m) => m.type === 'relay.guest.open' && m.payload.token === OWNER_TOKEN);
  const guestOpen = await waitFor(host, (m) => m.type === 'relay.guest.open' && m.payload.token === TOKEN);
  const ownerSid = ownerOpen.payload.sid;
  const guestSid = guestOpen.payload.sid;
  send(host, 'relay.auth', { sid: ownerSid, deviceId: 'own1', role: 'owner' });
  send(host, 'relay.auth', { sid: guestSid, deviceId: 'pas1', role: 'guest' });
  await sleep(80);
  host.inbox.length = 0;

  // Owner: any command reaches the car; relay control messages never do
  send(owner, 'media.command', { action: 'next' });
  send(owner, 'system.command', { action: 'setVolume', value: 40 });
  send(owner, 'relay.kick', { all: true });
  // Passenger: still only the whitelist
  send(guest, 'media.command', { action: 'next' });
  send(guest, 'queue.add', { item: { videoId: 'abcdefghijk' } });
  await sleep(200);
  const fromOwner = host.inbox.filter((m) => m.type === 'relay.guest.msg' && m.payload.sid === ownerSid).map((m) => m.payload.msg.type);
  const fromGuest = host.inbox.filter((m) => m.type === 'relay.guest.msg' && m.payload.sid === guestSid).map((m) => m.payload.msg.type);
  assert.deepEqual(fromOwner, ['media.command', 'system.command']);
  assert.deepEqual(fromGuest, ['queue.add']);

  // Broadcasts are split: full state to owners, guest view to passengers
  owner.inbox.length = 0;
  guest.inbox.length = 0;
  send(host, 'relay.broadcast', { to: 'owners', msg: { type: 'state.snapshot', payload: { full: true } } });
  send(host, 'relay.broadcast', { to: 'guests', msg: { type: 'state.snapshot', payload: { full: false } } });
  await sleep(150);
  assert.deepEqual(owner.inbox.filter((m) => m.type === 'state.snapshot').map((m) => m.payload.full), [true]);
  assert.deepEqual(guest.inbox.filter((m) => m.type === 'state.snapshot').map((m) => m.payload.full), [false]);

  // "Remove all passengers" keeps the owner connected
  send(host, 'relay.kick', { all: true, keepOwners: true, msg: { type: 'guest.error', payload: { code: 'revoked' } } });
  await waitFor(guest, (m) => m.type === 'guest.error' && m.payload.code === 'revoked');
  await sleep(100);
  assert.equal(owner.inbox.some((m) => m.type === 'guest.error'), false);
  host.inbox.length = 0;
  send(owner, 'media.command', { action: 'prev' });
  await waitFor(host, (m) => m.type === 'relay.guest.msg' && m.payload.msg.type === 'media.command');

  // The owner's full remote page is served at /controle
  writeFileSync(join(publicDir, 'controle.html'), '<!doctype html><title>controle</title>');
  const page = await fetch(`${BASE}/controle`);
  assert.equal(page.status, 200);
  assert.match(await page.text(), /controle/);

  await close(owner);
  await close(guest);
  await close(host);
});
