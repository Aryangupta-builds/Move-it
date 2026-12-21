#!/usr/bin/env python3
"""Pure, testable Android release checks used by CI (python tools/android_checks.py <command>).

  manifests STORE_MANIFEST FULL_MIGRATION_MANIFEST
        the Google Play ("store") merged manifest has no Play-restricted permission or component,
        the sideload ("full") merged manifest still has every one of them
  apksigner FILE
        FILE holds the output of `apksigner verify --print-certs`: it must verify, list a certificate
        and must not be signed with the Android DEBUG key
  versioncode
        build.gradle.kts keeps the monotonic versionCode floor (never lower it: Play and Android refuse a lower versionCode)
  targetsdk [--require]
        build.gradle.kts targetSdk meets Google Play's current minimum (a warning, or an error with --require)
Exit code 0 = ok, 1 = problem (messages start with ::error:: / ::warning:: so GitHub shows them)."""
import re, sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
GRADLE = "android-companion/app/build.gradle.kts"

# Permissions and components Google Play restricts or reviews specially. Kept in ONE place: the store manifest removes them, CI proves it.
RESTRICTED_PERMISSIONS = [
    "MANAGE_EXTERNAL_STORAGE", "QUERY_ALL_PACKAGES", "READ_SMS", "RECEIVE_SMS", "SEND_SMS", "RECEIVE_MMS",
    "RECEIVE_WAP_PUSH", "READ_CALL_LOG", "WRITE_CALL_LOG", "REQUEST_INSTALL_PACKAGES",
    # battery-optimisation exemption: Play only allows it for apps whose core function needs it; the store build uses the plain settings screen instead
    "REQUEST_IGNORE_BATTERY_OPTIMIZATIONS",
]
RESTRICTED_COMPONENTS = ["SmsComposeActivity", "SmsDeliverReceiver", "MmsDeliverReceiver", "RespondViaMessageService", "InstallReceiver"]

# Not restricted by Play, but only the sideloaded "full" build uses them (phone-to-phone migration, whole-phone backup):
# the store build must not declare a permission it never uses (Play compares it with the Data safety form).
# READ_CONTACTS and GET_ACCOUNTS stay in the store build: "Scan this phone" sends contacts to a PC and shows masked account names.
STORE_UNUSED_PERMISSIONS = ["WRITE_CONTACTS", "READ_CALENDAR", "WRITE_CALENDAR"]

# Google Play: new apps and updates must target this API level from 2026-08-31 (Android 16).
PLAY_MIN_TARGET_SDK = 36
VERSION_CODE_FLOOR = 10_000


def _perm_present(manifest, perm):
    return re.search(rf'android\.permission\.{perm}"', manifest) is not None


def _component_present(manifest, comp):
    return re.search(rf'android:name="[^"]*{comp}"', manifest) is not None


def check_store_manifest(manifest):
    errs = [f"store manifest still has the restricted permission {p}" for p in RESTRICTED_PERMISSIONS if _perm_present(manifest, p)]
    errs += [f"store manifest still declares {p}, which only the full build uses" for p in STORE_UNUSED_PERMISSIONS if _perm_present(manifest, p)]
    errs += [f"store manifest still has the restricted component {c}" for c in RESTRICTED_COMPONENTS if _component_present(manifest, c)]
    return errs


def check_full_manifest(manifest):
    """The sideload build keeps every migration permission (the only one it may drop is none of them)."""
    return [f"full manifest lost the permission {p}" for p in RESTRICTED_PERMISSIONS + STORE_UNUSED_PERMISSIONS if not _perm_present(manifest, p)]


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


def check_target_sdk(gradle):
    m = re.search(r"targetSdk\s*=\s*(\d+)", gradle)
    if not m:
        return ["targetSdk not found in build.gradle.kts"]
    if int(m.group(1)) < PLAY_MIN_TARGET_SDK:
        return [f"targetSdk is {m.group(1)}; Google Play needs {PLAY_MIN_TARGET_SDK} or higher for new apps and updates"]
    return []


def _read(p):
    return Path(p).read_text(encoding="utf-8", errors="replace")


def main(argv):
    cmd, rest = (argv[0] if argv else ""), argv[1:]
    errs, warns = [], []
    if cmd == "manifests" and len(rest) == 2:
        errs = check_store_manifest(_read(rest[0])) + check_full_manifest(_read(rest[1]))
    elif cmd == "apksigner" and len(rest) == 1:
        errs = check_apksigner_output(_read(rest[0]))
    elif cmd == "versioncode":
        errs = check_version_code(_read(ROOT / GRADLE))
    elif cmd == "targetsdk":
        found = check_target_sdk(_read(ROOT / GRADLE))
        (errs if "--require" in rest else warns).extend(found)
    else:
        print(__doc__); return 2
    for w in warns: print(f"::warning::{w}")
    for e in errs: print(f"::error::{e}")
    print("ok" if not errs else "FAILED")
    return 1 if errs else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
