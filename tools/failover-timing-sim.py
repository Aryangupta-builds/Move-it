#!/usr/bin/env python3
"""Move It, Local Chat server failover: TIMING SIMULATION (Phase 8E, preparation).
Uses the same decision rules as ChatFailover.cs / ChatFailover.kt (the Tracker below is the reference model of them, without signatures and sockets).
It answers two questions for the numbers in the design (lease every 20 s, host counted silent after 60 s, co-admin 1 claims after 90 s, co-admin k after 90 + (k-1)*60 s):
  1. FALSE TAKEOVER: the admin is fine, but leases get lost or arrive late. How often does a co-admin claim anyway?
  2. TAKEOVER TIME: the admin dies. How long until every device follows the new host?
It is a MODEL: links lose a lease with probability p, and a delivered lease arrives 0..J seconds late (J stands in for Doze / battery saver / a sleeping radio).
It does not measure a real phone. The real values of p and J must be measured on the devices (see the end of the output). Run: python3 failover-timing-sim.py
"""
import random, statistics

LEASE_EVERY, LEASE_VALID, TAKEOVER, STEP, HEARD, MAX_JUMP = 20_000, 60_000, 90_000, 60_000, 60_000, 16
LEASE, CLAIM, HANDOVER = "lease", "claim", "handover"

def order(g):  return [g["owner"]] + g["co"]
def rank(g, i): o = order(g); return o.index(i) if i in o else -1
def wait_ms(r): return -1 if r < 1 else TAKEOVER + (r - 1) * STEP
def better(a, b):  # (no, rank, id)
    if a[0] != b[0]: return a[0] > b[0]
    if a[1] != b[1]: return a[1] < b[1]
    return a[2] < b[2]

class Tracker:
    def __init__(self, now): self.cur=None; self.cur_at=now; self.last_seq=-1
    def current(self, g):
        base = g["hostno"]
        return (self.cur["no"], self.cur["host"]) if self.cur and self.cur["no"] > base else (base, g["owner"])
    def offer(self, g, n, now, me):
        # structural check (the real code also verifies the signature)
        if rank(g, n["host"]) < 0 or rank(g, n["by"]) < 0: return "rejected"
        if n["kind"] in (LEASE, CLAIM) and n["by"] != n["host"]: return "rejected"
        if n["kind"] == HANDOVER and n["by"] == n["host"]: return "rejected"
        if n["no"] < 1 or n["seq"] < 0: return "rejected"
        cur_no, cur_id = self.current(g)
        if n["no"] < cur_no: return "stale"
        if n["no"] > cur_no + MAX_JUMP: return "rejected"
        if n["no"] == cur_no:
            if n["host"] == cur_id:
                if n["seq"] <= self.last_seq: return "replay"
                self.last_seq = n["seq"]; self.cur_at = now
                if not self.cur or self.cur["no"] != n["no"]: self.cur = n
                return "refreshed"
            if not better((n["no"], rank(g, n["host"]), n["host"]), (cur_no, rank(g, cur_id), cur_id)): return "stale"
        else:  # higher number
            if n["host"] != cur_id:
                if n["kind"] == HANDOVER:
                    if n["by"] != cur_id: return "stale"
                elif not (cur_id == me or now - self.cur_at >= LEASE_VALID): return "held"
        self.cur = n; self.cur_at = now; self.last_seq = n["seq"]; return "newhost"
    def claim_no(self, g, me, now, anyone_heard):
        r = rank(g, me)
        if r < 1: return 0
        cur_no, cur_id = self.current(g)
        if cur_id == me or anyone_heard: return 0
        if now - self.cur_at < wait_ms(r): return 0
        return cur_no + 1
    def heard(self, now): return now - self.cur_at <= HEARD
    def claimed(self, n, now): self.cur=n; self.cur_at=now; self.last_seq=n["seq"]


G = dict(owner="A", co=["B", "C"], hostno=1)
DEVS = ["A", "B", "C", "M1", "M2", "M3"]

def note(kind, no, host, seq): return dict(kind=kind, no=no, host=host, by=host, seq=seq)

