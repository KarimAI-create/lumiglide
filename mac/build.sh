#!/bin/bash
# Builds Lumiglide.app and a DMG for this Mac's processor type.
set -euo pipefail
root=$(cd "$(dirname "$0")/.." && pwd); b=$root/build; dl=$b/dl; app=$b/Lumiglide.app; mkdir -p "$dl" "$root/dist"
if [ "$(uname -m)" = arm64 ]; then
  mpvzip=mpv-v0.42.0-macos-15-arm.zip; pyarch=aarch64; pysha=d48c41b0e03bb060c3a87e18b00e4b1947671fb0286fa6c9066e1637f40c82c8; whl=arm64; rife=librife_macos_arm64.dylib; tag=Apple-Silicon
else
  mpvzip=mpv-v0.42.0-macos-15-intel.zip; pyarch=x86_64; pysha=f42a1c210e73a27dcbecb5bafc0ef6733b5d9f2606c73fc714ecef3e3428cfc0; whl=x86_64; rife=librife_macos_x86-64.dylib; tag=Intel
fi
sum() { shasum -a 256 "$1" | cut -d' ' -f1; }
get() { [ -f "$dl/$3" ] || curl -fsSL --retry 3 -o "$dl/$3" "$1"; [ "$(sum "$dl/$3")" = "$2" ] || { echo "Hash mismatch for $3: $(sum "$dl/$3")"; exit 1; }; echo "ok $3"; }
# GitHub and PyPI publish a SHA-256 for every file; check against that.
gh_get() { local d; d=$(curl -fsSL --retry 3 ${GITHUB_TOKEN:+-H "Authorization: Bearer $GITHUB_TOKEN"} "https://api.github.com/repos/$1/releases/tags/$2" | python3 -c "import json,sys;print([a['digest'][7:] for a in json.load(sys.stdin)['assets'] if a['name']=='$3'][0])"); get "https://github.com/$1/releases/download/$2/$3" "$d" "$3"; }
pip_get() { local u s; read -r u s < <(curl -fsSL "https://pypi.org/pypi/$1/$2/json" | python3 -c "import json,sys;f=[f for f in json.load(sys.stdin)['urls'] if '$3' in f['filename'] and '$whl' in f['filename']][0];print(f['url'],f['digests']['sha256'])"); get "$u" "$s" "$1.whl"; }

gh_get mpv-player/mpv v0.42.0 "$mpvzip"
gh_get styler00dollar/VapourSynth-RIFE-ncnn-Vulkan r9_mod_v33 "$rife"
gh_get yt-dlp/yt-dlp 2026.12.12 yt-dlp_macos
get "https://github.com/astral-sh/python-build-standalone/releases/download/20261215/cpython-3.13.18%2B20261215-$pyarch-apple-darwin-install_only_stripped.tar.gz" $pysha python.tar.gz
pip_get vapoursynth 83 cp312-abi3-macosx
pip_get vapoursynth-mvtools 29 macosx

mkdir -p "$b/mpv"; unzip -oq "$dl/$mpvzip" -d "$b/mpv"
for t in "$b"/mpv/*.tar.gz; do [ -f "$t" ] && tar -xzf "$t" -C "$b/mpv"; done
src=$(find "$b/mpv" -maxdepth 3 -name mpv.app | head -1); [ -n "$src" ] || { find "$b/mpv" -maxdepth 3; exit 1; }
[ -e "$app" ] && { echo "$app already exists; move it away first"; exit 1; }
cp -R "$src" "$app"
e=$app/Contents/Resources/engine; mkdir -p "$e"; tar -xzf "$dl/python.tar.gz" -C "$e"
site=$e/python/lib/python3.13/site-packages
unzip -oq "$dl/vapoursynth.whl" -d "$site"; unzip -oq "$dl/vapoursynth-mvtools.whl" -d "$site"
r=$site/vapoursynth/plugins/rife; mkdir -p "$r/models"; cp "$dl/$rife" "$r/librife.dylib"
while read -r h n; do mkdir -p "$r/models/$(dirname "$n")"; curl -fsSL --retry 3 -o "$r/models/$n" "https://raw.githubusercontent.com/styler00dollar/VapourSynth-RIFE-ncnn-Vulkan/master/models/$n"; [ "$(sum "$r/models/$n")" = "$h" ] || { echo "Hash mismatch for model $n"; exit 1; }; done < "$root/scripts/models.sha256"
cp "$dl/yt-dlp_macos" "$e/yt-dlp"; chmod +x "$e/yt-dlp"
cp "$root/engine/smooth.vpy" "$root/mac/lumiglide.lua" "$e/"; cp -R "$root/licenses" "$app/Contents/Resources/"
cc -O2 -Wall -mmacosx-version-min=15.0 -o "$app/Contents/MacOS/Lumiglide" "$root/mac/launcher.c"

set=$b/icon.iconset; mkdir -p "$set"
for s in 16 32 128 256 512; do sips -z $s $s "$root/docs/icon.png" --out "$set/icon_${s}x$s.png" >/dev/null; sips -z $((s*2)) $((s*2)) "$root/docs/icon.png" --out "$set/icon_${s}x$s@2x.png" >/dev/null; done
iconutil -c icns "$set" -o "$app/Contents/Resources/Lumiglide.icns"
p=$app/Contents/Info.plist; pl() { /usr/libexec/PlistBuddy -c "Set :$1 $2" "$p" 2>/dev/null || /usr/libexec/PlistBuddy -c "Add :$1 string $2" "$p"; }
pl CFBundleExecutable Lumiglide; pl CFBundleName Lumiglide; pl CFBundleDisplayName Lumiglide; pl CFBundleIdentifier io.github.lumiglide; pl CFBundleIconFile Lumiglide.icns; pl CFBundleShortVersionString 1.1; pl CFBundleVersion 1.1; pl LSMinimumSystemVersion 15.0
/usr/libexec/PlistBuddy -c "Delete :CFBundleURLTypes" "$p" 2>/dev/null || true
/usr/libexec/PlistBuddy -c "Delete :LSEnvironment" "$p" 2>/dev/null || true
# Ad-hoc signature: enough for macOS to run it, but not an Apple developer signature.
find "$e" \( -name '*.dylib' -o -name '*.so' \) -type f -exec codesign -f -s - {} \; 2>/dev/null
codesign -f -s - "$e/python/bin/python3.13"; codesign --deep -f -s - "$app"
codesign --verify "$app" && echo "signature ok"
stage=$b/dmg; mkdir -p "$stage"; cp -R "$app" "$stage/"; ln -sfn /Applications "$stage/Applications"
hdiutil create -quiet -volname Lumiglide -srcfolder "$stage" -format UDZO -ov "$root/dist/Lumiglide-Mac-$tag.dmg"; ls -la "$root/dist"
