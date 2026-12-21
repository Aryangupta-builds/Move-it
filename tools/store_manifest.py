#!/usr/bin/env python3
"""Renders store/Package.appxmanifest.template into Package.appxmanifest (git-ignored) for the Store build.

  python tools/store_manifest.py            dry run: unset values become obvious placeholders (never for a release)
  python tools/store_manifest.py --release  release: STORE_IDENTITY_NAME, STORE_PUBLISHER_DN and STORE_PUBLISHER_DISPLAY_NAME must be set
                                            (they come from Microsoft Partner Center); an unset or placeholder value FAILS. Nothing is guessed.
"""
import os, re, sys
from pathlib import Path
from xml.sax.saxutils import quoteattr

ROOT = Path(__file__).resolve().parent.parent
DRY = {"IDENTITY_NAME": "PLACEHOLDER.MoveIt.DryRun", "PUBLISHER_DN": "CN=PLACEHOLDER-NOT-FOR-RELEASE", "PUBLISHER_DISPLAY_NAME": "PLACEHOLDER (dry run)"}
ENV = {"IDENTITY_NAME": "STORE_IDENTITY_NAME", "PUBLISHER_DN": "STORE_PUBLISHER_DN", "PUBLISHER_DISPLAY_NAME": "STORE_PUBLISHER_DISPLAY_NAME"}

def msix_version(app_version):
    """'2.0.0' -> '2.0.0.0' (MSIX needs four parts; the last part must be 0 for the Store)"""
    p = app_version.strip().split(".")
    if not (3 <= len(p) <= 4) or not all(x.isdigit() for x in p): raise ValueError(f"bad version '{app_version}'")
    return ".".join((p + ["0"])[:3] + ["0"])

def validate(values, release):
    errs = []
    for k in ENV:
        v = (values.get(k) or "").strip()
        if not v or "PLACEHOLDER" in v.upper() or "<" in v: errs.append(f"{ENV[k]} is not set (get it from Partner Center)") if release else None
    dn = values.get("PUBLISHER_DN", "")
    if release and dn and not re.match(r"^(CN|O|OU|E|C|S|L|SERIALNUMBER)=", dn.strip(), re.I): errs.append("STORE_PUBLISHER_DN must be a distinguished name such as CN=...")
    return [e for e in errs if e]

def render(template, values, version):
    out = template.replace("{{VERSION}}", msix_version(version))
    for k, v in values.items():
        # the token sits inside an attribute value or element text: escape it (quoteattr adds the quotes, strip them)
        out = out.replace("{{" + k + "}}", quoteattr(v)[1:-1])
    if "{{" in out: raise ValueError("unreplaced token left in the manifest")
    return out

def main(argv):
    release = "--release" in argv
    values = {k: os.environ.get(e, "").strip() for k, e in ENV.items()}
    errs = validate(values, release)
    if errs:
        for e in errs: print(f"::error::{e}")
        return 1
    values = {k: (v or DRY[k]) for k, v in values.items()}
    if not release: print("::warning::Store manifest rendered with PLACEHOLDER identity (dry run). It is not valid for submission.")
    ver = re.search(r"<Version>([^<]+)</Version>", (ROOT / "MoveIt.csproj").read_text(encoding="utf-8")).group(1)
    xml = render((ROOT / "store/Package.appxmanifest.template").read_text(encoding="utf-8"), values, ver)
    (ROOT / "Package.appxmanifest").write_text(xml, encoding="utf-8")
    print(f"Package.appxmanifest written (version {msix_version(ver)}, {'RELEASE' if release else 'dry run'})")
    return 0

if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
