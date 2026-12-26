namespace MoveIt;

// Where the Android app comes from, in one place, THE SAME in the direct and the Store edition. Move It never installs anything on a phone: the person downloads the app on the phone
// and opens it there (Android asks its own question). There is no adb and no USB install.
//   LaptopFile    Companion\MoveIt-Companion.apk next to MoveIt.exe (part of both packages: it is Move It's own app, not third-party software). A one-time link on this Wi-Fi serves it (ApkOneShot.cs, WebShare /moveit.apk). No internet needed.
//   OfficialPage  only when a copy has no APK file: a QR code for Move It's official download page. The phone needs internet. The page shows the
//                 version and the SHA-256 of the file, and the file is signed (apksigner is checked in CI), so the person can compare.
public static class AndroidApp
{
    public const string PageUrl = "https://aryangupta-builds.github.io/Move-it/";   // the download page (docs/ folder on GitHub Pages); its button points at GitHub Releases

    public enum Source { LaptopFile, OfficialPage }

    /// pure (testable): the same rule in every edition. The file next to the app is served from this laptop; without it the official page is the source
    public static Source Pick(bool apkFileNextToApp) => apkFileNextToApp ? Source.LaptopFile : Source.OfficialPage;

    public static Source Current() => Pick(WebShare.ApkPath() != null);

    /// the line under "No, I need the app" - true about the way the app really arrives
    public static string ChoiceText(Source s) => s == Source.LaptopFile
        ? "Get it with a QR code, no internet needed."
        : "Get it with a QR code from the official download page (the phone needs internet).";

    /// shown next to the QR code. Android 8+ asks per app; Android 7 has one switch.
    public const string InstallHelp =
        "Scan this code with the phone's camera, download the app and open the downloaded file. " +
        "If Android blocks it, tap Settings in its message and allow installs from the app you used (your browser or Files). " +
        "On Android 7 the switch is Settings > Security > Unknown sources. You can turn it off again afterwards.";

    public const string PageNote = "Open this page on the phone (it needs internet). It shows the app's version and fingerprint, so you can check the download.";
}
