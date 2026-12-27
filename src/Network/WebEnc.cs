using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace MoveIt;

// "Phone to PC" encryption (the phone app sends, WebShare.cs receives). Same record format as MIP4 (see PhoneSend.cs / P2pCrypto.kt):
//  1. The phone calls /hello?c=CODE&k=<phone public key, base64 X.509 P-256>. The laptop makes a fresh key pair, answers {"k": <laptop public key>, "sid": <id>}.
//  2. Session key = SHA-256("MOVEIT-WEB s2r" + pairing code + ECDH secret + phone public key + laptop public key). The code is part of the key.
//  3. Every upload connection sends X-Sid, X-CN (16 random bytes, hex) and X-PlainLen. Connection key = SHA-256(session key + X-CN), so no two connections share a key.
//  4. The body is AES-256-GCM records: int32 big-endian length + ciphertext + 16 byte tag, nonce = 4 zero bytes + 8 byte big-endian counter (starts at 0 on every connection).
//     Records hold up to 16384 plain bytes. Content-Length = ciphertext length, X-PlainLen = plain length.
// Browsers (QR page) cannot do this and keep using plain HTTP; the phone app falls back to plain HTTP only when an old laptop does not answer with "k".
static class WebEnc
{
    public const int Record = 16384;

    public static byte[] ConnKey(byte[] sessionKey, byte[] cn)
    {
        using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        h.AppendData(sessionKey); h.AppendData(cn);
        return h.GetHashAndReset();
    }

    /// <summary>answers a phone's public key: returns (laptop public key, session id, session key)</summary>
    public static (byte[] srvPub, string sid, byte[] key) Accept(byte[] phonePub, string code)
    {
        using var mine = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        using var other = ECDiffieHellman.Create();
        other.ImportSubjectPublicKeyInfo(phonePub, out _);
        byte[] secret = mine.DeriveRawSecretAgreement(other.PublicKey);
        byte[] srvPub = mine.ExportSubjectPublicKeyInfo();
        using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        h.AppendData(Encoding.UTF8.GetBytes("MOVEIT-WEB s2r")); h.AppendData(Encoding.UTF8.GetBytes(code));
        h.AppendData(secret); h.AppendData(phonePub); h.AppendData(srvPub);
        byte[] key = h.GetHashAndReset();
        string sid = Convert.ToHexString(SHA256.HashData(phonePub), 0, 8).ToLowerInvariant();
        return (srvPub, sid, key);
    }
}

// Reads the encrypted request body (first the bytes that arrived together with the header, then the network) and gives out plain bytes.
// Writes go straight to the network (answers are plain, they only say ok / failed).
sealed class WebDecStream : Stream
{
    readonly Stream net; readonly AesGcm aes; readonly byte[] pre; int preOff, preLen;
    ulong rc; byte[] rbuf = Array.Empty<byte>(); int rpos;

    public Stream Inner => net;

    public WebDecStream(Stream net, byte[] pre, int preOff, int preLen, byte[] key)
    { this.net = net; this.pre = pre; this.preOff = preOff; this.preLen = Math.Max(0, preLen); aes = new AesGcm(key, 16); }

    async Task ReadExact(byte[] dst, int n, CancellationToken ct)
    {
        int got = 0;
        while (got < n)
        {
            if (preLen > 0) { int k = Math.Min(preLen, n - got); Buffer.BlockCopy(pre, preOff, dst, got, k); preOff += k; preLen -= k; got += k; continue; }
            int r = await net.ReadAsync(dst.AsMemory(got, n - got), ct);
            if (r == 0) throw new IOException("Phone disconnected during upload");
            got += r;
        }
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> dest, CancellationToken ct = default)
    {
        if (dest.Length == 0) return 0;
        while (rpos >= rbuf.Length)
        {
            var head = new byte[4]; await ReadExact(head, 4, ct);
            int len = BinaryPrimitives.ReadInt32BigEndian(head);
            if (len < 16 || len > WebEnc.Record + 16) throw new IOException("Bad data from the phone.");
            var ct2 = new byte[len]; await ReadExact(ct2, len, ct);
            var nonce = new byte[12];
            BinaryPrimitives.WriteUInt64BigEndian(nonce.AsSpan(4), rc++);
            var plain = new byte[len - 16];
            try { aes.Decrypt(nonce, ct2.AsSpan(0, plain.Length), ct2.AsSpan(plain.Length, 16), plain); }
            catch (CryptographicException) { throw new IOException("The data was changed on the way. The transfer was stopped."); }
            rbuf = plain; rpos = 0;
        }
        int n = Math.Min(dest.Length, rbuf.Length - rpos);
        rbuf.AsMemory(rpos, n).CopyTo(dest); rpos += n;
        return n;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) => ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();
    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct) => net.WriteAsync(buffer, offset, count, ct);
    public override ValueTask WriteAsync(ReadOnlyMemory<byte> src, CancellationToken ct = default) => net.WriteAsync(src, ct);
    public override Task FlushAsync(CancellationToken ct) => net.FlushAsync(ct);
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    protected override void Dispose(bool disposing) { if (disposing) aes.Dispose(); base.Dispose(disposing); }
}
