# Nearside for Linux: design

A Linux port of Nearside kept as a fork (`BarnabasKiss/Nearside`, branch `linux`) of
`ramiejleh/Nearside`, so upstream's engine fixes and features keep flowing in. It follows
upstream's own guide, [docs/adding-a-platform.md](../docs/adding-a-platform.md).

Target: Fedora (KDE Plasma 6, Wayland), a Nothing Phone 3 (Android 15+), full feature parity with
the Windows app.

## Rule one: touch upstream files as little as possible

Every line changed in an upstream file is a future merge conflict. So:

| Kind of change | Where |
|---|---|
| New Linux code | `linux/**`, new `*+Linux.swift` files in `core/Sources/NativeAdb` |
| Upstream files | Only one-line guards (`#if !os(Windows)` → `#if !os(Windows) && !os(Linux)`) |
| The bridge (`windows/Sources/NearsideBridge`) | Reused **unchanged**, symlinked into `linux/Sources` |
| The Windows app's structure | Mirrored file by file in `linux/App`, so its commits port by diff |

No new system libraries are linked by `core/`: Linux's mDNS (`libdns_sd` from Avahi) is loaded with
`dlopen`, and USB talks to usbfs directly. So `core/Package.swift` stays upstream's, and upstream's
`core-linux` CI (a bare `swift` container) keeps passing.

## Layers

```
android/                     unchanged; the signed release APK is taken from upstream's release
core/                        upstream engine + TCPSocket/Discovery/USB +Linux.swift
windows/Sources/NearsideBridge  upstream C API, reused unchanged on Linux
linux/
  Package.swift              Swift: NearsideBridge (symlink) + WindowsPlatform (the Linux one)
  Sources/WindowsPlatform/   the Platform for Linux. It keeps the module and class name the bridge
                             imports (`WindowsPlatform`), so the bridge needs no edits.
  App/                       C# Avalonia app, mirroring windows/App file for file
  scripts/                   build, run, fetch-apk, sync-upstream, package
  PORTING.md                 Windows file → Linux file map; how to port an upstream feature
```

### Swift side

- `TCPSocket+Linux.swift`: POSIX sockets (Glibc), as the Mac's.
- `Discovery+Linux.swift`: `DNSServiceBrowse`/`Resolve` from Avahi's `libdns_sd` (hosts resolve via nss-mdns),
  `dlopen`ed.
- `USB+Linux.swift`: `/sys/bus/usb/devices` to find class ff/42/01, usbfs ioctls for bulk transfers.
  Needs a udev rule (Fedora's `android-udev-rules` or ours) so the user can open the device.
- `linux/Sources/WindowsPlatform`: clipboard (`wl-paste --watch` / `wl-copy`, X11 fallback
  `xclip`; skips KDE's `x-kde-passwordManagerHint: secret`), screenshots
  (`~/Pictures/Screenshots`), `markDownloaded` (`user.xdg.origin.url` xattr), reveal
  (`org.freedesktop.FileManager1.ShowItems`), network changes. Notifications, video, sound and the
  microphone are the bridge's hooks, filled in by the C# app, as on Windows.
- Main-queue pump: libdispatch on Linux exposes the main queue as an eventfd
  (`_dispatch_get_main_queue_handle_4CF`). The Linux module exports `nearside_linux_wake_fd` and
  `nearside_linux_drain`; the app watches the fd from its UI loop.

### C# side (`linux/App`, Avalonia 11, .NET 10)

| Windows | Linux |
|---|---|
| WinUI 3 windows, XAML | Avalonia windows |
| Tray icon (Shell_NotifyIcon) | Avalonia `TrayIcon` (StatusNotifierItem on KDE) |
| App notifications | `org.freedesktop.Notifications` over D-Bus (Tmds.DBus.Protocol); inline reply via KDE's `inline-reply` |
| FFmpeg + D3D11 | FFmpeg (FFmpeg.AutoGen, same as Windows) + VA-API, drawn with OpenGL (NV12 shader) |
| WASAPI out / mic | PipeWire through `libpulse-simple` (pipewire-pulse), Opus via FFmpeg as on Windows |
| SystemMediaTransportControls | MPRIS over D-Bus |
| Start-menu shortcuts | `.desktop` files in `~/.local/share/applications` |
| Windows Hello (AuthGate) | polkit (`pkcheck --allow-user-interaction`) |
| Startup (Run key) | XDG autostart `.desktop` |
| Registry settings | `~/.config/Nearside/app.json` |
| WinSparkle | a check of the fork's GitHub releases |
| Media Foundation camera | `v4l2loopback` device fed by the app |
| Ctrl+Alt+N global hotkey | KDE global shortcut through `org.kde.kglobalaccel` / a `.desktop` action |
| Virtual keys | Avalonia keys mapped to Windows VK codes, so `WindowsKeyMap` in core is reused |

## Getting upstream updates

1. `linux/scripts/sync-upstream.sh`: fetches `upstream`, merges `upstream/main` into `linux`,
   builds the engine and the app, runs `swift test`, and lists what upstream changed in
   `windows/App` and `mac/Sources` since the last sync: the interface features to port.
2. `PORTING.md` maps each Windows file to its Linux twin, so a Windows-side commit is ported by
   reading its diff and applying it to the twin.
3. A scheduled GitHub Action on the fork looks for new upstream commits once a day and fails once
   per new upstream state, with the list from step 1 in its summary. It does not merge: its token
   may not push changes to workflow files.
4. The phone app is upstream's signed release APK (from `Nearside-mac.zip`), so the phone side
   updates with no work here.

## Milestones

1. Fork, sync tooling, toolchain.
2. Transport: sockets, mDNS, USB; console check that pairs and runs `shell`.
3. Platform + bridge build; app shell: tray, panel, setup/pairing, settings. Clipboard and
   notifications end to end.
4. Phone and app windows: video, input, sound.
5. Calls, microphone, Messages, launcher, photos, files, media controls.
6. Webcam (v4l2loopback), shortcuts, autostart, lock gate, packaging, CI.
