using System.Security.Cryptography;
using System.Text;

namespace MoveIt;

// Local Chat, device identity. One EC P-256 key per installation, kept by Windows itself (CNG, Microsoft Software Key Storage Provider, per user).
// The private key is created NOT exportable: Move It can sign with it but can never read it out, and it is never written to a file.
// Device ID = SHA-256 of the public key (X.509 SubjectPublicKeyInfo), written as base64url without padding. Android uses the same format.
public static class ChatId
{
    const string KeyName = "MoveIt.Chat.Identity.v1";
    static readonly object gate = new();
    static ECDsaCng? key;

    static ECDsaCng Key()
    {
        lock (gate)
        {
            if (key != null) return key;
            // an existing key is only ever opened. If it cannot be opened this throws: a new key would silently replace this device's identity.
            CngKey k = CngKey.Exists(KeyName) ? CngKey.Open(KeyName) : CngKey.Create(CngAlgorithm.ECDsaP256, KeyName,
                new CngKeyCreationParameters { ExportPolicy = CngExportPolicies.None, KeyUsage = CngKeyUsages.Signing, Provider = CngProvider.MicrosoftSoftwareKeyStorageProvider });
            return key = new ECDsaCng(k);
        }
    }

    public static string B64(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    public static byte[] Unb64(string s)
    {
        s = s.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(s.PadRight(s.Length + (4 - s.Length % 4) % 4, '='));
    }

    public static byte[] PublicKey() => Key().ExportSubjectPublicKeyInfo();
    public static string IdOf(byte[] publicKey) => B64(SHA256.HashData(publicKey));
    public static string DeviceId() => IdOf(PublicKey());

    /// ECDSA P-256 / SHA-256, DER signature (the format Android's SHA256withECDSA produces)
    public static byte[] Sign(byte[] data) => Key().SignData(data, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);

    public static bool Verify(byte[] publicKey, byte[] data, byte[] signature)
    {
        try
        {
            using var e = ECDsa.Create();
            e.ImportSubjectPublicKeyInfo(publicKey, out _);
            if (e.KeySize != 256 || e.ExportParameters(false).Curve.Oid.Value != "1.2.840.10045.3.1.7") return false;   // P-256 only
            return e.VerifyData(data, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        }
        catch { return false; }
    }
}
