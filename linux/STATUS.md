# Linux port: status and open items

Last updated 2026-12-04. Tested on Fedora 45, KDE Plasma 6 (Wayland), Nothing Phone 3 (A024).

## Works, checked with the phone

- Pairing (QR code from Wireless debugging → Pair device with QR code), installing the phone app
  (upstream's signed release APK, `linux/scripts/fetch-apk.sh`), connecting over Wi-Fi.
- Reconnecting after a restart (mDNS finds the phone's new debugging port).
- The phone's notifications as KDE notifications.
- adb over USB (`linux/Spike`: `nearside-spike usb-shell`), repeated connections included.
- Quitting: the tray's Quit and stop signals (SIGTERM, SIGINT, SIGHUP) exit cleanly.

## Built, not yet tried with the phone

Each has a test mode or demo where noted; all need a real check.

1. Phone and app windows (Ctrl+Alt+N): picture, pointer as touch, scroll, keys, typing, paste,
   sound, phone/foldable/tablet sizes; smooth motion (`Video/Smoother.cs`), the keyboard layout
   told to the phone, minimised windows going back to the phone after Settings' minutes.
   (`--video-test`, `--sound-test`, `--demo --app-window`)
2. Calls and the microphone; Messages. (`--demo` shows both)
3. Clipboard with the phone, both ways (checked on this PC only: copies, own writes, password
   manager copies skipped).
4. Notification inline reply from KDE, and dismissing on the PC clearing it on the phone.
5. Recent photos and sending/receiving files from the panel (dragging a photo out isn't ported).
   The panel's icon row (Apps, Messages, Calls, Files, Send, Settings), locked buttons and "Get More
   Features" in the simple setup, See all. The panel doesn't stay open for a file picked up in
   another app after it closed (XWayland can't see the mouse button over Wayland windows).
6. The engine over USB (the spike works; the app's switch from Wi-Fi to the cable is untested).
7. Media controls in Plasma's media widget (MPRIS), with cover art.
8. Phone-app entries in the application menu (`desktop-file-validate` passes on test output).
9. Panel and call card placement on Wayland (KWin may ignore the positions asked for).
10. The password prompt before phone apps, texts, calls, photos and files show (polkit policy
    installed), and locking again when the screen locks or the computer sleeps.
10a. Upstream 0.9.8's setup and settings (checked in `--demo` only): the choice of two setups and
    the simple setup's pairing code, the six settings tabs, Save Logs with the phone's logs,
    changing the launcher's shortcut through kglobalaccel, the keyboard layout sent to phone apps
    (read from KDE's kxkbrc or localectl).
10b. Calls window (contacts with pictures, recent calls, keypad, "Calling…"), Photos window, Files
    window (open, save, refresh, drop in to copy), MMS pictures and groups in Messages, and
    "Send to your phone (Nearside)" in Dolphin's right-click menu. Dragging photos and files out
    (`PhotoTiles.Draggable`) is untested on XWayland → Dolphin.

## Needs the user

11. Webcam: Secure Boot rejects the akmod-built v4l2loopback. Enroll akmods' key once:
    `sudo kmodgenca -a`, `sudo mokutil --import /etc/pki/akmods/certs/public_key.der`, reboot →
    Enroll MOK, then `sudo akmods --force && sudo modprobe v4l2loopback`.
    Config files: `linux/modprobe/` (see PORTING.md, "Installing the system pieces").
12. Hardware video decoding (optional; software does 60 fps at ~1.3 ms a frame):
    `sudo dnf swap mesa-va-drivers mesa-va-drivers-freeworld`.

## Not done

13. Packaging: no RPM, AppImage or Flatpak. The app runs from `linux/App/bin/...`, so updating
    means rebuilding, and "start at login" and phone-app shortcuts point at the build folder.
    `Updates.cs` only links to the release page.
14. "Mute notifications from {app}" inside a KDE notification (freedesktop notifications have no
    menu); the panel's notification card offers it.
15. Docs upstream's checklist asks for: `docs/development-linux.md`, Linux in the README's support
    matrix and requirements.
16. The phone's wording: upstream's phone app knows only "mac" and "windows" (`desktopKind` in
    `android/.../helper/Main.kt`), so Linux says it's a PC (`osName` "windows"). A proper fix is a
    small upstream change (a "linux" kind, worded "your computer" or "your PC").
17. Dev-only: `DevTests.cs` still ends with `Environment.Exit` (the exit crash fixed in
    `App.axaml.cs` can happen there; only affects the test modes).
