#!/usr/bin/env bash
# Takes the signed phone app from upstream's Mac release, so the Linux app bundles the same APK
# (release key) as the Mac and Windows ones, and builds no Android code.
#
#   linux/scripts/fetch-apk.sh           the release this branch is on (git describe), else the latest
#   linux/scripts/fetch-apk.sh v0.7.0    that release
#
# → linux/build/phone-app.apk and linux/build/phone-app.version (its versionCode). Nearside-mac.zip
# holds Nearside.app with Contents/Resources/nearside.apk and, in Contents/Info.plist,
# NearsidePhoneAppVersion (mac/scripts/bundle.sh). The download is untrusted data: it's checked
# against the release's .sha256, and only those two entries are read out of it; nothing in it runs.
set -euo pipefail

linux=$(cd "$(dirname "$0")/.." && pwd)
repo=ramiejleh/Nearside

tag=${1:-}
if [ -z "$tag" ]; then
    tag=$(git -C "$linux" describe --tags --abbrev=0 --match 'v[0-9]*' 2>/dev/null || true)
fi
if [ -z "$tag" ]; then
    tag=$(gh release view -R "$repo" --json tagName -q .tagName)
fi
version=${tag#v}
echo "==> Nearside $version's phone app"

mkdir -p "$linux/build/tmp"
download=$(mktemp -d "$linux/build/tmp/fetch-apk.XXXXXX")
trap 'rm -rf "$download"' EXIT

if command -v gh >/dev/null && gh auth status >/dev/null 2>&1; then
    gh release download "$tag" -R "$repo" -D "$download" -p Nearside-mac.zip -p "Nearside-$version.zip.sha256"
else
    base="https://github.com/$repo/releases/download/$tag"
    curl -fsSL --proto '=https' -o "$download/Nearside-mac.zip" "$base/Nearside-mac.zip"
    curl -fsSL --proto '=https' -o "$download/Nearside-$version.zip.sha256" "$base/Nearside-$version.zip.sha256"
fi

# Nearside-mac.zip is the versioned zip under the website's name: the same checksum.
expected=$(awk '{ print $1; exit }' "$download/Nearside-$version.zip.sha256")
actual=$(sha256sum "$download/Nearside-mac.zip" | awk '{ print $1 }')
[ "$expected" = "$actual" ] || { echo "error: Nearside-mac.zip doesn't match Nearside-$version.zip.sha256" >&2; exit 1; }

zip="$download/Nearside-mac.zip"
unzip -p "$zip" Nearside.app/Contents/Resources/nearside.apk > "$download/phone-app.apk"
unzip -p "$zip" Nearside.app/Contents/Info.plist > "$download/Info.plist"

# The APK is a zip with a manifest; the versionCode is a positive integer.
unzip -tqq "$download/phone-app.apk" AndroidManifest.xml >/dev/null || { echo "error: nearside.apk isn't an APK" >&2; exit 1; }
code=$(python3 -I -c '
import plistlib, sys
with open(sys.argv[1], "rb") as f:
    value = plistlib.load(f).get("NearsidePhoneAppVersion")
print(value if isinstance(value, int) and not isinstance(value, bool) and value > 0 else "")
' "$download/Info.plist")
[ -n "$code" ] || { echo "error: no NearsidePhoneAppVersion in the app's Info.plist" >&2; exit 1; }

mv -f "$download/phone-app.apk" "$linux/build/phone-app.apk"
printf '%s\n' "$code" > "$linux/build/phone-app.version"
echo "linux/build/phone-app.apk ($(stat -c %s "$linux/build/phone-app.apk") bytes), versionCode $code"
if command -v keytool >/dev/null; then
    keytool -printcert -jarfile "$linux/build/phone-app.apk" 2>/dev/null | grep -m 2 -E 'Owner|SHA256:' || true
fi
