using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;

namespace MoveIt;

// Authenticode check for a downloaded installer: the signature must be valid for the whole chain (WinVerifyTrust, no user interface)
// AND the signer must be the publisher pinned in Updater.PinnedSignerSubject (built from MOVEIT_SIGNER_SUBJECT or Updater.SourceSignerSubject). Nothing is run before both pass. The SHA-256 check stays too (it is done first).
public static class Authenticode
{
    public enum Verdict { Trusted, Unsigned, InvalidSignature, WrongPublisher, NotPinned }

    static readonly Guid GenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
    const uint WTD_UI_NONE = 2, WTD_REVOKE_WHOLECHAIN = 1, WTD_CHOICE_FILE = 1, WTD_STATEACTION_VERIFY = 1, WTD_STATEACTION_CLOSE = 2;
    const uint WTD_REVOCATION_CHECK_CHAIN_EXCLUDE_ROOT = 0x200, WTD_CACHE_ONLY_URL_RETRIEVAL = 0x1000;
    const int TRUST_E_NOSIGNATURE = unchecked((int)0x800B0100), TRUST_E_SUBJECT_FORM_UNKNOWN = unchecked((int)0x800B0003), TRUST_E_PROVIDER_UNKNOWN = unchecked((int)0x800B0001);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WinTrustFileInfo { public uint cbStruct; [MarshalAs(UnmanagedType.LPWStr)] public string pcwszFilePath; public IntPtr hFile; public IntPtr pgKnownSubject; }

    [StructLayout(LayoutKind.Sequential)]
    struct WinTrustData
    {
        public uint cbStruct; public IntPtr pPolicyCallbackData; public IntPtr pSIPClientData; public uint dwUIChoice; public uint fdwRevocationChecks; public uint dwUnionChoice;
        public IntPtr pFile; public uint dwStateAction; public IntPtr hWVTStateData; public IntPtr pwszURLReference; public uint dwProvFlags; public uint dwUIContext; public IntPtr pSignatureSettings;
    }

    [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = false)]
    static extern int WinVerifyTrust(IntPtr hwnd, [MarshalAs(UnmanagedType.LPStruct)] Guid action, IntPtr data);

    /// the result of WinVerifyTrust for [path] (0 = the signature is valid and the chain is trusted)
    static int Trust(string path)
    {
        var fi = new WinTrustFileInfo { cbStruct = (uint)Marshal.SizeOf<WinTrustFileInfo>(), pcwszFilePath = path };
        var pFile = Marshal.AllocHGlobal(Marshal.SizeOf<WinTrustFileInfo>());
        var pData = Marshal.AllocHGlobal(Marshal.SizeOf<WinTrustData>());
        try
        {
            Marshal.StructureToPtr(fi, pFile, false);
            var d = new WinTrustData
            {
                cbStruct = (uint)Marshal.SizeOf<WinTrustData>(), dwUIChoice = WTD_UI_NONE, fdwRevocationChecks = WTD_REVOKE_WHOLECHAIN, dwUnionChoice = WTD_CHOICE_FILE,
                pFile = pFile, dwStateAction = WTD_STATEACTION_VERIFY, dwProvFlags = WTD_REVOCATION_CHECK_CHAIN_EXCLUDE_ROOT
            };
            Marshal.StructureToPtr(d, pData, false);
            var rc = WinVerifyTrust(IntPtr.Zero, GenericVerifyV2, pData);
            d.dwStateAction = WTD_STATEACTION_CLOSE; Marshal.StructureToPtr(d, pData, false);
            WinVerifyTrust(IntPtr.Zero, GenericVerifyV2, pData);   // frees the state
            return rc;
        }
        finally { Marshal.DestroyStructure<WinTrustFileInfo>(pFile); Marshal.FreeHGlobal(pFile); Marshal.FreeHGlobal(pData); }
    }

    /// pure: does the signer's subject equal the pinned one? (case-insensitive, exact; an empty pin never matches)
    public static bool SignerMatches(string? subject, string pinned) => !string.IsNullOrWhiteSpace(pinned) && string.Equals((subject ?? "").Trim(), pinned.Trim(), StringComparison.OrdinalIgnoreCase);

    public static Verdict Check(string path, string pinnedSubject)
    {
        if (string.IsNullOrWhiteSpace(pinnedSubject)) return Verdict.NotPinned;   // fail closed: no publisher is pinned, nothing is trusted
        int rc;
        try { rc = Trust(path); } catch { return Verdict.InvalidSignature; }
        if (rc == TRUST_E_NOSIGNATURE || rc == TRUST_E_SUBJECT_FORM_UNKNOWN || rc == TRUST_E_PROVIDER_UNKNOWN) return Verdict.Unsigned;
        if (rc != 0) return Verdict.InvalidSignature;
        try
        {
#pragma warning disable SYSLIB0057
            using var cert = new X509Certificate2(X509Certificate.CreateFromSignedFile(path));   // the signer of the file WinVerifyTrust just accepted
#pragma warning restore SYSLIB0057
            return SignerMatches(cert.Subject, pinnedSubject) ? Verdict.Trusted : Verdict.WrongPublisher;
        }
        catch { return Verdict.InvalidSignature; }
    }

    /// throws a clear message unless the file is validly signed by the pinned publisher
    public static void Require(string path, string pinnedSubject)
    {
        var v = Check(path, pinnedSubject);
        if (v == Verdict.Trusted) return;
        throw new InvalidOperationException(v switch
        {
            Verdict.Unsigned => "The update is not signed, so it was deleted and not installed.",
            Verdict.WrongPublisher => "The update is signed by a different publisher than Move It, so it was deleted and not installed.",
            Verdict.NotPinned => "This copy of Move It has no trusted publisher set for updates, so it will not install one. Download the latest setup from the Move It website instead.",
            _ => "The update's signature is not valid, so it was deleted and not installed."
        });
    }
}
