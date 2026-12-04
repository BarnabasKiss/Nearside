#!/usr/bin/env bash
# Builds the Mac app (menu-bar only) with the Android APK embedded.
#   mac/scripts/bundle.sh            → mac/build/Nearside Dev.app
# Requires the APK to be built first: (cd android && ./gradlew assembleDebug)
# A plain build is "Nearside Dev": its own bundle ID, settings, data and phone app (the debug
# APK, dev.nearside.dev), so it runs beside the released Nearside; opening one quits the other
# (DevHandoff.swift). FLAVOR=release builds Nearside itself: release.sh sets it, with APK (the
# release APK), VERSION and UPDATES=1.
set -euo pipefail

MAC_DIR="$(cd "$(dirname "$0")/.." && pwd)"
REPO_DIR="$(dirname "$MAC_DIR")"
APK="${APK:-$REPO_DIR/android/app/build/outputs/apk/debug/app-debug.apk}"
FLAVOR="${FLAVOR:-dev}"
if [[ "$FLAVOR" == release ]]; then
  NAME="Nearside"; BUNDLE_ID="dev.nearside.mac"; SCHEME="nearside"; ICON="AppIcon.icns"; DEV_KEY=""
else
  NAME="Nearside Dev"; BUNDLE_ID="dev.nearside.mac.dev"; SCHEME="nearside-dev"; ICON="AppIcon-Dev.icns"
  DEV_KEY="<key>NearsideDev</key><true/>"
  [[ "${UPDATES:-0}" == 1 ]] && { echo "error: updates are for FLAVOR=release builds" >&2; exit 1; }
fi
APP="$MAC_DIR/build/$NAME.app"
VERSION="${VERSION:-$(sed -n 's/.*versionName = "\(.*\)".*/\1/p' "$REPO_DIR/android/app/build.gradle.kts")}"
# The build number Sparkle compares: the commit count, as the phone app's versionCode.
BUILD="$(git -C "$REPO_DIR" rev-list --count HEAD 2>/dev/null || echo 1)"

# App updates (Sparkle), for release builds only. The public half of the EdDSA key made by
# Sparkle's generate_keys; the private half stays in the maintainer's login keychain.
SPARKLE_PUBLIC_KEY="o99LYavRnWTIRV05uCwQTZMcj5zKxEt4XBl9e4biNQo="
FEED_URL="https://ramiejleh.github.io/Nearside/appcast.xml"
UPDATE_KEYS=""
if [[ "${UPDATES:-0}" == 1 ]]; then
  if [[ -z "$SPARKLE_PUBLIC_KEY" ]]; then
    echo "error: set SPARKLE_PUBLIC_KEY in $0 (see vault/releasing.md)" >&2
    exit 1
  fi
  UPDATE_KEYS="<key>SUFeedURL</key><string>$FEED_URL</string>
  <key>SUPublicEDKey</key><string>$SPARKLE_PUBLIC_KEY</string>
  <key>SUEnableAutomaticChecks</key><true/>"
fi

if [[ ! -f "$APK" ]]; then
  echo "error: APK not found at $APK" >&2
  echo "       build it with: (cd android && ./gradlew assembleDebug)" >&2
  exit 1
fi

# The APK's versionCode, from Gradle's output-metadata.json beside it: the Mac updates a phone
# whose installed app is older than this.
APK_VERSION="$(plutil -extract elements.0.versionCode raw "$(dirname "$APK")/output-metadata.json" 2>/dev/null || echo 0)"

cd "$MAC_DIR"
swift build -c release --product Nearside
BIN_DIR="$(swift build -c release --product Nearside --show-bin-path)"
BIN="$BIN_DIR/Nearside"

rm -rf "$APP"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources" "$APP/Contents/Frameworks"
cp "$BIN" "$APP/Contents/MacOS/Nearside"
ditto "$BIN_DIR/Sparkle.framework" "$APP/Contents/Frameworks/Sparkle.framework"
cp "$APK" "$APP/Contents/Resources/nearside.apk"
# Made by scripts/make-icon.swift (re-run it to change the icon).
cp "$MAC_DIR/Resources/$ICON" "$APP/Contents/Resources/AppIcon.icns"

