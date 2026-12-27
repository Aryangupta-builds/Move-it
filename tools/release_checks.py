#!/usr/bin/env python3
"""Pure, testable release checks used by CI (python tools/release_checks.py <command>).

  versions [--tag vX.Y.Z]   MoveIt.csproj, installer.iss, Android versionName (and the tag) must all agree
  pins [--require]          tools/cloudflared.pin must hold real values (--require: UNSET is an error, used on release tags)
  signer                    a non-empty signer subject must be pinned: env MOVEIT_SIGNER_SUBJECT or Updates.cs SourceSignerSubject (release tags)
  signer-subject            prints the pinned subject (used by the signature verification step)
  notes VERSION OUT         writes the CHANGELOG.md section of VERSION to OUT (error if it is missing or empty)
Exit code 0 = ok, 1 = problem (messages start with ::error:: so GitHub shows them)."""
import os, re, sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
UNSET = "UNSET"

def _norm(v):
    """'2.0.0.0' -> '2.0.0' (assembly/file versions have a 4th part)"""
    parts = v.strip().lstrip("vV").split(".")
    while len(parts) > 3 and parts[-1] == "0":
        parts.pop()
    return ".".join(parts)

def collect_versions(csproj, iss, gradle):
    out = {}
    for tag in ("Version", "AssemblyVersion", "FileVersion"):
        m = re.search(rf"<{tag}>([^<]+)</{tag}>", csproj)
        if m: out[f"MoveIt.csproj {tag}"] = _norm(m.group(1))
    m = re.search(r'#define\s+AppVer\s+"([^"]+)"', iss)
    if m: out["installer.iss AppVer"] = _norm(m.group(1))
    m = re.search(r'versionName\s*=\s*"([^"]+)"', gradle)
    if m: out["android versionName"] = _norm(m.group(1))
    return out

def check_versions(found, tag=None):
    errs = []
    for need in ("MoveIt.csproj Version", "installer.iss AppVer", "android versionName"):
        if need not in found: errs.append(f"could not read {need}")
    expected = _norm(tag) if tag else found.get("MoveIt.csproj Version")
    if tag and not re.fullmatch(r"\d+\.\d+\.\d+", expected): errs.append(f"tag '{tag}' must look like v2.0.0")
    for k, v in found.items():
        if v != expected: errs.append(f"{k} is {v} but the {'tag' if tag else 'app version'} is {expected}")
    return errs

def parse_pins(text):
    d = {}
    for line in text.splitlines():
        line = line.strip()
        if line and not line.startswith("#") and "=" in line:
            k, v = line.split("=", 1); d[k.strip()] = v.strip()
    return d

def validate_pins(d, require):
    """UNSET is fine on ordinary builds (cloudflared is skipped) and an error on releases; a malformed value is always an error."""
    rules = {"CLOUDFLARED_VERSION": r"\d{4}\.\d+\.\d+", "CLOUDFLARED_WINDOWS_AMD64_SHA256": r"[0-9a-fA-F]{64}", "CLOUDFLARED_ANDROID_COMMIT": r"[0-9a-f]{40}"}
    errs = []
    for k, rx in rules.items():
        v = d.get(k)
        if v is None: errs.append(f"{k} is missing from tools/cloudflared.pin")
        elif v == UNSET:
            if require: errs.append(f"{k} is not pinned yet (UNSET): a release needs a verified value")
        elif not re.fullmatch(rx, v): errs.append(f"{k} has an invalid value")
    return errs

def pinned_subject(updates_cs, env_value=""):
    """The subject the release will pin: the build value (MOVEIT_SIGNER_SUBJECT) wins, else Updater.SourceSignerSubject. None = the source constant is missing."""
    if (env_value or "").strip(): return env_value.strip()
    m = re.search(r'SourceSignerSubject\s*=\s*"([^"]*)"', updates_cs)
    return m.group(1).strip() if m else None

def signer_pinned(updates_cs, env_value=""):
    s = pinned_subject(updates_cs, env_value)
    if s is None: return ["SourceSignerSubject not found in src/Updates/Updates.cs"]
    if not s: return ["No signer subject is pinned: set the GitHub variable SIGNER_SUBJECT (or Updater.SourceSignerSubject) to the release certificate's subject before releasing (the updater would refuse every update)"]
    return []

def release_notes(changelog, version):
    v = _norm(version)
    m = re.search(rf"^##\s*\[?v?{re.escape(v)}\]?[^\n]*\n(.*?)(?=^##\s|\Z)", changelog, re.M | re.S)
    body = m.group(1).strip() if m else ""
    return body or None

def _read(p): return (ROOT / p).read_text(encoding="utf-8")

def main(argv):
    cmd, rest = (argv[0] if argv else ""), argv[1:]
    errs = []
    if cmd == "versions":
        tag = rest[rest.index("--tag") + 1] if "--tag" in rest else None
        found = collect_versions(_read("MoveIt.csproj"), _read("installer/installer.iss"), _read("android-companion/app/build.gradle.kts"))
        for k, v in found.items(): print(f"{k}: {v}")
        errs = check_versions(found, tag)
    elif cmd == "pins":
        errs = validate_pins(parse_pins(_read("tools/cloudflared.pin")), "--require" in rest)
    elif cmd == "signer":
        errs = signer_pinned(_read("src/Updates/Updates.cs"), os.environ.get("MOVEIT_SIGNER_SUBJECT", ""))
    elif cmd == "signer-subject":
        s = pinned_subject(_read("src/Updates/Updates.cs"), os.environ.get("MOVEIT_SIGNER_SUBJECT", ""))
        if not s: print("::error::no signer subject is pinned"); return 1
        print(s); return 0
    elif cmd == "notes" and len(rest) == 2:
        body = release_notes(_read("CHANGELOG.md"), rest[0])
        if body is None: errs = [f"CHANGELOG.md has no (non-empty) '## {rest[0]}' section"]
        else: Path(rest[1]).write_text(body + "\n", encoding="utf-8")
    else:
        print(__doc__); return 2
    for e in errs: print(f"::error::{e}")
    print("ok" if not errs else "FAILED")
    return 1 if errs else 0

if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
