#!/usr/bin/env node
'use strict';
// MOVE IT RELAY (Phase 9C). A small program YOU run on a server you control (a VPS, a home server with an open port). Move It has no relay of its own and does not need one:
// without it, remote chat works only through a router port-forward or a VPN (Phase 9B).
//
// What it does: two Move It devices that cannot reach each other directly both connect OUT to this relay. The relay matches them by a "room" (a hash of the two device IDs) and then copies bytes
// between the two connections. That is all.
//
// What it can NOT do: read or change messages. The devices run the same signed handshake and the same end-to-end encrypted channel through it as on a local network, and the relay never has a key.
// It never parses anything after the first line, never stores any message or file, has no database and no queue (nothing is kept when a connection ends).
//
// What it CAN see (metadata, unavoidable for any relay): the IP addresses that connect, when, how long, how many bytes, and that two devices with the same room are talking. It does not log addresses,
// rooms or contents: it only prints start-up, and a count of connections every 10 minutes.
//
// Limits it enforces (all adjustable below): connections per IP, total connections, tries per minute per IP, how long a device may wait, idle time, and the longest life of one pipe.
// "Per IP" means one IPv4 address, or one IPv6 /64 network (one home or server usually owns a whole /64). A TLS handshake must finish within 10 seconds and counts towards the limits.
//
// A room contains a secret only the two devices know (after their first direct chat). Whoever does learn a room can take its waiting place and block them, but cannot read or fake anything.
//
// Run (needs Node 18 or newer, no packages):
//   node moveit-relay.js --cert fullchain.pem --key privkey.pem            (TLS on port 50622, recommended)
//   node moveit-relay.js --plain --port 50622                              (no TLS: only behind a TLS proxy, or for a test on one machine)
// The address you type in Move It is then  relay.example.com:50622 . TLS protects the metadata between a device and the relay; the messages are end-to-end encrypted either way.
//
// Wire protocol (version 1). Each device sends ONE line of JSON first, then waits:
//   {"t":"relay","v":1,"room":"<64 hex>","role":"listen"|"dial"}
//   listen = "I am reachable, wait for someone"; dial = "connect me to the listener of this room".
// The relay answers {"t":"ok"} on both sides when they are matched (then it is a plain byte pipe), {"t":"none"} to a dialer when nobody was listening, {"t":"err"} for anything else.
//
// SERVER ROOMS (Phase 8D, Local Chat servers). A server has many members, so its host needs more than one waiting connection in the same room. The host sends  "multi":true  with "listen":
//   {"t":"relay","v":1,"room":"<64 hex>","role":"listen","multi":true}
// Such a room keeps a small POOL of waiting host connections (--pool-max, default 8) instead of one: a dialer is matched with the oldest waiting one, and the host parks a new one at once. A newer
// "multi" listener never replaces an older one. A plain listener (no "multi") behaves exactly as before, so an older app and an older relay keep working (an older relay ignores "multi").
// A device that hosts a server needs more connections than a device that only chats: an address that has parked a "multi" listener in the last --park seconds may open --server-per-ip connections
// (default 80) and --server-hellos-per-min tries (default 600). One room can have at most --room-pipes (default 60) open pipes, so one server cannot use up the relay. The relay still cannot tell who is
// a member: the devices check each other in the signed handshake on top of the pipe.

const net = require('net');
const tls = require('tls');
const fs = require('fs');

function arg(name, def) { const i = process.argv.indexOf('--' + name); return i < 0 ? def : (process.argv[i + 1] ?? def); }
const flag = (name) => process.argv.includes('--' + name);
const CFG = {
  port: +arg('port', 50622), maxConns: +arg('max-conns', 2000), perIp: +arg('per-ip', 20), hellosPerMin: +arg('hellos-per-min', 60),
  parkSec: +arg('park', 600), dialWaitSec: +arg('dial-wait', 8), idleSec: +arg('idle', 120), maxLifeSec: +arg('max-life', 6 * 3600), maxBytes: +arg('max-bytes', 0), // 0 = no byte limit per pipe
  serverPerIp: +arg('server-per-ip', 80), serverHellosPerMin: +arg('server-hellos-per-min', 600), poolMax: +arg('pool-max', 8), roomPipes: +arg('room-pipes', 60),
};
if (flag('help')) { console.log(fs.readFileSync(__filename, 'utf8').split('\n').filter(l => l.startsWith('//')).map(l => l.slice(3)).join('\n')); process.exit(0); }

const listeners = new Map();   // room -> parked socket
const waiters = new Map();     // room -> dialers waiting for a listener
const perIp = new Map();       // ip -> open connections
const hellos = new Map();      // ip -> [window start, count]
const pools = new Map();       // room -> parked "multi" listeners of a server host (oldest first)
const hostIps = new Map();     // ip -> time until which this address counts as a server host
const hostRooms = new Map();   // room -> time until which this room counts as a server room
const roomPipes = new Map();   // room -> open pipes
let total = 0, active = 0, pairedTotal = 0;

