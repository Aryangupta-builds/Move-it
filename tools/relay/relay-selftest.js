#!/usr/bin/env node
'use strict';
// Starts moveit-relay.js on a test port (no TLS) and checks matching, two-way copying, "nobody listening", bad input and limits. Run: node relay-selftest.js
const net = require('net'); const { spawn } = require('child_process'); const path = require('path'); const crypto = require('crypto');
let PORT; let failed = 0;   // PORT is picked at run time (see freePort)
const ok = (c, m) => { console.log((c ? 'PASS ' : 'FAIL ') + m); if (!c) failed++; };
// asks the OS for a free port on 127.0.0.1 (bind to port 0, read it, close again) so the test never collides with something already listening
const freePort = () => new Promise((res, rej) => { const s = net.createServer(); s.on('error', rej); s.listen(0, '127.0.0.1', () => { const p = s.address().port; s.close(() => res(p)); }); });
const room = (s) => crypto.createHash('sha256').update(s).digest('hex');
// starts the relay and resolves when it says it is listening (no fixed waits)
function startRelay(args) {
  return new Promise((res, rej) => {
    const p = spawn(process.execPath, [path.join(__dirname, 'moveit-relay.js'), ...args], { stdio: ['ignore', 'pipe', 'ignore'] });
    let out = '';
    const fail = (why) => { clearTimeout(t); p.kill(); rej(new Error('relay did not start: ' + why)); };
    const t = setTimeout(() => fail('no "listening on port" line in 10 s'), 10000);
    p.on('error', (e) => fail(e.message));
    p.once('exit', (code) => fail('exit code ' + code));
    p.stdout.on('data', (d) => { out += d; if (out.includes('listening on port')) { clearTimeout(t); res(p); } });
  });
}
// waits until the process is gone, so the next relay can use the same port
const stopRelay = (p) => new Promise((res) => { if (p.exitCode !== null || p.signalCode !== null) return res(); p.once('exit', () => res()); p.kill(); });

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
  const TP = await freePort();
  const rp = await startRelay(['--cert', path.join(dir, 'c.pem'), '--key', path.join(dir, 'k.pem'), '--port', String(TP), '--dial-wait', '1', '--per-ip', '3']);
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
  await stopRelay(rp); try { fs.rmSync(dir, { recursive: true, force: true }); } catch { }
}
// SERVER ROOMS (Phase 8D): a host parks several "multi" listeners in one room, members dial the same room, every dialer gets its own pipe
async function serverChecks() {
  const SP = await freePort();
  const rp = await startRelay(['--plain', '--port', String(SP), '--dial-wait', '1', '--per-ip', '4', '--server-per-ip', '12', '--pool-max', '3', '--room-pipes', '3']);
  const open = (hello) => new Promise((res, rej) => {
    const s = net.connect(SP, '127.0.0.1'); let buf = ''; const lines = []; const waiting = [];
    s.on('data', (d) => { buf += d.toString('utf8'); let i; while ((i = buf.indexOf('\n')) >= 0) { const l = buf.slice(0, i); buf = buf.slice(i + 1); const w = waiting.shift(); if (w) w(l); else lines.push(l); } });
    s.on('error', () => { }); const closed = new Promise((r2) => s.on('close', () => r2(true)));
    const next = (ms = 3000) => new Promise((r2) => { if (lines.length) return r2(lines.shift()); const t = setTimeout(() => r2(null), ms); waiting.push((l) => { clearTimeout(t); r2(l); }); });
    s.on('connect', () => { s.write(hello); res({ s, next, closed }); }); s.on('error', rej);
  });
  const hello = (role, r, extra) => JSON.stringify(Object.assign({ t: 'relay', v: 1, room: r, role }, extra || {})) + '\n';
  const host = (r) => open(hello('listen', r, { multi: true }));
  const dial = (r) => open(hello('dial', r));
  try {
    const R = room('server-1');
    // 1. three host listeners, three members: each member gets its OWN pipe to a different host connection
    const h1 = await host(R), h2 = await host(R), h3 = await host(R);
    const m1 = await dial(R), m2 = await dial(R), m3 = await dial(R);
    const answers = [await h1.next(), await h2.next(), await h3.next(), await m1.next(), await m2.next(), await m3.next()];
    ok(answers.every((a) => a === '{"t":"ok"}'), 'server room: 3 host connections and 3 members are matched');
    m1.s.write('one\n'); m2.s.write('two\n'); m3.s.write('three\n');
    const got = [await h1.next(), await h2.next(), await h3.next()];
    ok(got[0] === 'one' && got[1] === 'two' && got[2] === 'three', 'server room: the oldest waiting host connection is matched first, every member has its own pipe');
    h2.s.write('only for two\n'); ok((await m2.next()) === 'only for two' && (await m1.next(300)) === null, 'server room: bytes never cross into another member\'s pipe');
    // 2. --room-pipes: the room has 3 open pipes, a fourth member is turned away
    const hx = await host(R); const m4 = await dial(R);
    ok((await m4.next()) === '{"t":"none"}', 'server room: a room cannot have more than --room-pipes pipes');
    [h1, h2, h3, m1, m2, m3, hx, m4].forEach((c) => c.s.destroy());
    await new Promise((r) => setTimeout(r, 400));
    // 3. --pool-max: a fourth waiting host connection is refused, and a newer one never replaces an older one
    const R2 = room('server-2');
    const a = await host(R2), b = await host(R2), c = await host(R2), d = await host(R2);
    ok((await d.next()) === '{"t":"err"}', 'server room: more than --pool-max waiting host connections are refused');
    const m = await dial(R2); ok((await a.next()) === '{"t":"ok"}' && (await m.next()) === '{"t":"ok"}', 'server room: a newer host connection does not replace the older ones');
    // 4. a member that comes while all host connections are busy waits and is matched when the host parks a new one
    const R3 = room('server-3');
    const early = await dial(R3); const late = await host(R3);
    ok((await early.next()) === '{"t":"ok"}' && (await late.next()) === '{"t":"ok"}', 'server room: a member that waits is matched when the host parks a connection');
    // 5. "multi" is only for a listener, and only true
    const e1 = await open(hello('dial', room('x'), { multi: true })); ok((await e1.next()) === '{"t":"err"}', '"multi" with dial is refused');
    const e2 = await open(hello('listen', room('x'), { multi: false })); ok((await e2.next()) === '{"t":"err"}', '"multi":false is refused');
    const e3 = await open(hello('listen', room('x'), { multi: 'yes' })); ok((await e3.next()) === '{"t":"err"}', '"multi" that is not true is refused');
    [a, b, c, d, m, early, late].forEach((x) => x.s.destroy());
    await new Promise((r) => setTimeout(r, 400));
    // 6. a server host may hold more connections than --per-ip (4), up to --server-per-ip (12), a plain address may not
    const many = []; for (let i = 0; i < 3; i++) many.push(await host(room('cap' + i)));   // marks this address as a host
    for (let i = 0; i < 6; i++) many.push(await open(hello('listen', room('plain' + i))));   // 9 open connections in all
    const tenth = await open(hello('listen', room('plain-x'))); const tenthClosed = await Promise.race([tenth.closed, new Promise((r) => setTimeout(() => r(false), 500))]);
    ok(tenthClosed === false, 'a server host may have more than --per-ip connections (up to --server-per-ip)');
    many.push(tenth); many.forEach((x) => x.s.destroy());
  } catch (e) { console.log('FAIL server-room exception ' + e); failed++; }
  await stopRelay(rp);
  // an address that is NOT a host stays at --per-ip
  const rp2 = await startRelay(['--plain', '--port', String(SP), '--per-ip', '4']);
  try {
    const cs = []; for (let i = 0; i < 4; i++) cs.push(await open(hello('listen', room('n' + i))));
    const fifth = await open(hello('listen', room('n5'))); ok(await Promise.race([fifth.closed, new Promise((r) => setTimeout(() => r(false), 800))]), 'an address that is not a host stays at --per-ip');
    cs.forEach((x) => x.s.destroy());
  } catch (e) { console.log('FAIL non-host exception ' + e); failed++; }
  await stopRelay(rp2);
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
  PORT = await freePort();
  const p = await startRelay(['--plain', '--port', String(PORT), '--dial-wait', '1', '--per-ip', '6']);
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
    await serverChecks();
    await tlsCheck();
  } catch (e) { console.log('FAIL exception ' + e); failed++; }
  await stopRelay(p); console.log(failed ? failed + ' check(s) failed' : 'all checks passed'); process.exit(failed ? 1 : 0);
})().catch((e) => { console.log('FAIL ' + e.message); process.exit(1); });
