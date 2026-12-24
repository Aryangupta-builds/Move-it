#!/usr/bin/env python3
"""Pure, testable Android release checks used by CI (python tools/android_checks.py <command>).

  manifest FILE
        FILE is the merged manifest of the one Android build: it must still have every migration permission
  apksigner FILE
        FILE holds the output of `apksigner verify --print-certs`: it must verify, list a certificate
        and must not be signed with the Android DEBUG key
  versioncode
        build.gradle.kts keeps the monotonic versionCode floor (never lower it: Android refuses a lower versionCode)
Exit code 0 = ok, 1 = problem (messages start with ::error:: / ::warning:: so GitHub shows them).

Move It for Android is published only as an APK on GitHub Releases, so there is one build and no Google Play rules."""
import re, sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
GRADLE = "android-companion/app/build.gradle.kts"

# Every permission the migration features and the whole-phone backup need. The one APK must keep all of them.
MIGRATION_PERMISSIONS = [
    "MANAGE_EXTERNAL_STORAGE", "QUERY_ALL_PACKAGES", "READ_SMS", "RECEIVE_SMS", "SEND_SMS", "RECEIVE_MMS",
    "RECEIVE_WAP_PUSH", "READ_CALL_LOG", "WRITE_CALL_LOG", "REQUEST_INSTALL_PACKAGES",
    "REQUEST_IGNORE_BATTERY_OPTIMIZATIONS", "WRITE_CONTACTS", "READ_CALENDAR", "WRITE_CALENDAR",
]
MIGRATION_COMPONENTS = ["SmsComposeActivity", "SmsDeliverReceiver", "MmsDeliverReceiver", "RespondViaMessageService", "InstallReceiver"]
VERSION_CODE_FLOOR = 10_000


def _perm_present(manifest, perm):
    return re.search(rf'android\.permission\.{perm}"', manifest) is not None


def _component_present(manifest, comp):
    return re.search(rf'android:name="[^"]*{comp}"', manifest) is not None


def check_manifest(manifest):
    """The one build keeps every migration permission and component."""
    errs = [f"manifest lost the permission {p}" for p in MIGRATION_PERMISSIONS if not _perm_present(manifest, p)]
    errs += [f"manifest lost the component {c}" for c in MIGRATION_COMPONENTS if not _component_present(manifest, c)]
    return errs


def check_apksigner_output(text):
    errs = []
    if re.search(r"DOES NOT VERIFY", text, re.I):
        errs.append("apksigner says the APK DOES NOT VERIFY")
    elif not re.search(r"^\s*Verifies\s*$", text, re.M):
        errs.append("apksigner did not report that the APK verifies")
    if not re.search(r"certificate DN:", text, re.I):
        errs.append("apksigner printed no signing certificate")
    if re.search(r"Android Debug", text, re.I):
        errs.append("the APK is signed with the Android DEBUG key")
    return errs


def check_version_code(gradle):
    m = re.search(r"versionCode\s*=\s*([\d_]+)\s*\+", gradle)
    if not m:
        return ["versionCode must stay '<floor> + GITHUB_RUN_NUMBER' so every build is higher than the one before"]
    floor = int(m.group(1).replace("_", ""))
    if floor < VERSION_CODE_FLOOR:
        return [f"versionCode floor is {floor}; it must never be lower than {VERSION_CODE_FLOOR} (an update must always be higher than the last one)"]
    return []


def check_one_build(gradle):
    """No product flavors: the app is one build."""
    return ["build.gradle.kts has product flavors again; Move It for Android is one build"] if "productFlavors" in gradle else []


def _read(p):
    return Path(p).read_text(encoding="utf-8", errors="replace")


def main(argv):
    cmd, rest = (argv[0] if argv else ""), argv[1:]
    errs = []
    if cmd == "manifest" and len(rest) == 1:
        errs = check_manifest(_read(rest[0]))
    elif cmd == "apksigner" and len(rest) == 1:
        errs = check_apksigner_output(_read(rest[0]))
    elif cmd == "versioncode":
        errs = check_version_code(_read(ROOT / GRADLE)) + check_one_build(_read(ROOT / GRADLE))
    else:
        print(__doc__); return 2
    for e in errs: print(f"::error::{e}")
    print("ok" if not errs else "FAILED")
    return 1 if errs else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