function line(o) { return JSON.stringify(o) + '\n'; }
const isHost = (ip) => (hostIps.get(ip) || 0) > Date.now();
const isHostRoom = (room) => (hostRooms.get(room) || 0) > Date.now();
const perIpFor = (ip) => (isHost(ip) ? Math.max(CFG.perIp, CFG.serverPerIp) : CFG.perIp);
const hellosFor = (ip) => (isHost(ip) ? Math.max(CFG.hellosPerMin, CFG.serverHellosPerMin) : CFG.hellosPerMin);
function bye(sock, o) { try { sock.end(o ? line(o) : undefined); } catch { } setTimeout(() => { try { sock.destroy(); } catch { } }, 1000).unref(); }

// the address the limits are counted on: IPv4 as it is, IPv6 cut to its /64 network
function ipKey(address) {
  const a = String(address || '?').replace(/^::ffff:(?=\d+\.)/i, '').split('%')[0].toLowerCase();
  if (!a.includes(':')) return a;
  const [head, tail] = a.split('::');
  const h = head ? head.split(':') : [], t = tail ? tail.split(':') : [];
  const all = tail === undefined ? h : h.concat(Array(Math.max(0, 8 - h.length - t.length)).fill('0'), t);
  return all.slice(0, 4).map(g => (parseInt(g, 16) || 0).toString(16)).join(':') + '::/64';
}

function onConnection(sock) {
  const ip = ipKey(sock.remoteAddress);
  sock.on('error', () => { });
  if (total >= CFG.maxConns || (perIp.get(ip) || 0) >= perIpFor(ip)) { sock.destroy(); return; }
  const now = Date.now(); const h = hellos.get(ip);
  if (!h || now - h[0] > 60000) hellos.set(ip, [now, 1]); else if (++h[1] > hellosFor(ip)) { sock.destroy(); return; }
  total++; perIp.set(ip, (perIp.get(ip) || 0) + 1);
  let closed = false, room = null, role = null, peer = null, buf = Buffer.alloc(0), timers = [];
  sock.setNoDelay(true);
  const clear = () => { timers.forEach(clearTimeout); timers = []; };
  const cleanup = () => {
    if (closed) return; closed = true; clear(); total--;
    const n = (perIp.get(ip) || 1) - 1; if (n <= 0) perIp.delete(ip); else perIp.set(ip, n);
    if (room && role === 'listen' && !api.multi && listeners.get(room) === sock) listeners.delete(room);
    if (room && role === 'listen' && api.multi) { const pl = pools.get(room); if (pl) { const i = pl.indexOf(api); if (i >= 0) pl.splice(i, 1); if (!pl.length) pools.delete(room); } }
    if (room && role === 'dial') { const w = waiters.get(room); if (w) { const i = w.indexOf(api); if (i >= 0) w.splice(i, 1); if (!w.length) waiters.delete(room); } }
    if (peer) { try { peer.destroy(); } catch { } }
  };
  sock.on('close', cleanup);
  const api = { sock, multi: false, setPeer(p) { peer = p; }, isClosed: () => closed, clear, setTimers(t) { timers = t; } };
  timers.push(setTimeout(() => sock.destroy(), 10000));   // the first line must come quickly

  const onHello = (chunk) => {
    buf = Buffer.concat([buf, chunk]);
    const nl = buf.indexOf(10);
    if (nl < 0) { if (buf.length > 400) sock.destroy(); return; }
    sock.removeListener('data', onHello);
    if (nl !== buf.length - 1) return bye(sock, { t: 'err' });   // nothing may follow the first line before the relay answers
    let m; try { m = JSON.parse(buf.slice(0, nl).toString('utf8')); } catch { return bye(sock, { t: 'err' }); }
    if (!m || m.t !== 'relay' || m.v !== 1 || typeof m.room !== 'string' || !/^[0-9a-f]{64}$/.test(m.room) || (m.role !== 'listen' && m.role !== 'dial')) return bye(sock, { t: 'err' });
    if (m.multi !== undefined && (m.multi !== true || m.role !== 'listen')) return bye(sock, { t: 'err' });   // "multi" is only for a listener, and only true
    clear(); room = m.room; role = m.role;
    if (role === 'listen' && m.multi === true) {
      api.multi = true;
      const until = Date.now() + CFG.parkSec * 1000;
      hostIps.set(ip, until); hostRooms.set(room, until);
      const pl = pools.get(room) || [];
      if (pl.length >= CFG.poolMax) return bye(sock, { t: 'err' });   // the host already has enough waiting connections
      const w = waiters.get(room);
      if (w && w.length) { const d = w.shift(); if (!w.length) waiters.delete(room); pair(api, d, room); return; }
      pl.push(api); pools.set(room, pl);
      sock.on('data', () => sock.destroy());   // a parked device sends nothing
      timers.push(setTimeout(() => sock.destroy(), CFG.parkSec * 1000));
    } else if (role === 'listen') {
      const old = listeners.get(room); if (old) old.destroy();   // a newer listener replaces a stale one (the device changed network)
      const w = waiters.get(room);
      if (w && w.length) { const d = w.shift(); if (!w.length) waiters.delete(room); pair(api, d, room); return; }
      listeners.set(room, sock);
      sock.on('data', () => sock.destroy());   // a parked device sends nothing
      timers.push(setTimeout(() => sock.destroy(), CFG.parkSec * 1000));
    } else {
      if ((roomPipes.get(room) || 0) >= CFG.roomPipes) return bye(sock, { t: 'none' });   // this room already has all the pipes it may have
      const pl = pools.get(room);
      while (pl && pl.length) { const first = pl.shift(); if (!pl.length) pools.delete(room); if (!first.isClosed()) { pair(first, api, room); return; } }
      const l = listeners.get(room);
      if (l && l.__api) { listeners.delete(room); pair(l.__api, api, room); return; }
      const w = waiters.get(room) || []; if (w.length >= (isHostRoom(room) ? 32 : 4)) return bye(sock, { t: 'none' });
      w.push(api); waiters.set(room, w);
      sock.on('data', () => sock.destroy());   // a dialer sends nothing until it is matched
      timers.push(setTimeout(() => bye(sock, { t: 'none' }), CFG.dialWaitSec * 1000));
    }
  };
  sock.__api = api;
  sock.on('data', onHello);
}

