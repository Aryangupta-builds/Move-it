#!/usr/bin/env bash
# Builds cloudflared for Android arm64 into the app. Needs git, Go and the Android NDK (ANDROID_NDK_HOME). Run on Linux from the repo root.
set -euo pipefail
: "${ANDROID_NDK_HOME:?set ANDROID_NDK_HOME}"
out="$PWD/android-companion/app/src/main/jniLibs/arm64-v8a"
tmp="$(mktemp -d)"
git clone --depth 1 https://github.com/cloudflare/cloudflared "$tmp/cf"
mkdir -p "$out"
cd "$tmp/cf"
# cgo is on so that Android's own DNS resolver is used
CGO_ENABLED=1 GOOS=android GOARCH=arm64 \
  CC="$ANDROID_NDK_HOME/toolchains/llvm/prebuilt/linux-x86_64/bin/aarch64-linux-android24-clang" \
  go build -ldflags "-s -w" -o "$out/libcloudflared.so" ./cmd/cloudflared
ls -lh "$out/libcloudflared.so"
