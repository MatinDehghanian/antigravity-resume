#!/bin/bash
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
cd "$root"
out="${1:-$root/dist}"
mkdir -p "$out"
out="$(cd "$out" && pwd)"

arguments=(-c release --arch arm64 --arch x86_64)
swift build "${arguments[@]}"
binary_dir="$(swift build "${arguments[@]}" --show-bin-path)"
app="$out/Antigravity Resume.app"
mkdir -p "$app/Contents/MacOS"
install -m 755 "$binary_dir/AntigravityResume" "$app/Contents/MacOS/AntigravityResume"
cp "$root/Info.plist" "$app/Contents/Info.plist"
/usr/bin/codesign --force --sign - "$app"
/usr/bin/codesign --verify --strict "$app"
/usr/bin/lipo "$app/Contents/MacOS/AntigravityResume" -verify_arch arm64 x86_64
/usr/bin/ditto -c -k --keepParent "$app" "$out/AntigravityResume-macOS.zip"
