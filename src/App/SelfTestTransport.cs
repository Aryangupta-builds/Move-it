namespace MoveIt;

// Transport policy checks for "MoveIt.exe --selftest": mode resolution, plan, race winner, backoff, arm/renew/revoke/expire, wording.
// Pure functions only: no sockets, no files, no clock. ChatTransportPolicy.kt follows the same rules and numbers.
public static partial class SelfTest
{
    public static List<Result> RunTransportPolicy()
    {
        var list = new List<Result>();
        void Run(string name, Action body)
        {
            try { body(); list.Add(new Result(name, true, "OK")); }
            catch (Exception ex) { list.Add(new Result(name, false, ex.GetType().Name + ": " + ex.Message)); }
        }
        Run("Chat mode resolution: Local, Global and Auto, armed, off, not allowed, locked", () =>
        {
            foreach (var mode in Enum.GetValues<ChatLinkMode>())
                foreach (var armed in new[] { false, true })
                    foreach (var allowed in new[] { false, true })
                        foreach (var locked in new[] { false, true })
                        {
                            var r = ChatTransportPolicy.Resolve(mode, armed, allowed, locked);
                            var globalOk = armed && allowed && !locked;
                            Need(r.AllowLocal, "local is always allowed");
                            Need(r.AllowGlobal == (mode != ChatLinkMode.Local && globalOk), "global only when armed, allowed, unlocked and not Local mode");
                            Need(!r.AllowGlobal || !(mode == ChatLinkMode.Local), "Local mode never uses the internet");
                            Need(r.GlobalFirst == (mode == ChatLinkMode.Global && globalOk), "only Global mode leads with the internet");
                        }
            var off = ChatTransportPolicy.Resolve(ChatLinkMode.Auto, false, true, false);
            Need(!off.AllowGlobal && off.AllowLocal, "Auto never arms Global: while off it is Local");
        });
        Run("Chat connect plan: head start, stagger, timeouts, last winner first", () =>
        {
            var auto = ChatTransportPolicy.Resolve(ChatLinkMode.Auto, true, true, false);
            var p = ChatTransportPolicy.Plan(auto, true, true, true);
            Need(p.Count == 3 && p[0].Kind == ChatTransportKind.Local && p[0].StartDelayMs == 0 && p[0].TimeoutMs == 1500, "local first, 1500 ms");
            Need(p[1].Kind == ChatTransportKind.Remote && p[1].StartDelayMs == 300 && p[1].TimeoutMs == 4000, "remote after 300 ms head start, 4000 ms");
            Need(p[2].Kind == ChatTransportKind.Relay && p[2].StartDelayMs == 550 && p[2].TimeoutMs == 8000, "relay 250 ms later, 8000 ms");
            Need(p.All(a => a.StartDelayMs + a.TimeoutMs <= ChatTransportPolicy.ConnectCapMs), "nothing outlives the 10 s cap");
            var off = ChatTransportPolicy.Resolve(ChatLinkMode.Auto, false, true, false);
            var q = ChatTransportPolicy.Plan(off, true, true, true);
            Need(q.Count == 1 && q[0].Kind == ChatTransportKind.Local, "Global off: no remote and no relay attempt at all");
            var g = ChatTransportPolicy.Resolve(ChatLinkMode.Global, true, true, false);
            var gp = ChatTransportPolicy.Plan(g, true, true, true);
            Need(gp[0].Kind == ChatTransportKind.Remote && gp[^1].Kind == ChatTransportKind.Local, "Global mode: internet first, local as the safety net");
            var lw = ChatTransportPolicy.Plan(auto, true, true, true, ChatTransportKind.Relay);
            Need(lw[0].Kind == ChatTransportKind.Relay && lw[0].StartDelayMs == 0, "the transport that won last time starts first");
            Need(ChatTransportPolicy.Plan(ChatTransportPolicy.Resolve(ChatLinkMode.Local, true, true, false), false, true, true).Count == 0, "Local mode with no local address: no internet fallback");
        });
        Run("Chat connect goal: GlobalOnly never dials Local, LocalOnly never dials Global, Any unchanged", () =>
        {
            var g = ChatTransportPolicy.Resolve(ChatLinkMode.Global, true, true, false);
            foreach (var last in new[] { ChatTransportKind.Local, ChatTransportKind.None })
            {
                var gp = ChatTransportPolicy.PlanForGoal(ChatConnectGoal.GlobalOnly, g, true, true, true, last);
                Need(gp.Count == 2 && gp.All(a => a.Kind != ChatTransportKind.Local), "GlobalOnly: no Local, even when Local won last time");
                Need(gp[0].Kind == ChatTransportKind.Remote && gp[0].StartDelayMs == 0 && gp[1].Kind == ChatTransportKind.Relay, "GlobalOnly: Remote first at 0 ms, then Relay");
            }
            var rl = ChatTransportPolicy.PlanForGoal(ChatConnectGoal.GlobalOnly, g, true, true, true, ChatTransportKind.Relay);
            Need(rl[0].Kind == ChatTransportKind.Relay && rl[0].StartDelayMs == 0 && rl[1].Kind == ChatTransportKind.Remote, "GlobalOnly: the relay leads only when it won last time");
            var offRes = ChatTransportPolicy.Resolve(ChatLinkMode.Global, false, true, false);
            Need(ChatTransportPolicy.PlanForGoal(ChatConnectGoal.GlobalOnly, offRes, true, false, false, ChatTransportKind.None).Count == 0, "GlobalOnly with only a local address and Global not allowed: no plan");
            Need(ChatTransportPolicy.PlanForGoal(ChatConnectGoal.GlobalOnly, offRes, true, true, true, ChatTransportKind.Remote).Count == 0, "GlobalOnly: Global not allowed means no plan, whatever was last used");
            Need(ChatTransportPolicy.PlanForGoal(ChatConnectGoal.GlobalOnly, g, true, false, false, ChatTransportKind.Local).Count == 0, "GlobalOnly with no remote address and no relay: no plan");
            foreach (var res in new[] { g, ChatTransportPolicy.Resolve(ChatLinkMode.Auto, true, true, false), offRes })
                foreach (var last in new[] { ChatTransportKind.None, ChatTransportKind.Remote, ChatTransportKind.Relay })
                {
                    var lp = ChatTransportPolicy.PlanForGoal(ChatConnectGoal.LocalOnly, res, true, true, true, last);
                    Need(lp.Count == 1 && lp[0].Kind == ChatTransportKind.Local && lp[0].StartDelayMs == 0 && lp[0].TimeoutMs == 1500, "LocalOnly: only Local, even when Global is armed");
                }
            Need(ChatTransportPolicy.PlanForGoal(ChatConnectGoal.LocalOnly, g, false, true, true).Count == 0, "LocalOnly with no local address: no plan");
            var any = ChatTransportPolicy.Resolve(ChatLinkMode.Auto, true, true, false);
            var a1 = ChatTransportPolicy.Plan(any, true, true, true, ChatTransportKind.Relay); var a2 = ChatTransportPolicy.PlanForGoal(ChatConnectGoal.Any, any, true, true, true, ChatTransportKind.Relay);
            Need(a1.SequenceEqual(a2), "Any is exactly Plan()");
            var a3 = ChatTransportPolicy.Plan(g, true, true, true, ChatTransportKind.Local);
            Need(a3[0].Kind == ChatTransportKind.Local, "Any keeps the old behaviour: the last winner starts first (this is why a swap needs a goal)");
        });
        Run("Chat Global setup sheet: all or nothing, a failed save leaves Global off and the device not allowed", () =>
        {
            const string peer = "selftest-peer-1", other = "selftest-peer-2", addr = "203.0.113.5:50621", relay = "relay.example.com:50622";
            var saves = 0;
            using (ChatRemote.TestSandbox(_ => saves++))
            {
                ChatRemote.ArmWithSetup(peer, addr, relay, true, 15);
                Need(ChatRemote.Enabled && ChatRemote.Allows(peer) && ChatRemote.Relay == relay && ChatRemote.RememberSetup && saves == 1, "success: armed, allowed, relay set, remembered, saved once");
                Need(!ChatRemote.FilesAllowed && !ChatRemote.Upnp, "files over Global and UPnP are off after the arm");
                var until = ChatRemote.ArmState.UntilMs;
                ChatRemote.ArmWithSetup(other, addr, "", false);   // armed already: adds a device, keeps the same end time
                Need(ChatRemote.Allows(other) && ChatRemote.ArmState.UntilMs == until && !ChatRemote.RememberSetup, "second Save while armed keeps the end time");
            }
            using (ChatRemote.TestSandbox(_ => throw new IOException("save failed")))
            {
                var threw = false;
                try { ChatRemote.ArmWithSetup(peer, addr, relay, true, 15); } catch (IOException) { threw = true; }
                Need(threw, "the save error is reported");
                Need(!ChatRemote.Enabled && !ChatRemote.Allows(peer) && ChatRemote.Relay.Length == 0 && !ChatRemote.RememberSetup && ChatRemote.KnownSetup(peer) == ("", ""), "after the error: Global off, device not allowed, nothing remembered");
            }
            var fail = false;
            using (ChatRemote.TestSandbox(_ => { if (fail) throw new IOException("save failed"); }))
            {
                ChatRemote.ArmWithSetup(peer, addr, relay, false, 15);
                var until = ChatRemote.ArmState.UntilMs; fail = true;
                var threw = false;
                try { ChatRemote.ArmWithSetup(other, "203.0.113.9:50621", "", true); } catch (IOException) { threw = true; }
                Need(threw && ChatRemote.Enabled && ChatRemote.Allows(peer) && !ChatRemote.Allows(other) && ChatRemote.ArmState.UntilMs == until && !ChatRemote.RememberSetup, "a failed second Save leaves exactly what the first Save applied");
                var bad = false;
                try { ChatRemote.ArmWithSetup(other, "not a valid address", "", false); } catch (InvalidOperationException) { bad = true; }
                Need(bad && !ChatRemote.Allows(other), "a bad address is refused before anything changes");
            }
        });
        Run("Updater trust: an unsigned file is refused, nothing is trusted without a pinned publisher", () =>
        {
            var f = Path.Combine(Path.GetTempPath(), "moveit-selftest-" + Guid.NewGuid().ToString("N") + ".exe");
            File.WriteAllText(f, "not a program");
            try
            {
                Need(Authenticode.Check(f, "CN=Example Publisher, O=Example, C=US") == Authenticode.Verdict.Unsigned, "an unsigned file is refused");
                Need(Authenticode.Check(f, "") == Authenticode.Verdict.NotPinned, "no pinned publisher: nothing is trusted");
                var refused = false;
                try { Authenticode.Require(f, "CN=Example Publisher, O=Example, C=US"); } catch (InvalidOperationException ex) { refused = ex.Message.Contains("not signed"); }
                Need(refused, "Require throws a clear message for an unsigned file");
            }
            finally { try { File.Delete(f); } catch { } }
            Need(Authenticode.SignerMatches("CN=Example Publisher, O=Example, C=US", "cn=example publisher, o=example, c=us"), "the pinned subject matches, ignoring case");
            Need(!Authenticode.SignerMatches("CN=Someone Else", "CN=Example Publisher") && !Authenticode.SignerMatches("CN=Example Publisher", ""), "another publisher or an empty pin never matches");
        });
        Run("Chat race: first authenticated session wins, ties go to Local", () =>
        {
            var w = ChatTransportPolicy.PickWinner(new[] { new ChatRaceResult(ChatTransportKind.Remote, 900, true), new ChatRaceResult(ChatTransportKind.Local, 1200, true), new ChatRaceResult(ChatTransportKind.Relay, 400, false) });
            Need(w?.Kind == ChatTransportKind.Remote, "earliest AUTHENTICATED wins; a faster unauthenticated one never does");
            var t = ChatTransportPolicy.PickWinner(new[] { new ChatRaceResult(ChatTransportKind.Relay, 500, true), new ChatRaceResult(ChatTransportKind.Local, 500, true) });
            Need(t?.Kind == ChatTransportKind.Local, "tie: Local");
            Need(ChatTransportPolicy.PickWinner(new[] { new ChatRaceResult(ChatTransportKind.Local, 1, false) }) == null, "no authenticated session: no winner");
            Need(ChatTransportPolicy.ShouldReturnToLocal(ChatLinkMode.Auto, ChatTransportKind.Relay, true), "Auto returns to Local when it is reachable");
            Need(!ChatTransportPolicy.ShouldReturnToLocal(ChatLinkMode.Global, ChatTransportKind.Relay, true), "Global mode stays Global");
        });
        Run("Chat reconnect schedule: fast while the page is open, conservative when closed", () =>
        {
            var open = new[] { 1, 2, 3, 4, 5, 6, 7, 20 }.Select(f => ChatTransportPolicy.ReconnectDelayMs(f, true, 0.5)).ToArray();
            Need(open.SequenceEqual(new[] { 1000, 2000, 4000, 8000, 15_000, 30_000, 30_000, 30_000 }), "1, 2, 4, 8, 15, 30 s then capped");
            Need(ChatTransportPolicy.ReconnectDelayMs(1, true, 0) == 900 && ChatTransportPolicy.ReconnectDelayMs(1, true, 1) == 1100, "jitter is +-10 %");
            var closed = new[] { 1, 2, 3, 8 }.Select(f => ChatTransportPolicy.ReconnectDelayMs(f, false, 0.5)).ToArray();
            Need(closed.SequenceEqual(new[] { 15_000, 30_000, 60_000, 300_000 }), "closed page: 15 s growing to 5 min");
        });
        Run("Chat Global arming: arm, countdown, expire keeps peers, revoke forgets them, renew", () =>
        {
            long now = 1_000_000;
            var a = ChatTransportPolicy.Arm(now, 60);
            Need(ChatTransportPolicy.IsArmed(a, now) && ChatTransportPolicy.MinutesLeft(a, now) == 60, "armed for 60 minutes");
            Need(ChatTransportPolicy.CountdownText(a, now + 2 * 60_000) == "Global on · 58 min left", "countdown text");
            Need(!ChatTransportPolicy.IsArmed(a, now + 60 * 60_000), "expired exactly at the end");
            Need(ChatTransportPolicy.Expire(a, now + 61 * 60_000) == ChatTransportPolicy.Revoke() && !ChatTransportPolicy.ExpiryForgetsPeers, "expiry turns it off but keeps peers");
            Need(ChatTransportPolicy.RevokeForgetsPeers, "revoke forgets peers and relay");
            var r = ChatTransportPolicy.Renew(now + 61 * 60_000, 60);
            Need(ChatTransportPolicy.IsArmed(r, now + 62 * 60_000), "renew is one explicit step");
            Need(ChatTransportPolicy.DefaultArmMinutes == 60, "default duration unchanged");
        });
        Run("Chat link wording is honest", () =>
        {
            Need(ChatTransportPolicy.StatusText(true, false, ChatTransportKind.Local, "Wi-Fi", false) == "Local · Wi-Fi", "local");
            Need(ChatTransportPolicy.StatusText(true, false, ChatTransportKind.Relay, "", true) == "Global · via relay", "relay");
            Need(ChatTransportPolicy.StatusText(true, false, ChatTransportKind.Remote, "", false) == "Global · direct", "direct");
            Need(ChatTransportPolicy.StatusText(false, true, ChatTransportKind.None, "", false) == "Connecting...", "connecting");
            Need(ChatTransportPolicy.StatusText(false, false, ChatTransportKind.None, "", false) == "Offline", "never connected without a session");
        });
        Run("Chat modes: saved names, the one-tap swap target, the Local probe and the notes", () =>
        {
            foreach (var m in Enum.GetValues<ChatLinkMode>()) Need(ChatTransportPolicy.ParseMode(ChatTransportPolicy.ModeName(m)) == m, "a mode survives being saved and read");
            Need(ChatTransportPolicy.ParseMode(null) == ChatLinkMode.Auto && ChatTransportPolicy.ParseMode("???") == ChatLinkMode.Auto, "unknown or damaged means Auto (which cannot arm anything)");
            Need(ChatTransportPolicy.SwapTarget(ChatLinkMode.Auto, ChatTransportKind.Local) == ChatLinkMode.Global, "on Local the tap goes to Global");
            Need(ChatTransportPolicy.SwapTarget(ChatLinkMode.Auto, ChatTransportKind.Relay) == ChatLinkMode.Local && ChatTransportPolicy.SwapTarget(ChatLinkMode.Global, ChatTransportKind.Remote) == ChatLinkMode.Local, "on Global the tap goes to Local");
            Need(ChatTransportPolicy.SwapTarget(ChatLinkMode.Global, ChatTransportKind.None) == ChatLinkMode.Local && ChatTransportPolicy.SwapTarget(ChatLinkMode.Local, ChatTransportKind.None) == ChatLinkMode.Global, "offline: the other side of the mode");
            Need(ChatTransportPolicy.ShouldProbeLocal(ChatLinkMode.Auto, ChatTransportKind.Relay, 10_000, false), "Auto on Global looks for Local every 10 s");
            Need(!ChatTransportPolicy.ShouldProbeLocal(ChatLinkMode.Auto, ChatTransportKind.Relay, 9_999, false) && ChatTransportPolicy.ShouldProbeLocal(ChatLinkMode.Auto, ChatTransportKind.Remote, 0, true), "not earlier, but at once after a network change");
            Need(!ChatTransportPolicy.ShouldProbeLocal(ChatLinkMode.Global, ChatTransportKind.Relay, 99_999, true) && !ChatTransportPolicy.ShouldProbeLocal(ChatLinkMode.Auto, ChatTransportKind.Local, 99_999, true), "Global mode stays Global; a Local link is not probed");
            Need(ChatTransportPolicy.ChangeNote(ChatTransportKind.Local, ChatTransportKind.Relay) == "Switched to Global" && ChatTransportPolicy.ChangeNote(ChatTransportKind.Remote, ChatTransportKind.Local) == "Switched to Local", "a note when Local and Global change places");
            Need(ChatTransportPolicy.ChangeNote(ChatTransportKind.None, ChatTransportKind.Local) == null && ChatTransportPolicy.ChangeNote(ChatTransportKind.Remote, ChatTransportKind.Relay) == null && ChatTransportPolicy.ChangeNote(ChatTransportKind.Local, ChatTransportKind.Local) == null, "no note for a first connect, Remote <-> Relay or no change");
            Need(ChatTransportPolicy.QueuedReason(false, true, false, true) == "Global is off. Messages wait." && ChatTransportPolicy.QueuedReason(true, false, false, true).Contains("not allowed") && ChatTransportPolicy.QueuedReason(true, true, true, true).StartsWith("Locked"), "the reason is in plain words");
        });
        Run("Chat saved setup is sealed: the address is never plain text on disk", () =>
        {
            if (!ChatVault.Available) return;   // no key in this environment: nothing is ever written either
            var dir = Path.Combine(Path.GetTempPath(), "moveit-selftest-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(dir);
                var file = Path.Combine(dir, "remote.json");
                const string json = "{\"Remember\":true,\"Saved\":{\"peer1\":\"203.0.113.5:50621\"},\"SavedRelay\":\"relay.example.com:50622\",\"Modes\":{\"peer1\":\"global\"},\"Last\":{\"peer1\":\"relay\"}}";
                ChatVault.WriteText(file, "remote", "state", json);
                var raw = File.ReadAllText(file);
                Need(!raw.Contains("203.0.113.5") && !raw.Contains("relay.example.com") && !raw.Contains("global"), "address, relay, mode and last transport are not readable in the file");
                Need(ChatVault.ReadText(file, "remote", "state", out var legacy) == json && !legacy, "it opens again with the same key");
                var bytes = File.ReadAllBytes(file); bytes[^3] ^= 0x01; File.WriteAllBytes(file, bytes);
                var changed = false;
                try { changed = ChatVault.ReadText(file, "remote", "state", out _) == json; } catch { }
                Need(!changed, "a changed file does not open");
            }
            finally { try { Directory.Delete(dir, true); } catch { } }
        });
        return list;
    }
}
