<div align="center">

<img src="mac/Resources/AppIcon.png" width="128" height="128" alt="Nearside icon">

# Nearside

**Continuity the way it was meant to be.**<br>
Your Android phone on your Mac or Windows PC.

[![License: AGPL v3](https://img.shields.io/badge/license-AGPL%20v3-blue.svg)](LICENSE)
[![CI](https://github.com/ramiejleh/Nearside/actions/workflows/ci.yml/badge.svg)](https://github.com/ramiejleh/Nearside/actions/workflows/ci.yml)
[![Status: alpha](https://img.shields.io/badge/status-alpha-orange)](docs/getting-started.md#status)

[![Download for Mac](https://img.shields.io/badge/Download_for-Mac-1C1C1F?style=for-the-badge&logo=apple&logoColor=white)](https://github.com/ramiejleh/Nearside/releases/latest/download/Nearside-mac.zip)
[![Download for Windows](https://img.shields.io/badge/Download_for-Windows-0078D4?style=for-the-badge&logo=windows11&logoColor=white)](https://github.com/ramiejleh/Nearside/releases/latest/download/Nearside-windows-x64.exe)
[![Download for Arm PCs](https://img.shields.io/badge/Windows-Arm_PCs-0078D4?style=for-the-badge&logo=windows11&logoColor=white)](https://github.com/ramiejleh/Nearside/releases/latest/download/Nearside-windows-arm64.exe)

[Website](https://ramiejleh.github.io/Nearside/) | [Features](docs/features.md) | [FAQ](docs/faq.md) | [Documentation](#documentation)

<br>

<img src="docs/images/nearside-desktop.png" width="900" alt="A MacBook with Nearside in use: the phone's home screen and Calculator open as phone-size Mac windows, WhatsApp at tablet size, and Nearside's panel open from the menu bar with recent photos and clipboard history">

<sub>Real Nearside windows on an illustrated desktop, with sample content.</sub>

</div>

---

Nearside opens your phone's apps in their own windows on your computer, and brings over the
rest: clipboard, notifications, texts, calls, photos and files. It connects over Wi-Fi or USB,
directly, with no account and no server in between. It's free and open source.

## Features

<img src="docs/images/panel.png" width="330" align="right" alt="Nearside's menu-bar panel showing clipboard history from the phone and the Mac (sample clips)">

- **Phone apps in windows.** Each app in its own window: in the Dock, ⌘-Tab and Spotlight on a
  Mac, on the taskbar, Alt+Tab and the Start menu on a PC. Phone, foldable or tablet size, with
  sound per window. Close the window and the app is back on your phone.
- **Works with the phone locked**, behind Touch ID or Windows Hello.
- **A launcher** for every phone app: ⌥⌘P on a Mac, Ctrl+Alt+N on a PC.
- **Clipboard** both ways, with a searchable history. Items password managers mark as concealed
  are never kept.
- **Notifications** as native ones, with their replies and buttons. Dismiss on one, gone on
  both. Mute any app, or all of them for a while.
- **Calls** ring on the computer and talk through its microphone and speakers: phone calls and
  WhatsApp, Messenger or Signal.
- **Text messages** in a Messages window.
- **Photos and screenshots**: the newest in the panel, to drag out or open.
- **Files** both ways, by drag and drop or Android's share sheet.
- **Webcam**: the phone's camera in FaceTime, Teams, Zoom or a browser.
- **Phone status**: battery, signal and network.
- **Wi-Fi or USB**, switching by itself.

<br clear="right">

<p align="center">
  <img src="docs/images/launcher.png" width="700" alt="Nearside's launcher on a Mac: a search field and every app on the phone, ready to open in its own window">
</p>

Every feature, the keyboard shortcuts and what differs on Windows: [docs/features.md](docs/features.md).

## Install

You need macOS 14 or later, or Windows 11, and a phone with Android 11 or later on the same Wi-Fi.

1. **Download** Nearside [for Mac](https://github.com/ramiejleh/Nearside/releases/latest/download/Nearside-mac.zip)
   (open the zip, drag Nearside to Applications) or
   [for Windows](https://github.com/ramiejleh/Nearside/releases/latest/download/Nearside-windows-x64.exe)
   ([Arm](https://github.com/ramiejleh/Nearside/releases/latest/download/Nearside-windows-arm64.exe)).
   On a Mac you can also use Homebrew:

   ```sh
   brew tap ramiejleh/tap
   brew install --cask ramiejleh/tap/nearside
   ```

2. **Open it.** It shows a QR code.
3. **On the phone**, go to **Developer options → Wireless debugging → Pair device with QR code**
   and scan it. No Developer options? Tap **Build number** seven times in **Settings → About
   phone**.

The computer installs the phone app. Both update themselves.

> [!NOTE]
> The Windows installer isn't code-signed yet, as a certificate costs money every year. Windows
> warns when you run it: choose **More info**, then **Run anyway**. Each release lists its
> SHA-256 checksums. The Mac app is signed and notarised by Apple.

Nearside is tested daily on a Pixel 9 Pro with a Mac and a Windows PC. Other phones are listed in
the [device matrix](docs/devices.md) as people report them.

## Documentation

- [Getting started](docs/getting-started.md): requirements, install, building from source,
  project status
- [Features](docs/features.md): everything Nearside does, with shortcuts
- [FAQ](docs/faq.md)
- [Tested phones](docs/devices.md)
- [Architecture](docs/architecture.md): how the computer app, the helper and the phone app fit
  together
- [Security design](docs/security.md) and the [security policy](SECURITY.md)
- [Phone-app stream protocol](docs/display-protocol.md)
- [Development](docs/development.md), on the [Mac](docs/development-mac.md) and on
  [Windows](docs/development-windows.md)
- [Adding a platform](docs/adding-a-platform.md), such as Linux
- [Releasing](docs/releasing.md)

## Contributing

Issues and pull requests are welcome; see [CONTRIBUTING.md](CONTRIBUTING.md) and the
[code of conduct](CODE_OF_CONDUCT.md). A
[device report](https://github.com/ramiejleh/Nearside/issues/new?template=device_report.yml)
from a phone other than a Pixel is as useful as code.

## Support

Nearside is free, with no ads and no paid tier. Sponsorship pays for the Windows code-signing
certificate first.

[![Sponsor on GitHub](https://img.shields.io/badge/Sponsor_on-GitHub-ea4aaa?logo=githubsponsors&logoColor=white&style=for-the-badge)](https://github.com/sponsors/ramiejleh)
[![Support on Ko-fi](https://img.shields.io/badge/Support_on-Ko--fi-FF5E5B?logo=kofi&logoColor=white&style=for-the-badge)](https://ko-fi.com/ramiejleh)

## Acknowledgements

- **[scrcpy](https://github.com/Genymobile/scrcpy)** by Genymobile and Romain Vimont
  (Apache-2.0). The helper's system workarounds, hidden-API wrappers, encoder setup, input
  injection and UHID keyboard are adapted from it.
- **[Android Open Source Project](https://source.android.com/)** (Apache-2.0). The adb client
  follows AOSP's adb protocol, pairing and key code.
- **[Shizuku](https://github.com/RikkaApps/Shizuku)** by RikkaApps. The shell-helper Binder
  handshake follows its approach.
- **[SwiftNIO SSL](https://github.com/apple/swift-nio-ssl)** and
  **[BoringSSL](https://boringssl.googlesource.com/boringssl/)** provide the TLS and SPAKE2
  cryptography under the adb client, with [SwiftNIO](https://github.com/apple/swift-nio), Swift
  Atomics, Swift Collections and Swift System.
- On Windows, **[FFmpeg](https://ffmpeg.org/)** (LGPL) decodes video and sound,
  **[WinSparkle](https://winsparkle.org/)** installs updates, and the
  **[Windows App SDK](https://github.com/microsoft/WindowsAppSDK)** draws the interface.
- **[KDE Connect](https://kdeconnect.kde.org/)**, which showed for years that phones and
  computers should work together.

Full attributions are in [NOTICE](NOTICE). Android is a trademark of Google LLC; iPhone, Mac,
macOS and Continuity are trademarks of Apple Inc.; Windows is a trademark of Microsoft
Corporation. Nearside is not affiliated with any of them.

## License

[GNU Affero General Public License v3.0](LICENSE) or later. Copyright 2026 The Nearside
contributors.

You may use, change and share Nearside freely. If you distribute it, or a changed version, or let
people use a changed version over a network, you must release your source code under the same
licence. The code adapted from scrcpy and AOSP stays under its Apache 2.0 notices.
