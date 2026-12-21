using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MoveIt;

// Protocol and crypto checks for "MoveIt.exe --selftest" (not part of the on-screen self-check: they open loopback servers).
// The fixed values were computed by an independent implementation of the same rules the Android files follow
// (ChatCrypto.kt, ChatGroupKeys.kt, P2pCrypto.kt). If one changes, old phones can no longer talk to this build.
public static partial class SelfTest
{
    public static async Task<List<Result>> RunProtocol(CancellationToken ct)
    {
        var list = new List<Result>();
        async Task Run(string name, Func<Task> body)
        {
            try { await body(); list.Add(new Result(name, true, "OK")); }
            catch (Exception ex) { list.Add(new Result(name, false, ex.GetType().Name + ": " + ex.Message)); }
        }
        await Run("Store edition gating and updater publisher rules", () => { var d = Path.Combine(Path.GetTempPath(), "moveit-st-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(d); try { StoreAndSignerCheck(d); } finally { try { Directory.Delete(d, true); } catch { } } return Task.CompletedTask; });
        await Run("Chat keys and frames match the fixed vectors", () => { ChatVectors(); return Task.CompletedTask; });
        await Run("Group message encryption matches the fixed vector", () => { Need(ChatGroupKeys.SelfTest(), "group vector"); return Task.CompletedTask; });
        await Run("MIP4 keys, round trip, wrong code and tampering", () => Mip4Check(ct));
        await Run("Web upload encryption, wrong code and tampering", () => WebEncCheck(ct));
        await Run("LinkShare token and Range edge cases", () => LinkRanges(ct));
        await Run("LinkShare password lockout", () => LinkLockout(ct));
        await Run("Web Chat routes, address scope and length limits", () => WebChatCheck(ct));
        await Run("Clipboard sync frames, limits, magic bytes and capability", () => { ClipCheck(); return Task.CompletedTask; });
        list.AddRange(RunTransportPolicy());
        return list;
    }

    static void ClipCheck()
    {
        Need(ChatEngine.Caps.Contains("clip1"), "clip1 is advertised");
        JsonElement Frame(object o) => JsonDocument.Parse(JsonSerializer.Serialize(o)).RootElement;
        ClipItem? Feed(IEnumerable<object> frames, ClipWire.Assembler a, out string? why)
        {
            ClipItem? done = null; why = null;
            foreach (var f in frames) { why = a.Accept("peer", Frame(f), out var d); if (why != null) return null; if (d != null) done = d; }
            return done;
        }
        // text round trip (UTF-8 with non-Latin characters)
        var txt = Encoding.UTF8.GetBytes("Hello \u0928\u092E\u0938\u094D\u0924\u0947 \u2713");
        Need(ClipWire.Frames("t1", "text", txt, out var tf) == null && tf.Count == 1, "text frames");
        var got = Feed(tf, new ClipWire.Assembler(), out var why);
        Need(got != null && why == null && got.IsText && got.Data.SequenceEqual(txt), "text round trip");
        // text limits: exactly 32 KB passes, one byte more is refused before anything is sent; invalid UTF-8 is refused
        Need(ClipWire.Frames("t2", "text", new byte[ClipWire.MaxText].Select(_ => (byte)'a').ToArray(), out _) == null, "32 KB text allowed");
        Need(ClipWire.Frames("t3", "text", new byte[ClipWire.MaxText + 1].Select(_ => (byte)'a').ToArray(), out _) != null, "32 KB + 1 refused");
        Need(ClipWire.Frames("t4", "text", new byte[] { 0xFF, 0xFE }, out _) != null, "invalid UTF-8 refused");
        Need(ClipWire.Frames("t5", "text", Array.Empty<byte>(), out _) != null, "empty refused");
        // a received text frame that claims more than 32 KB is refused
        Need(new ClipWire.Assembler().Accept("p", Frame(new { t = "clip", id = "x", k = "text", n = 1, i = 0, sz = ClipWire.MaxText + 1, d = "QQ==" }), out _) == "size", "oversize text claim");
        // a picture in many chunks: PNG header + filler, reassembled byte for byte
        var png = new byte[ClipWire.ChunkRaw * 2 + 123]; new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }.CopyTo(png, 0); for (int i = 8; i < png.Length; i++) png[i] = (byte)(i * 7);
        Need(ClipWire.Frames("p1", "png", png, out var pf) == null && pf.Count == 3, "png chunks");
        foreach (var f in pf) Need(JsonSerializer.Serialize(f).Length + 200 < 131072 / 1, "a frame stays far under the 128 KB line limit");
        var pgot = Feed(pf, new ClipWire.Assembler(), out why);
        Need(pgot != null && pgot.Kind == "png" && pgot.Data.SequenceEqual(png), "png round trip");
        // JPEG magic ok; wrong magic, wrong kind and over 5 MB are refused
        var jpg = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4 };
        Need(ClipWire.Frames("j1", "jpg", jpg, out var jf) == null && Feed(jf, new ClipWire.Assembler(), out _)?.Kind == "jpg", "jpeg round trip");
        Need(ClipWire.Frames("j2", "png", jpg, out _) != null, "jpeg bytes labelled png refused");
        Need(ClipWire.Frames("j3", "jpg", new byte[100], out _) != null, "no magic refused");
        var big = new byte[ClipWire.MaxImage + 1]; png.AsSpan(0, 8).CopyTo(big);
        Need(ClipWire.Frames("b1", "png", big, out _) != null, "over 5 MB refused");
        Need(ClipWire.Frames("g1", "gif", jpg, out _) != null, "gif refused");
        // a receiver also checks the magic bytes of what ARRIVED (a sender that lied about the kind)
        var fake = new byte[200];         var a2 = new ClipWire.Assembler(); string? w2 = null; ClipItem? d2 = null;
        foreach (var f in new[] { new { t = "clip", id = "z", k = "png", n = 1, i = 0, sz = fake.Length, d = Convert.ToBase64String(fake) } }) w2 = a2.Accept("p", Frame(f), out d2);
        Need(w2 == "type" && d2 == null, "picture without PNG magic refused on arrival");
        // order: a missing chunk, a repeated chunk and a chunk of another item reset the transfer and nothing is delivered
        var fr = pf.Select(f => Frame(f)).ToList();
        var a3 = new ClipWire.Assembler();
        Need(a3.Accept("p", fr[0], out _) == null, "first chunk");
        Need(a3.Accept("p", fr[2], out var d3) == "order" && d3 == null, "skipped chunk refused");
        Need(a3.Accept("p", fr[1], out _) == "order", "dropped transfer cannot continue");
        var a4 = new ClipWire.Assembler(); a4.Accept("p", fr[0], out _);
        Need(a4.Accept("p", fr[0], out _) == null, "a new first chunk simply restarts");
        // more bytes than announced are refused
        Need(new ClipWire.Assembler().Accept("p", Frame(new { t = "clip", id = "y", k = "png", n = 2, i = 0, sz = 10, d = Convert.ToBase64String(new byte[50]) }), out _) == "size", "more data than announced");
        // text never arrives in several chunks
        Need(new ClipWire.Assembler().Accept("p", Frame(new { t = "clip", id = "q", k = "text", n = 2, i = 0, sz = 5, d = "aGVsbG8=" }), out _) == "order", "multi-chunk text refused");
        // capability gating: an older peer that never says clip1 gets nothing (the engine checks PeerHas / PeerCaps; the frame names are not part of the old protocol)
        Need(ClipWire.Cap == "clip1", "capability token");
    }

    static void Need(bool ok, string what) { if (!ok) throw new InvalidOperationException("failed: " + what); }
    static byte[] Count32() => Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();

    static void ChatVectors()
    {
        var (c2s, s2c) = ChatCrypto.DeriveKeys(Count32(), "cli", "srv", "n1", "n2", "ec", "es");
        Need(Convert.ToHexString(c2s) == "005A1C79E44B098BA5305B5F8F345B2F922EEE22C2D87FF1395128F68F4AAFB3", "client key");
        Need(Convert.ToHexString(s2c) == "9609FC237E45F42899048CE90EA82A6F8767E77300A4025107E5D3D85D5DC532", "server key");
        var client = new ChatCrypto.Channel(c2s, s2c, true);
        var frame = client.Seal(Encoding.UTF8.GetBytes("hello"));
        Need(frame == "r4ZQ0EcRWmRsqLLOkXL_ApqyN7bn", "frame bytes");
        var server = new ChatCrypto.Channel(s2c, c2s, false);
        var bad = ChatId.Unb64(frame); bad[0] ^= 1;
        Refused(() => server.Open(ChatId.B64(bad)), "changed frame");
        Refused(() => new ChatCrypto.Channel(c2s, c2s, true).Open(frame), "frame reflected to its sender");
        Need(Encoding.UTF8.GetString(server.Open(frame)) == "hello", "round trip");
        Refused(() => server.Open(frame), "replayed frame");
    }

    static void Refused(Action a, string what)
    {
        try { a(); } catch (CryptographicException) { return; }
        throw new InvalidOperationException("accepted: " + what);
    }

    static async Task MustFail(Stream s, CancellationToken ct, string what)
    {
        try { await s.ReadExactlyAsync(new byte[1], ct); } catch (IOException) { return; }
        throw new InvalidOperationException("accepted: " + what);
    }

    static ECDiffieHellman Private(string pkcs8)
    {
        var k = ECDiffieHellman.Create();
        k.ImportPkcs8PrivateKey(Convert.FromBase64String(pkcs8), out _);
        return k;
    }

    static async Task Mip4Check(CancellationToken ct)
    {
        using var a = Private("MIGHAgEAMBMGByqGSM49AgEGCCqGSM49AwEHBG0wawIBAQQgBRs9yWeFgb7+xMsHdBlqt7/gqLQN2g8ptIc7t6vDTMWhRANCAARol6KYVMtXT5m6bTCo6vqYGLLoKS30He4FWSjxPhEmw1lxaQePhEByBt5sHi91UCAPrKprmKIPiPhwAjT6GGXm");
        using var b = Private("MIGHAgEAMBMGByqGSM49AgEGCCqGSM49AwEHBG0wawIBAQQgQN10O1uCieTvZjBHdqpMu9QNfQ4VtaBAV2ErGc88lwehRANCAASVwCJQPR2hOKV/N4Umyr+DVRDg1eDdzdRqoy+JTDKJBk43HpvH5t02tbrx2AZjtYs3fzVp4Hv5yivEdhaQNWsx");
        var s = Mip4.Derive(a, Convert.FromBase64String("MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAElcAiUD0doTilfzeFJsq/g1UQ4NXg3c3UaqMviUwyiQZONx6bx+bdNrW68dgGY7WLN381aeB7+corxHYWkDVrMQ=="), true);
        var r = Mip4.Derive(b, Convert.FromBase64String("MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEaJeimFTLV0+Zum0wqOr6mBiy6Ckt9B3uBVko8T4RJsNZcWkHj4RAcgbebB4vdVAgD6yqa5iiD4j4cAI0+hhl5g=="), false);
        Need(Convert.ToHexString(s.send) == "72AE270218007539A54D00C8536C491FE2691363B8DFAAA9BEA486B92FA19595" && Convert.ToHexString(s.recv) == "F9BA227F31A88DD41865577E2E3D46282493397B52AA52F9B95248C2267AE1F3", "keys");
        Need(s.code == "8627" && r.code == s.code, "check code");
        var payload = RandomNumberGenerator.GetBytes(40_000);   // more than two records
        var wire = new MemoryStream();
        using (var w = new Mip4Stream(wire, s.send, s.recv)) { await w.WriteAsync(payload, ct); await w.FlushAsync(ct); }
        var bytes = wire.ToArray();
        var got = new byte[payload.Length];
        using (var rd = new Mip4Stream(new MemoryStream(bytes), r.send, r.recv)) await rd.ReadExactlyAsync(got, ct);
        Need(got.AsSpan().SequenceEqual(payload), "round trip");
        using (var wrong = new Mip4Stream(new MemoryStream(bytes), r.recv, r.send)) await MustFail(wrong, ct, "wrong key");
        bytes[10] ^= 1;
        using var changed = new Mip4Stream(new MemoryStream(bytes), r.send, r.recv);
        await MustFail(changed, ct, "changed record");
    }

    static async Task WebEncCheck(CancellationToken ct)
    {
        Need(Convert.ToHexString(WebEnc.ConnKey(Count32(), Enumerable.Repeat((byte)9, 16).ToArray())) == "72C758FF3F4607FEEADB3F8827CA94A8D5B908B500B387FBEFC47ECC2B61AE11", "connection key vector");
        using var phone = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var pub = phone.ExportSubjectPublicKeyInfo();
        var (srvPub, _, key) = WebEnc.Accept(pub, "123456");
        using var other = ECDiffieHellman.Create();
        other.ImportSubjectPublicKeyInfo(srvPub, out _);
        var secret = phone.DeriveRawSecretAgreement(other.PublicKey);
        byte[] PhoneKey(string code) => SHA256.HashData(Encoding.UTF8.GetBytes("MOVEIT-WEB s2r" + code).Concat(secret).Concat(pub).Concat(srvPub).ToArray());
        Need(PhoneKey("123456").AsSpan().SequenceEqual(key), "both sides get the same key");

        var plain = Encoding.UTF8.GetBytes("hello from the phone");
        var rec = new byte[4 + plain.Length + 16];
        BinaryPrimitives.WriteInt32BigEndian(rec, plain.Length + 16);
        using (var g = new AesGcm(PhoneKey("123456"), 16)) g.Encrypt(new byte[12], plain, rec.AsSpan(4, plain.Length), rec.AsSpan(4 + plain.Length));
        WebDecStream Open(byte[] k) => new(new MemoryStream(rec), Array.Empty<byte>(), 0, 0, k);
        var got = new byte[plain.Length];
        using (var ok = Open(key)) await ok.ReadExactlyAsync(got, ct);
        Need(got.AsSpan().SequenceEqual(plain), "round trip");
        using (var wrong = Open(PhoneKey("000000"))) await MustFail(wrong, ct, "wrong code");
        rec[5] ^= 1;
        using var changed = Open(key);
        await MustFail(changed, ct, "changed record");
    }

    // a share of one 100-byte temporary file on 127.0.0.1
    static async Task WithShare(string password, Func<HttpClient, string, Task> body)
    {
        var file = Path.Combine(Path.GetTempPath(), "MoveIt-selftest-" + Guid.NewGuid().ToString("N") + ".bin");
        File.WriteAllBytes(file, Enumerable.Range(0, 100).Select(i => (byte)i).ToArray());
        var share = new LinkShare(new[] { new ShareItem { Path = file, Rel = "a.bin", Size = 100 } }, "selftest", password, TimeSpan.FromMinutes(5));
        try
        {
            share.Start();
            using var http = new HttpClient(new HttpClientHandler { UseCookies = false, UseProxy = false }) { Timeout = TimeSpan.FromSeconds(15) };
            await body(http, $"http://127.0.0.1:{share.Port}/s/{share.Token}");
        }
        finally { share.Stop(); try { File.Delete(file); } catch { } }
    }

    static Task LinkRanges(CancellationToken ct) => WithShare("", async (http, url) =>
    {
        var wrong = url[..^1] + (url[^1] == 'A' ? "B" : "A");
        using (var r = await http.GetAsync(wrong + "/f/0", ct)) Need((int)r.StatusCode == 404, "wrong token");
        async Task Case(string range, int status, int length = -1, int first = 0, string? ifRange = null, int alsoOk = -1)
        {
            using var q = new HttpRequestMessage(HttpMethod.Get, url + "/f/0");
            q.Headers.TryAddWithoutValidation("Range", range);
            if (ifRange != null) q.Headers.TryAddWithoutValidation("If-Range", ifRange);
            using var r = await http.SendAsync(q, ct);
            Need((int)r.StatusCode == status || (int)r.StatusCode == alsoOk, range + " gave " + (int)r.StatusCode);
            if (length < 0) return;
            var b = await r.Content.ReadAsByteArrayAsync(ct);
            Need(b.Length == length && b[0] == first, range + " bytes");
        }
        await Case("bytes=10-19", 206, 10, 10);
        await Case("bytes=-5", 206, 5, 95);
        await Case("bytes=90-", 206, 10, 90);
        await Case("bytes=0-999", 206, 100);
        await Case("bytes=10-19", 200, 100, 0, "\"old\"");
        // a range that is well formed but cannot be served: our own 416
        foreach (var bad in new[] { "bytes=100-", "bytes=5-2" }) await Case(bad, 416);
        // a header that is not a valid range at all: refused either by our code (416) or already by the Windows HTTP server (400); never served as a file
        foreach (var bad in new[] { "bytes=a-b", "bytes=-", "bytes=0-1,3-4", "items=0-1" }) await Case(bad, 416, alsoOk: 400);
    });

    static Task LinkLockout(CancellationToken ct) => WithShare("right", async (http, url) =>
    {
        async Task<(int code, bool cookie)> Login(string pw)
        {
            using var r = await http.PostAsync(url + "/login", new StringContent("p=" + pw), ct);
            return ((int)r.StatusCode, r.Headers.Contains("Set-Cookie"));
        }
        using (var r = await http.GetAsync(url + "/f/0", ct)) Need((await r.Content.ReadAsByteArrayAsync(ct)).Length != 100, "file without password");
        var ok = await Login("right"); Need(ok.code == 200 && ok.cookie, "right password");
        for (int i = 0; i < ShareGuard.PasswordTries; i++) { var no = await Login("no" + i); Need(no.code == 401 && !no.cookie, "wrong password " + i); }
        var locked = await Login("right"); Need(locked.code == 429 && !locked.cookie, "locked after too many wrong tries");
    });

    static async Task WebChatCheck(CancellationToken ct)
    {
        foreach (var (ip, allowed) in new[] { ("127.0.0.1", true), ("10.1.2.3", true), ("172.31.0.1", true), ("192.168.1.5", true), ("169.254.1.1", true),
                                              ("::ffff:192.168.1.5", true), ("8.8.8.8", false), ("172.32.0.1", false), ("2001:4860::1", false) })
            Need(WebChat.Local(IPAddress.Parse(ip)) == allowed, "address " + ip);
        Need(!WebChat.Running, "Web Chat already running");
        try
        {
            var url = WebChat.Start(IPAddress.Loopback);
            Need(WebChat.Start(IPAddress.Loopback) == url, "second start");
            using var http = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(15) };
            async Task<(int code, string body)> Send(HttpMethod m, string u, byte[]? body = null)
            {
                using var q = new HttpRequestMessage(m, u);
                if (body != null) q.Content = new ByteArrayContent(body);
                using var r = await http.SendAsync(q, ct);
                return ((int)r.StatusCode, await r.Content.ReadAsStringAsync(ct));
            }
            // messages are encrypted with the key in the link: the test seals what it sends and opens what it gets, like the page does
            byte[] Sealed(string text) => WebChat.Seal("m>", Encoding.UTF8.GetBytes(text));
            string Opened(string body) => Encoding.UTF8.GetString(WebChat.Open("s>", Convert.FromBase64String(body), false) ?? throw new Exception("the answer is not sealed with the chat key"));
            Need((await Send(HttpMethod.Get, url)).code == 200, "page");
            foreach (var path in new[] { "x", "/", "/x", "/m/x" }) Need((await Send(HttpMethod.Get, url + path)).code == 404, "route " + path);
            Need((await Send(HttpMethod.Put, url + "/m", Sealed("a\nb"))).code == 404, "PUT");
            Need((await Send(HttpMethod.Post, url + "/m", Sealed("a\n   "))).code == 400, "empty message");
            Need((await Send(HttpMethod.Post, url + "/m", Encoding.UTF8.GetBytes("a\nplain"))).code == 400, "unencrypted message accepted");
            Need((await Send(HttpMethod.Post, url + "/m", Encoding.UTF8.GetBytes(new string('x', 17_000)))).code == 413, "body too large");
            var sent = await Send(HttpMethod.Post, url + "/m", Sealed(new string('n', 40) + "\n" + new string('t', 2100)));
            using (var j = JsonDocument.Parse(Opened(sent.body)))
                Need(j.RootElement[0][0].GetString()!.Length == 30 && j.RootElement[0][1].GetString()!.Length == 2000, "name and text limits");
            sent = await Send(HttpMethod.Post, url + "/m", Sealed("\nhi"));
            using (var j = JsonDocument.Parse(Opened(sent.body))) Need(j.RootElement[1][0].GetString() == "Guest", "default name");
            // the laptop's own browser (loopback) is not another device; the laptop's own messages carry the "app" id
            Need(WebChat.RemoteDevices == 0, "this laptop counted as another device");
            Need(WebChat.PostFromApp("from the laptop"), "laptop message");
            var all = await Send(HttpMethod.Get, url + "/m");
            using (var j = JsonDocument.Parse(Opened(all.body)))
            {
                var last = j.RootElement[j.RootElement.GetArrayLength() - 1];
                Need(last[1].GetString() == "from the laptop" && last[3].GetString() == "app", "laptop message in the list");
            }
            Need(WebChat.Snapshot().Count == 3 && WebChat.Snapshot()[2].FromApp, "snapshot for the Windows screen");
        }
        finally { WebChat.Stop(); }
    }
}
