#!/usr/bin/env node
'use strict';
// Starts moveit-relay.js on a test port (no TLS) and checks matching, two-way copying, "nobody listening", bad input and limits. Run: node relay-selftest.js
const net = require('net'); const { spawn } = require('child_process'); const path = require('path'); const crypto = require('crypto');
const PORT = 50999; let failed = 0;
const ok = (c, m) => { console.log((c ? 'PASS ' : 'FAIL ') + m); if (!c) failed++; };
const room = (s) => crypto.createHash('sha256').update(s).digest('hex');
function client(role, r, raw) {
  return new Promise((res, rej) => {
    const s = net.connect(PORT, '127.0.0.1'); let buf = ''; const lines = []; const waiting = [];
    s.on('data', (d) => { buf += d.toString('utf8'); let i; while ((i = buf.indexOf('\n')) >= 0) { const l = buf.slice(0, i); buf = buf.slice(i + 1); const w = waiting.shift(); if (w) w(l); else lines.push(l); } });
    s.on('error', () => { }); const closed = new Promise((r2) => s.on('close', r2));
    const next = (ms = 3000) => new Promise((r2) => { if (lines.length) return r2(lines.shift()); const t = setTimeout(() => r2(null), ms); waiting.push((l) => { clearTimeout(t); r2(l); }); });
    s.on('connect', () => { s.write(raw !== undefined ? raw : JSON.stringify({ t: 'relay', v: 1, room: r, role }) + '\n'); res({ s, next, closed }); });
    s.on('error', rej);
  });
}

