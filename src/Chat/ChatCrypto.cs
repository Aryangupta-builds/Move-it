using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace MoveIt;

// Local Chat, secure channel (Phase 4, task 1). Only standard, reviewed building blocks of the platform; nothing is invented here:
//   key agreement  ECDH on NIST P-256 with a NEW key pair for every connection (forward secrecy: a stolen device key cannot open recorded sessions)
//   key derivation HKDF-SHA256 (RFC 5869), bound to both device IDs, both nonces and both ephemeral public keys
//   encryption     AES-256-GCM, one key per direction, 96-bit nonce = a counter that starts at 0 and goes up by one per frame, never repeated for a key
//   identity       the handshake is signed with the long-term device keys (ChatEngine), so the other end is the PAIRED device, not just "somebody"
// A frame that fails authentication, repeats, is replayed, skipped or reordered makes the counter wrong and the AEAD check fail: the connection is closed.
// Protocol version 2 is the only one. A version is part of the signed handshake, so it cannot be changed on the way (no downgrade), and there is NO plain-text fallback.
// Saved messages are sealed by ChatVault.cs and safety numbers are in ChatSafety.cs (Phase 4B). Group keys, their hand-out and their change when the group changes are in ChatGroupKeys.cs.
// Limits that remain: the group key itself has no per-message forward secrecy (the connections have it); the owner's device is a member and passes group messages on, so it can read them.
// Phase 10A+: when a session ends its two keys are zeroed (Channel.Wipe). Copies that the runtime or the garbage collector made earlier cannot be reached from here, so this narrows the time the keys sit in memory, it is not a guarantee.
public static class ChatCrypto
{
    public const int Version = 2;

    /// a key pair used for ONE connection
    public sealed class Eph : IDisposable
    {
        readonly ECDiffieHellman key = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        public string Public => ChatId.B64(key.ExportSubjectPublicKeyInfo());

        /// the shared secret with the other side's ephemeral public key (X.509 SubjectPublicKeyInfo of a P-256 key). Throws if it is not a valid P-256 key.
        public byte[] Agree(string peerPublic)
        {
            var spki = ChatId.Unb64(peerPublic);
            if (spki.Length != 91) throw new CryptographicException("not a P-256 key");   // the size of a P-256 SubjectPublicKeyInfo: no other curve gets through
            using var peer = ECDiffieHellman.Create();
            peer.ImportSubjectPublicKeyInfo(spki, out _);   // the library rejects a point that is not on the curve
            if (peer.KeySize != 256) throw new CryptographicException("not a P-256 key");
            return key.DeriveRawSecretAgreement(peer.PublicKey);
        }

        public void Dispose() => key.Dispose();
    }

    /// (client to server key, server to client key). The shared secret is wiped.
    public static (byte[] ClientToServer, byte[] ServerToClient) DeriveKeys(byte[] shared, string clientId, string serverId, string n1, string n2, string ec, string es)
    {
        try
        {
            var salt = SHA256.HashData(Encoding.UTF8.GetBytes(n1 + "\n" + n2));
            var info = Encoding.UTF8.GetBytes(string.Join("\n", "moveit-chat-v2-keys", clientId, serverId, ec, es));
            var okm = HKDF.DeriveKey(HashAlgorithmName.SHA256, shared, 64, salt, info);
            var r = (okm[..32], okm[32..]);
            CryptographicOperations.ZeroMemory(okm);
            return r;
        }
        finally { CryptographicOperations.ZeroMemory(shared); }
    }

    /// one direction pair of a session. Seal is called under the session's write lock, Open by the single reader.
    public sealed class Channel
    {
        readonly byte[] sendKey, recvKey;
        readonly byte sendDir, recvDir;
        readonly object kgate = new();   // Seal / Open / Wipe never overlap: the keys cannot be zeroed in the middle of an encryption
        bool wiped;
        ulong cs, cr;

        public Channel(byte[] sendKey, byte[] recvKey, bool client)
        {
            this.sendKey = sendKey; this.recvKey = recvKey;
            sendDir = client ? (byte)1 : (byte)2; recvDir = client ? (byte)2 : (byte)1;   // the direction is part of what is authenticated: a frame cannot be sent back to its sender
        }

        static byte[] Nonce(ulong c) { var n = new byte[12]; BinaryPrimitives.WriteUInt64BigEndian(n.AsSpan(4), c); return n; }
        static byte[] Aad(byte dir) { var a = Encoding.UTF8.GetBytes("moveit-frame-v2"); return a.Append(dir).ToArray(); }

        /// Phase 10A+: when a session ends, both direction keys are overwritten with zeros (best effort: the .NET runtime may have copied a key during an operation that already finished).
        /// After this the channel refuses every frame (it throws), so a zeroed key can never be used by mistake.
        public void Wipe()
        {
            lock (kgate)
            {
                wiped = true;
                CryptographicOperations.ZeroMemory(sendKey);
                CryptographicOperations.ZeroMemory(recvKey);
            }
        }

        /// text for one line: base64 of ciphertext followed by the 16-byte tag
        public string Seal(byte[] plain)
        {
            lock (kgate)
            {
                if (wiped) throw new ObjectDisposedException("ChatCrypto.Channel");
                if (cs == ulong.MaxValue) throw new InvalidOperationException("The session is used up.");
                var all = new byte[plain.Length + 16];
                using (var a = new AesGcm(sendKey, 16)) a.Encrypt(Nonce(cs), plain, all.AsSpan(0, plain.Length), all.AsSpan(plain.Length), Aad(sendDir));
                cs++;
                return ChatId.B64(all);
            }
        }

        /// throws when the frame is not authentic or not the next one: the session must end then
        public byte[] Open(string text)
        {
            var all = ChatId.Unb64(text);
            if (all.Length < 16) throw new CryptographicException("short frame");
            lock (kgate)
            {
                if (wiped) throw new ObjectDisposedException("ChatCrypto.Channel");
                var plain = new byte[all.Length - 16];
                using (var a = new AesGcm(recvKey, 16)) a.Decrypt(Nonce(cr), all.AsSpan(0, plain.Length), all.AsSpan(plain.Length), plain, Aad(recvDir));
                cr++;
                return plain;
            }
        }
    }
}