def run(p, J, alive_until, dead=(), horizon=3600, rng=None, connect_s=5):
    """Time is in whole seconds here; the rules (the Tracker) run in milliseconds, so every call passes t * 1000. A lease/claim sent at t reaches each other device with probability 1-p, 0..J seconds later (+connect_s for a note that needs a new connection)."""
    rng = rng or random
    tr = {d: Tracker(0) for d in DEVS}
    inbox = []   # (arrival time, device, note)
    host = "A"; no = 1; seq = 0; claimant = None; first_claim = None; converged = None
    def send(frm, n, t, extra=0):
        for d in DEVS:
            if d == frm or d in dead: continue
            if rng.random() >= p: inbox.append((t + extra + rng.randint(0, J), d, n))
    for t in range(0, horizon):
        a_alive = t < alive_until
        if a_alive and host == "A" and t % 20 == 0:
            seq += 1; n = note(LEASE, no, "A", seq); tr["A"].offer(G, n, t * 1000, "A"); send("A", n, t)
        if host != "A" and t % 20 == 0 and host not in dead:
            seq += 1; n = note(LEASE, no, host, seq); tr[host].offer(G, n, t * 1000, host); send(host, n, t)
        due = [x for x in inbox if x[0] <= t]; inbox[:] = [x for x in inbox if x[0] > t]
        for (_, d, n) in due:
            if d == "A" and not a_alive: continue
            tr[d].offer(G, n, t * 1000, d)
        for co in ("B", "C"):
            if co in dead or co == host: continue
            heard = any(tr[d].heard(t * 1000) for d in DEVS if d != co and d != "A" and d not in dead)
            k = tr[co].claim_no(G, co, t * 1000, heard)
            if k:
                if first_claim is None: first_claim = t
                n = note(CLAIM, k, co, seq + 1000 * k); tr[co].claimed(n, t * 1000); host = co; no = k; claimant = co
                send(co, n, t, extra=connect_s)
        if claimant and converged is None:
            live = [d for d in DEVS if d not in dead and (d != "A" or a_alive)]
            if all(tr[d].current(G)[1] == claimant for d in live if d != claimant): converged = t
        if a_alive and first_claim is not None: return ("false", first_claim, None)   # a claim while the admin is alive
        if not a_alive and converged is not None: return ("ok", first_claim, converged)
    return ("none", first_claim, converged)

def pct(v, q): v = sorted(v); return v[min(len(v) - 1, int(q * len(v)))]

random.seed(8)
print("1) FALSE TAKEOVER: admin stays alive for 1 hour, leases lost with probability p, late by 0..J s")
print("   share of 1-hour runs in which a co-admin claims anyway (200 runs each)")
print("   p(loss)   J=0s    J=15s   J=30s   J=60s")
for p in (0.0, 0.1, 0.3, 0.5, 0.7):
    row = []
    for J in (0, 15, 30, 60):
        bad = sum(run(p, J, 10**9, rng=random)[0] == "false" for _ in range(200))
        row.append("%5.1f%%" % (100 * bad / 200))
    print("   %4d%%    %s" % (int(p * 100), "  ".join(row)))

print()
print("2) TAKEOVER TIME: admin dies at a random moment (seconds from death until every live device follows the new host; 600 runs each, connect 5 s)")
print("   case                       p    J    claimant   to first claim  min/median/p95/max until all follow")
for label, dead in (("co-admin 1 alive", ()), ("co-admin 1 also dead", ("B",))):
    for (p, J) in ((0.0, 0), (0.1, 5), (0.3, 15), (0.5, 30)):
        firsts, alls, who = [], [], {}
        for _ in range(600):
            die = random.randint(200, 260)
            r = run(p, J, die, dead=dead, horizon=die + 600, rng=random)
            if r[0] == "ok": firsts.append(r[1] - die); alls.append(r[2] - die)
            else: who["none"] = who.get("none", 0) + 1
        if alls:
            print("   %-24s %3d%% %3ds   %-9s  %4d..%4d s   %4d / %4d / %4d / %4d s%s" % (label, int(p*100), J, "C" if dead else "B", min(firsts), max(firsts), min(alls), statistics.median(alls), pct(alls, .95), max(alls), ("   (%d runs left out: a co-admin had already claimed before the admin died)" % who["none"]) if who else ""))
print()
print("To measure on the real devices (these two numbers decide whether 20 / 60 / 90 s are right):")
print("  p = share of host leases that never arrive at a phone that sits in the background with the screen off (battery saver on and off, Wi-Fi and mobile data);")
print("  J = how late a lease arrives in the worst case (Doze maintenance windows), and how long a phone needs to notice a dead connection (TCP) and to dial a new host.")