// the TLS mode of the relay (the one used for real): a throw-away certificate, the relay started with --cert/--key, a TLS client that asks for a room nobody listens in and a matched pair
async function tlsCheck() {
  const fs = require('fs'), os = require('os'), tls = require('tls'); const { execFileSync } = require('child_process');
  let dir;
  try {
    dir = fs.mkdtempSync(path.join(os.tmpdir(), 'moveit-relay-tls-'));
    execFileSync('openssl', ['req', '-x509', '-newkey', 'rsa:2048', '-nodes', '-keyout', path.join(dir, 'k.pem'), '-out', path.join(dir, 'c.pem'), '-days', '1', '-subj', '/CN=localhost'], { stdio: 'ignore' });
  } catch (e) { console.log('SKIP TLS checks (openssl not available)'); return; }
  const TP = 50998;
  const rp = spawn('node', [path.join(__dirname, 'moveit-relay.js'), '--cert', path.join(dir, 'c.pem'), '--key', path.join(dir, 'k.pem'), '--port', String(TP), '--dial-wait', '1', '--per-ip', '3'], { stdio: 'ignore' });
  await new Promise((r) => setTimeout(r, 900));
  const open = (role, r) => new Promise((res, rej) => {
    const s = tls.connect({ port: TP, host: '127.0.0.1', rejectUnauthorized: false }, () => { s.write(JSON.stringify({ t: 'relay', v: 1, room: r, role }) + '\n'); });
    let buf = ''; const waiting = []; const early = [];   // lines that arrive before next() is called are kept
    s.on('data', (d) => { buf += d.toString('utf8'); let i; while ((i = buf.indexOf('\n')) >= 0) { const l = buf.slice(0, i); buf = buf.slice(i + 1); const w = waiting.shift(); if (w) w(l); else early.push(l); } });
    s.on('error', rej);
    s.once('secureConnect', () => res({ s, next: (ms = 3000) => new Promise((r2) => { if (early.length) return r2(early.shift()); const t = setTimeout(() => r2(null), ms); waiting.push((l) => { clearTimeout(t); r2(l); }); }) }));
  });
  try {
    const D = await open('dial', room('tls-nobody')); ok((await D.next()) === '{"t":"none"}', 'TLS: a dialer is told when nobody listens'); D.s.destroy();
    const L = await open('listen', room('tls-pair')); const D2 = await open('dial', room('tls-pair'));
    ok((await L.next()) === '{"t":"ok"}' && (await D2.next()) === '{"t":"ok"}', 'TLS: listener and dialer are matched');
    D2.s.write('over tls\n'); ok((await L.next()) === 'over tls', 'TLS: bytes pass through the relay');
    L.s.destroy(); D2.s.destroy();
    await new Promise((r) => setTimeout(r, 300));
    // connections that never start TLS: the limit applies to them too, and they are dropped after 10 seconds
    const raw = () => { const s = net.connect(TP, '127.0.0.1'); s.on('error', () => { }); s.resume(); return { s, closed: new Promise((r) => s.on('close', () => r(true))) }; };
    const wait = (p, ms) => Promise.race([p, new Promise((r) => setTimeout(() => r(false), ms).unref())]);
    const idle = []; for (let i = 0; i < 3; i++) { idle.push(raw()); await new Promise((r) => setTimeout(r, 100)); }
    ok(await wait(raw().closed, 2000), 'TLS: unfinished handshakes count towards --per-ip');
    ok(await wait(idle[0].closed, 13000), 'TLS: a handshake that never finishes is dropped');
    idle.forEach((c) => c.s.destroy());
  } catch (e) { console.log('FAIL TLS exception ' + e); failed++; }
  rp.kill(); try { fs.rmSync(dir, { recursive: true, force: true }); } catch { }
}
function ipKeyCheck() {
  const src = require('fs').readFileSync(path.join(__dirname, 'moveit-relay.js'), 'utf8');
  const ipKey = new Function(src.match(/function ipKey[\s\S]*?\n}/)[0] + '; return ipKey;')();
  ok(ipKey('::ffff:192.0.2.7') === '192.0.2.7', 'an IPv4-mapped address counts as IPv4');
  ok(ipKey('2001:db8:1:2::5') === ipKey('2001:0db8:0001:0002:ffff:ffff:ffff:ffff'), 'one IPv6 /64 counts as one address');
  ok(ipKey('2001:db8:1:2::5') !== ipKey('2001:db8:1:3::5'), 'another /64 counts on its own');
}
(async () => {
  ipKeyCheck();
  const p = spawn('node', [path.join(__dirname, 'moveit-relay.js'), '--plain', '--port', String(PORT), '--dial-wait', '1', '--per-ip', '6'], { stdio: 'ignore' });
  await new Promise((r) => setTimeout(r, 700));
  try {
    const R = room('a|b');
    const L = await client('listen', R); const D = await client('dial', R);
    ok((await L.next()) === '{"t":"ok"}' && (await D.next()) === '{"t":"ok"}', 'listener and dialer are matched');
    D.s.write('hello from dialer\n'); ok((await L.next()) === 'hello from dialer', 'bytes pass dialer -> listener');
    L.s.write('hello from listener\n'); ok((await D.next()) === 'hello from listener', 'bytes pass listener -> dialer');
    D.s.destroy(); await L.closed; ok(true, 'closing one side closes the other');

    const D2 = await client('dial', room('nobody')); ok((await D2.next(3000)) === '{"t":"none"}', 'dialer is told when nobody listens');
    const D3 = await client('dial', room('late')); const L3 = await client('listen', room('late'));
    ok((await D3.next()) === '{"t":"ok"}' && (await L3.next()) === '{"t":"ok"}', 'a dialer that waits is matched when the listener arrives');
    D3.s.destroy(); L3.s.destroy();

    const L4 = await client('listen', room('r')); const L5 = await client('listen', room('r'));
    await L4.closed; ok(true, 'a newer listener replaces a stale one');
    L5.s.destroy();

    const B1 = await client('dial', '', 'not json\n'); ok((await B1.next()) === '{"t":"err"}', 'garbage is refused');
    const B2 = await client('dial', 'zz'); ok((await B2.next()) === '{"t":"err"}', 'a bad room is refused');
    const B3 = await client('dial', room('x'), JSON.stringify({ t: 'relay', v: 1, room: room('x'), role: 'dial' }) + '\nEXTRA'); ok((await B3.next()) === '{"t":"err"}', 'bytes after the first line are refused');
    const big = await client('dial', '', 'x'.repeat(1000)); await big.closed; ok(true, 'an over-long first line is dropped');

    const many = []; for (let i = 0; i < 6; i++) many.push(await client('listen', room('m' + i)));
    const seventh = await client('listen', room('m7')); await seventh.closed; ok(true, 'more than --per-ip connections from one address are refused');
    many.forEach((c) => c.s.destroy());
    await tlsCheck();
  } catch (e) { console.log('FAIL exception ' + e); failed++; }
  p.kill(); console.log(failed ? failed + ' check(s) failed' : 'all checks passed'); process.exit(failed ? 1 : 0);
})();
