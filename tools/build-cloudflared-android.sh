#!/usr/bin/env bash
# Builds cloudflared for Android arm64 into the app. Needs git, Go and the Android NDK (ANDROID_NDK_HOME). Run on Linux from the repo root.
# The source is pinned: CLOUDFLARED_VERSION (a release tag) and CLOUDFLARED_ANDROID_COMMIT (its full commit hash) come from tools/cloudflared.pin.
# The build stops if the checked-out commit is not exactly the pinned one, or if the pin is not set.
set -euo pipefail
: "${ANDROID_NDK_HOME:?set ANDROID_NDK_HOME}"
pin() { sed -n "s/^$1=//p" tools/cloudflared.pin | head -n1 | tr -d '\r '; }
version="$(pin CLOUDFLARED_VERSION)"; commit="$(pin CLOUDFLARED_ANDROID_COMMIT)"
if ! [[ "$version" =~ ^[0-9]{4}\.[0-9]+\.[0-9]+$ ]] || ! [[ "$commit" =~ ^[0-9a-f]{40}$ ]]; then
  echo "cloudflared is not pinned: set CLOUDFLARED_VERSION and CLOUDFLARED_ANDROID_COMMIT in tools/cloudflared.pin (see the comment there)." >&2; exit 1
fi
out="$PWD/android-companion/app/src/main/jniLibs/arm64-v8a"
tmp="$(mktemp -d)"
git clone --depth 1 --branch "$version" https://github.com/cloudflare/cloudflared "$tmp/cf"
got="$(git -C "$tmp/cf" rev-parse HEAD)"
if [ "$got" != "$commit" ]; then echo "cloudflared $version is commit $got, not the pinned $commit. Refusing to build." >&2; exit 1; fi
mkdir -p "$out"
cd "$tmp/cf"
# cgo is on so that Android's own DNS resolver is used
CGO_ENABLED=1 GOOS=android GOARCH=arm64 \
  CC="$ANDROID_NDK_HOME/toolchains/llvm/prebuilt/linux-x86_64/bin/aarch64-linux-android24-clang" \
  go build -ldflags "-s -w" -o "$out/libcloudflared.so" ./cmd/cloudflared
ls -lh "$out/libcloudflared.so"