function pair(a, b, room) {   // a = listener, b = dialer
  const A = a.sock, B = b.sock;
  if (a.isClosed() || b.isClosed()) { A.destroy(); B.destroy(); return; }
  a.clear(); b.clear(); A.removeAllListeners('data'); B.removeAllListeners('data');
  a.setPeer(B); b.setPeer(A);
  A.write(line({ t: 'ok' })); B.write(line({ t: 'ok' }));
  let bytes = 0;
  const count = (c) => { bytes += c.length; if (CFG.maxBytes > 0 && bytes > CFG.maxBytes) { A.destroy(); B.destroy(); } };
  A.on('data', count); B.on('data', count);
  A.pipe(B); B.pipe(A);   // plain copy: the relay never looks at what passes
  A.setTimeout(CFG.idleSec * 1000, () => { A.destroy(); B.destroy(); });
  B.setTimeout(CFG.idleSec * 1000, () => { A.destroy(); B.destroy(); });
  const life = setTimeout(() => { A.destroy(); B.destroy(); }, CFG.maxLifeSec * 1000); life.unref();
  const done = () => { clearTimeout(life); };
  A.on('close', done); B.on('close', done);
  active++; pairedTotal++;
  roomPipes.set(room, (roomPipes.get(room) || 0) + 1);
  A.on('close', () => { active--; const n = (roomPipes.get(room) || 1) - 1; if (n <= 0) roomPipes.delete(room); else roomPipes.set(room, n); });
}

let server;
if (flag('plain')) server = net.createServer(onConnection);
else {
  const cert = arg('cert'), key = arg('key');
  if (!cert || !key) { console.error('Give --cert and --key (TLS), or --plain. Run with --help for details.'); process.exit(2); }
  server = tls.createServer({ cert: fs.readFileSync(cert), key: fs.readFileSync(key), minVersion: 'TLSv1.2', handshakeTimeout: 10000 }, onConnection);
  server.on('tlsClientError', (e, s) => s.destroy());   // a failed or too slow handshake is closed, not left open
  // connections still inside the TLS handshake never reach onConnection, so they are limited here
  const opening = new Map();   // address -> open TCP connections
  server.on('connection', (raw) => {
    const ip = ipKey(raw.remoteAddress);
    const n = opening.get(ip) || 0;
    raw.on('error', () => { });
    if (n >= perIpFor(ip)) { raw.destroy(); return; }
    opening.set(ip, n + 1);
    raw.once('close', () => { const left = opening.get(ip) - 1; if (left > 0) opening.set(ip, left); else opening.delete(ip); });
  });
}
server.maxConnections = CFG.maxConns;
setInterval(() => { const now = Date.now(); for (const [k, v] of hellos) if (now - v[0] > 60000) hellos.delete(k); for (const [k, v] of hostIps) if (v < now) hostIps.delete(k); for (const [k, v] of hostRooms) if (v < now) hostRooms.delete(k); }, 60000).unref();
server.on('error', (e) => { console.error('relay error:', e.code || e.message); process.exit(1); });
server.listen(CFG.port, () => {
  console.log('Move It relay listening on port ' + CFG.port + (flag('plain') ? ' (no TLS)' : ' (TLS)') + '. It never reads or stores messages.');
  setInterval(() => console.log(new Date().toISOString() + ' connections=' + total + ' pipes=' + active + ' parked=' + listeners.size + ' pooled=' + [...pools.values()].reduce((n, x) => n + x.length, 0) + ' pairedSinceStart=' + pairedTotal), 600000).unref();
});