cat > "$APP/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleName</key><string>$NAME</string>
  <key>CFBundleDisplayName</key><string>$NAME</string>
  <key>CFBundleIdentifier</key><string>$BUNDLE_ID</string>
  <key>CFBundleExecutable</key><string>Nearside</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleIconFile</key><string>AppIcon</string>
  <key>CFBundleShortVersionString</key><string>$VERSION</string>
  <key>CFBundleVersion</key><string>$BUILD</string>
  $UPDATE_KEYS
  $DEV_KEY
  <key>NearsidePhoneAppVersion</key><integer>$APK_VERSION</integer>
  <key>LSMinimumSystemVersion</key><string>14.0</string>
  <!-- Menu-bar app: no Dock icon or menus until a phone-app window opens. -->
  <key>LSUIElement</key><true/>
  <!-- nearside://open?package=… : the phone-app launchers in ~/Applications (PhoneAppLaunchers). -->
  <key>CFBundleURLTypes</key>
  <array>
    <dict>
      <key>CFBundleURLName</key><string>$BUNDLE_ID.phone-app</string>
      <key>CFBundleURLSchemes</key><array><string>$SCHEME</string></array>
    </dict>
  </array>
  <!-- Finder's right-click menu (Quick Actions / Services): send the chosen files to the phone
       (SendToPhoneService). -->
  <key>NSServices</key>
  <array>
    <dict>
      <key>NSMenuItem</key><dict><key>default</key><string>Send to Phone with $NAME</string></dict>
      <key>NSMessage</key><string>sendToPhone</string>
      <key>NSPortName</key><string>$NAME</string>
      <key>NSSendFileTypes</key><array><string>public.item</string></array>
      <key>NSRequiredContext</key><dict/>
    </dict>
  </array>
  <key>NSHumanReadableCopyright</key><string>AGPL-3.0-or-later</string>
  <!-- Wireless debugging: find the phone over Bonjour and connect to it on this network. -->
  <!-- "Mac screenshots go to the phone": screenshots are saved on the Desktop by default. -->
  <key>NSDesktopFolderUsageDescription</key><string>Nearside sends your new screenshots to your phone, if you turn that on in Settings.</string>
  <key>NSCameraUsageDescription</key><string>Nearside sends your phone's camera to the Nearside Camera webcam, while an app uses it.</string>
  <key>NSMicrophoneUsageDescription</key><string>Phone apps in Mac windows (calls, voice messages) hear this Mac's microphone while they record.</string>
  <key>NSLocalNetworkUsageDescription</key><string>Nearside connects to your Android phone over this Wi-Fi network (Wireless debugging).</string>
  <key>NSBonjourServices</key>
  <array>
    <string>_adb-tls-connect._tcp</string>
    <string>_adb-tls-pairing._tcp</string>
  </array>
</dict>
</plist>
PLIST

# The camera extension ("Nearside Camera"), only when its Developer ID provisioning profiles are
# here to sign it with (sign-app.sh): macOS won't load it otherwise, so plain builds leave it out.
PROFILES="${NEARSIDE_PROFILES:-$HOME/nearside-profiles}"
# The Apple developer team that signs the camera (forks: put yours in scripts/team-id).
TEAM_ID="$(tr -d '[:space:]' < "$MAC_DIR/scripts/team-id")"
# Nearside Dev never has it: the extension and its profiles belong to the released app.
if [[ "$FLAVOR" == release && -f "$PROFILES/app.provisionprofile" && -f "$PROFILES/camera.provisionprofile" ]]; then
  swift build -c release --product NearsideCamera
  EXT="$APP/Contents/Library/SystemExtensions/dev.nearside.mac.camera.systemextension"
  mkdir -p "$EXT/Contents/MacOS"
  cp "$BIN_DIR/NearsideCamera" "$EXT/Contents/MacOS/dev.nearside.mac.camera"
  cat > "$EXT/Contents/Info.plist" <<EXTPLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleName</key><string>Nearside Camera</string>
  <key>CFBundleDisplayName</key><string>Nearside Camera</string>
  <key>CFBundleIdentifier</key><string>dev.nearside.mac.camera</string>
  <key>CFBundleExecutable</key><string>dev.nearside.mac.camera</string>
  <key>CFBundlePackageType</key><string>SYSX</string>
  <key>CFBundleShortVersionString</key><string>$VERSION</string>
  <key>CFBundleVersion</key><string>$BUILD</string>
  <key>LSMinimumSystemVersion</key><string>14.0</string>
  <key>NSSystemExtensionUsageDescription</key><string>Your phone's camera as a webcam: "Nearside Camera" in FaceTime, Zoom and browsers.</string>
  <key>CMIOExtension</key>
  <dict>
    <key>CMIOExtensionMachServiceName</key><string>$TEAM_ID.dev.nearside.mac.camera</string>
  </dict>
</dict>
</plist>
EXTPLIST
  codesign --force --sign - "$EXT"
elif [[ "$FLAVOR" == release ]]; then
  echo "note: no provisioning profiles in $PROFILES: building without the camera extension"
fi

# Ad-hoc signature so macOS will run it locally. Release builds need a Developer ID + notarization.
codesign --force --sign - --entitlements "$MAC_DIR/Nearside.entitlements" "$APP"
echo "Built $APP"
