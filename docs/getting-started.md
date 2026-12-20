# Getting started

Installing Nearside, choosing a setup, and building it from source. What each feature does is in
[Features](features.md); fixes for common problems are in the
[guides](https://ramiejleh.github.io/Nearside/guides/).

## Requirements

| | |
|---|---|
| **Mac** | macOS 14 Sonoma or later |
| **PC** | Windows 11, or Windows 10 22H2 (x64 or Arm; [untested, no webcam](#windows-10)) |
| **Phone** | Android 11 or later, on the same Wi-Fi network (or plugged in by USB once paired) |

## Install

### Mac

[Download Nearside for Mac](https://github.com/ramiejleh/Nearside/releases/latest/download/Nearside-mac.zip) (always the newest
version), unzip it and move Nearside to Applications. If you open it from Downloads, it offers
to move itself there. Or, with [Homebrew](https://brew.sh):

```sh
brew tap ramiejleh/tap
brew install --cask ramiejleh/tap/nearside
```

Releases are signed and notarised by Apple. Nearside checks for updates by itself, and
**Settings → General → Check for Updates…** checks now.

### Windows

[Download Nearside for Windows](https://github.com/ramiejleh/Nearside/releases/latest/download/Nearside-windows-x64.exe) (or
[for Arm PCs](https://github.com/ramiejleh/Nearside/releases/latest/download/Nearside-windows-arm64.exe)) and run it. A winget package will follow.

**The installer isn't code-signed yet.** A code-signing certificate costs money every year, so for
now Windows shows "Windows protected your PC" when you run it: choose **More info**, then **Run
anyway**. To check the download, compare its SHA-256 checksum with the `.sha256` file next to it
in the release (`Get-FileHash Nearside-<version>-x64.exe` in PowerShell). Updates are still
checked: each one is verified against Nearside's own update key before it installs.
[Support on Ko-fi](https://ko-fi.com/ramiejleh) helps pay for the certificate.

It installs for everyone on the PC (it asks for an administrator once, for the webcam). Nearside
checks for updates by itself; **Check for updates** in its notification-area menu checks now.

With Wireless debugging, when either app updates, it updates the phone app too. Without it, the
computer offers each phone-app update, and the phone asks before installing it.

## Two ways to set up

The first launch opens a setup assistant, which asks how to connect. Both ways pair with a QR code
your computer shows, and you can switch later in **Settings → Phone** without pairing again.

| | With Wireless debugging (recommended) | Without Wireless debugging |
|---|---|---|
| **On the phone** | Developer options and Wireless debugging | The Nearside app only |
| **Phone app** | Installed and updated by the computer | Downloaded from the pairing page; updates offered by the computer |
| **Features** | All of them | Notifications, texts, incoming calls, contacts and recent calls, now playing, photos and screenshots, files and links, clipboard to the phone, phone status |
| **Connection** | Wi-Fi or USB | Wi-Fi |

The full list, with what each way includes, is on the
[website](https://ramiejleh.github.io/Nearside/#features).

### With Wireless debugging

1. On the phone, open **Settings → About phone** and tap **Build number** seven times. This turns
   on **Developer options**.
2. In **Developer options**, turn on **Wireless debugging**, then tap **Pair device with QR code**
   and scan the code your computer shows.
3. The computer installs the phone app and does the rest.

On Xiaomi, Redmi and POCO phones, turn on two more switches first; see
[their guide](https://ramiejleh.github.io/Nearside/guides/#xiaomi).

Wireless debugging accepts only computers you pair with it, and Nearside pins the phone's key at
pairing, so no other device can stand in for it. [security.md](security.md) has the details.

### Without Wireless debugging

1. Scan the code your computer shows with the phone's camera, and tap the link.
2. The page that opens has the Nearside app. Download and install it, then come back to the page.
   If Android blocks the install, see
   [this guide](https://ramiejleh.github.io/Nearside/guides/#install-blocked).
3. Tap **Open Nearside**, then **Pair**. The app then asks for what its features need:
   notifications first, then texts, calls, photos and running in the background.

Features that need Wireless debugging show dimmed on the computer. Clicking one, or **Get More
Features…** in **Settings → Phone**, starts the steps for turning it on; the phone stays paired.

## Build it yourself

To build the Mac app from source you need Xcode 26 or later and Android Studio (Gradle uses its
bundled JDK).

```sh
git clone https://github.com/ramiejleh/Nearside.git
cd Nearside
export JAVA_HOME="/Applications/Android Studio.app/Contents/jbr/Contents/Home"
(cd android && ./gradlew assembleDebug)   # the phone app, bundled into the Mac app
mac/scripts/bundle.sh                     # builds mac/build/Nearside Dev.app
open "mac/build/Nearside Dev.app"
```

On Windows you need the Swift toolchain, the Visual Studio Build Tools and the .NET 10 SDK; see
[Developing on Windows](development-windows.md). To work on Nearside, start with
[development.md](development.md).

## What's tested, and where

Everything below is tested with **one phone**: a **Google Pixel 9 Pro on Android 17 beta
(API 37)**, with a **MacBook Air (Apple M5) on macOS 27.0.1** and a **Windows 11 PC (x64)**, over
Wi-Fi and over USB. Nothing else has been tested yet: other phones, Android 11 to 16, macOS 14 to
26, Intel Macs and Arm PCs may work, or may not.

**Phones:** the [device matrix](devices.md) lists every phone tried so far, feature by feature;
for now, two Pixels. Tried another?
[Send a device report](https://github.com/ramiejleh/Nearside/issues/new?template=device_report.yml),
whether it worked or not, and it becomes a row there.

| Feature | Mac (macOS 27) | Windows 11 | Notes |
|---|---|---|---|
| Clipboard, both ways, with history | Tested | Tested | |
| Notifications, with buttons and replies | Tested | Tested | |
| Text messages (SMS) | Tested | Tested | RCS stays in Google Messages |
| Files, both ways | Tested | Tested | |
| Phone apps in computer windows, with sound | Tested | Tested | Uses Android's virtual devices |
| The computer's microphone in app windows | Tested | Tested | WhatsApp and Messenger calls |
| Phone status (battery, signal, network) | Tested | Tested | |
| Photos and screenshots | Tested | Tested | |
| Incoming calls: answer, decline, reply | Tested | Tested | Phone, WhatsApp and Messenger calls |
| Phone calls through the computer (sound and microphone) | Tested | Tested | Uses the in-call audio paths Pixel's Call Screen uses |
| Phone camera as a webcam, back and front | Tested | Tested | Mac: release builds only (needs Apple signing) |
| USB cable | Tested | Tested | |
| Wi-Fi (Wireless debugging) | Tested | Tested | |
| Without Wireless debugging: pairing, and each feature | Tested | Tested | New in 0.9 |
| Calls window: contacts, recent calls, calling | Tested | Tested | New in 0.9 |
| Phone-app windows at 90 or 120 frames a second | Not yet | Not yet | Android 14 or later |
| Muting notifications, the Notifications tab | Not yet | Not yet | New |

### Windows 10

Nearside installs on **Windows 10 22H2** (x64 or Arm), but it **hasn't been tested there yet**.
If you try it,
[send a device report](https://github.com/ramiejleh/Nearside/issues/new?template=device_report.yml),
whether it worked or not. Compared with Windows 11:

- **No webcam.** Windows 10 has no virtual cameras, so the phone camera can't show up in other
  apps. Settings shows it as "Needs Windows 11". Everything else is the same as on Windows 11.
- **It looks a little different.** Windows have a plain background instead of Windows 11's Mica,
  and a few icons may look different.
- **No support from Microsoft.** Windows 10 22H2 no longer gets updates from Microsoft, and .NET
  (which Nearside runs on) doesn't list it among its supported systems. Nearside may stop
  supporting it if a later feature needs Windows 11.

## Status

Nearside is **alpha** software. It's built and used daily on a Pixel 9 Pro (Android 17 beta)
with a MacBook Air (macOS 27) and a Windows 11 PC. Its known limitations are listed in
[Features](features.md#known-limitations).
