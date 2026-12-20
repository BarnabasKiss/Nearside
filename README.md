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

<!-- features:start -->
- **Phone apps in windows.** Each app in its own window, in the Dock and ⌘-Tab on a Mac or the taskbar and Alt+Tab on a PC, at phone, foldable or tablet size, with its own sound. *(Needs Wireless debugging)*
- **Works with the phone locked.** Phone apps open while the phone stays locked in your pocket, behind Touch ID or Windows Hello on the computer. *(Needs Wireless debugging)*
- **A launcher.** Every phone app one shortcut away: ⌥⌘P on a Mac, Ctrl+Alt+N on a PC. *(Needs Wireless debugging)*
- **Notifications.** Your phone's notifications as native ones, with their replies and buttons. Dismiss on one, gone on both. Mute any app, or all of them for a while.
- **Text messages.** Read and send SMS, and see picture and group messages, in a Messages window.
- **Incoming calls.** Phone calls and WhatsApp, Messenger or Signal calls ring on the computer: answer, decline, or decline with a text.
- **Contacts and recent calls.** Your contacts, with their pictures, and recent calls in a Calls window.
- **Calls through the computer.** Place a call from the Calls window, a text or a copied number, and talk through the computer's microphone and speakers. *(Needs Wireless debugging)*
- **Clipboard.** Copy on one, paste on the other, with a searchable history. Items password managers mark as concealed are never kept. *(Without Wireless debugging: from the computer to the phone; from the phone, share text to Nearside.)*
- **Photos and screenshots.** The phone's newest photos in the panel and all of them in a Photos window, to drag out or open. Screenshots can land on the other device by themselves.
- **Files and links.** Send files both ways, by drag and drop or Android's share sheet. Share a link or some text from the phone and it's on the computer.
- **The phone's folders.** The phone's Download and Documents folders in a Files window, to open, drag out or drop into. *(Needs Wireless debugging)*
- **Now playing.** What's playing on the phone, in the panel, with play, pause and skip, and on the computer's own media keys.
- **Phone status.** Battery, signal and network in the menu bar or notification area, and a note when the battery runs low.
- **Webcam.** The phone's camera in FaceTime, Teams, Zoom or a browser. *(Needs Wireless debugging)*
- **Wi-Fi or USB.** Plug in a cable and the computer switches to it, then back to Wi-Fi when you unplug. *(Needs Wireless debugging)*

Nearside works with or without Android's Wireless debugging. Without it, Nearside needs only its
phone app, and you can turn it on later without pairing again: see [Getting started](docs/getting-started.md#two-ways-to-set-up).
<!-- features:end -->

<br clear="right">

<p align="center">
  <img src="docs/images/launcher.png" width="700" alt="Nearside's launcher on a Mac: a search field and every app on the phone, ready to open in its own window">
</p>

Every feature, the keyboard shortcuts and what differs on Windows: [docs/features.md](docs/features.md).

## Install

You need macOS 14 or later, or Windows 11 (Windows 10 22H2 also works, untested and without the
webcam: see [Windows 10](docs/getting-started.md#windows-10)), and a phone with Android 11 or later on the same Wi-Fi.

1. **Download** Nearside [for Mac](https://github.com/ramiejleh/Nearside/releases/latest/download/Nearside-mac.zip)
   (open the zip, drag Nearside to Applications) or
   [for Windows](https://github.com/ramiejleh/Nearside/releases/latest/download/Nearside-windows-x64.exe)
   ([Arm](https://github.com/ramiejleh/Nearside/releases/latest/download/Nearside-windows-arm64.exe)).
   On a Mac you can also use Homebrew:

   ```sh
   brew tap ramiejleh/tap
   brew install --cask ramiejleh/tap/nearside
   ```

2. **Open it** and choose a setup. Both pair with a QR code the computer shows.
   - **With Wireless debugging** (recommended): on the phone, go to **Developer options → Wireless debugging →
     Pair device with QR code** and scan it. The computer installs the phone app and keeps it up
     to date. No Developer options? Tap **Build number** seven times in **Settings →
     About phone**.
   - **Without Wireless debugging**, with no developer options: scan the code with the phone's camera. The page
     it opens has the Nearside app to install, then pairs it. Allow what the app asks for, for
     the features you want. The computer offers each update, and the phone asks before
     installing it.

You can switch setups later in Settings, without pairing again.

> [!NOTE]
> The Windows installer isn't code-signed yet, as a certificate costs money every year. Windows
> warns when you run it: choose **More info**, then **Run anyway**. Each release lists its
> SHA-256 checksums. The Mac app is signed and notarised by Apple.

Nearside is tested daily on a Pixel 9 Pro with a Mac and a Windows PC. Other phones are listed in
the [device matrix](docs/devices.md) as people report them. Setting up a Xiaomi, Redmi or POCO
phone, or something not working? See the [guides](https://ramiejleh.github.io/Nearside/guides/).

## Documentation

- [Getting started](docs/getting-started.md): requirements, install, the two setups, building
  from source, project status
- [Guides](https://ramiejleh.github.io/Nearside/guides/): some phones' settings, and fixing common
  problems
- [Features](docs/features.md): everything Nearside does, with shortcuts
- [FAQ](docs/faq.md)
- [Tested phones](docs/devices.md)
- [Architecture](docs/architecture.md): how the computer app, the phone app and its helper fit
  together, over Wireless debugging or the direct link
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

<!-- Back once GitHub Sponsors approves the account:
[![Sponsor on GitHub](https://img.shields.io/badge/Sponsor_on-GitHub-ea4aaa?logo=githubsponsors&logoColor=white&style=for-the-badge)](https://github.com/sponsors/ramiejleh)
-->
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
