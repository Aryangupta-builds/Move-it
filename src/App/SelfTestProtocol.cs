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
        await Run("MIP4 keys, round trip, wrong code and tampering", () => Mip4Check(ct));
        await Run("Folder Sync groups: baseline, deletion approval, conflicts, one-way, unplugged folder", () => SyncGroupCheck(ct));
        await Run("Web upload encryption, wrong code and tampering", () => WebEncCheck(ct));
        await Run("LinkShare token and Range edge cases", () => LinkRanges(ct));
        await Run("LinkShare password lockout", () => LinkLockout(ct));
        list.AddRange(RunTransportPolicy());
        return list;
    }


    static void Need(bool ok, string what) { if (!ok) throw new InvalidOperationException("failed: " + what); }
    static byte[] Count32() => Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();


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

}
