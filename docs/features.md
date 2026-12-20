# Features

Everything Nearside does, in detail. Each section describes the Mac; the Windows app has the same
features, with its differences noted under each. For installing and setting up, see
[Getting started](getting-started.md).

Nearside works with or without Android's Wireless debugging. With it, Nearside has every feature
here. Without it, Nearside needs only its phone app; sections that need Wireless debugging say
so, and on the computer those features show dimmed, with **Get More Features…** to turn it on. The
short list, with a switch between the two, is on the [website](https://ramiejleh.github.io/Nearside/#features)
(written from [features.json](features.json)).

## Phone apps on your computer

**Needs Wireless debugging.** Any app on your phone opens in its own window on your computer, or you can open a whole second
phone with its own home screen.

- **Real windows.** They work with the Dock, ⌘-Tab, Mission Control and Spotlight, plus a
  launcher (⌥⌘P) with your recent and favourite apps. Optionally each phone app also becomes a
  small Mac app, so Raycast, Alfred and Launchpad find it.
- **The phone window.**
  - Nearside's own home screen with a dock.
  - Recents built from snapshots of your apps.
  - A notification panel (⌘3): open, reply, use a notification's buttons, or dismiss it.
- **A Back button** beside every window, as well as ⌘[ (Esc on Windows). On an app's first
  screen it closes the app, as on the phone.
- **Phone, foldable and tablet sizes.** Apps lay themselves out for each, exactly as they would
  on that device.
- **Input that feels native.** Trackpad scrolling with real flings, pinch, right-click and
  hover. Your Mac keyboard works in its own layout, and ⌘C / ⌘V copy and paste across devices.
  Return sends a message in chat apps, and Shift-Return starts a new line (Settings → Phone apps).
- **Sound** plays on the Mac, per window, or on the phone if you prefer. Apps that record (a
  WhatsApp call, a voice message) hear the Mac's microphone, only while they record.
- **Works with the phone locked** and its screen off. Your Mac asks for Touch ID or your
  password first: after it wakes, every time, or never.
- **Leaves the phone alone.** Windows never take the phone's focus, so you can keep using the
  phone and its keyboard while apps are open on the Mac.
- **Smart about resources.** Windows you aren't looking at slow down or pause. Quality adapts to
  your connection and to how warm the phone is. Windows left hidden can go back to the phone
  after a while.
- **Smooth or responsive.** Smooth evens out Wi-Fi hiccups with a small, adaptive buffer;
  Responsive shows every frame the moment it arrives.
- **Hand-off.** Open the app on the phone and it moves back there. Close the window
  and it's on your phone, where you left it.
- **Up to 120 frames a second** on a fast screen, if your phone runs Android 14 or later and the
  Wi-Fi keeps up (**Settings → Phone apps → Frame rate**).

**On Windows:** each window has its own taskbar button and shows in Alt+Tab. Phone apps can go in
the Start menu, each with a small Nearside badge. The launcher is Ctrl+Alt+N, and Windows Hello
(or your PIN) stands in for Touch ID. The PC decodes on its graphics card (H.264), with Direct3D.

## Clipboard, both ways

Copy on the phone and paste on the Mac, or the other way round. It happens by itself, without
opening anything on the phone.

**Without Wireless debugging:** what you copy on the computer goes to the phone, but Android doesn't let an
ordinary app read the phone's clipboard in the background. To send text from the phone, share it
to Nearside.

- The panel has two tabs: **Notifications**, what's on your phone right now, and **Clipboard**, a
  searchable history that puts any earlier clip back on both clipboards.
- A small card tells you when something arrives.
- Items that password managers mark as concealed are never recorded.
- You can also hide Android's "pasted from your clipboard" message from the Mac.
- While the phone is away, the panel shows nothing of it: only where it is, Settings, and
  **Connect** when another computer has it. Nothing is recorded meanwhile.

## Photos and screenshots

The panel shows your phone's newest photos and screenshots while it's open. Drag one into any
app or folder to get the full file, click to open it, or right-click to save it to the Desktop
or Downloads. "See all" opens every photo on the phone in a window, newest first by month,
where they work the same way. You can also have each new phone screenshot land in Downloads,
and each computer screenshot go to the phone's gallery.

## Files on the phone

**Needs Wireless debugging.** Files in the panel opens the phone's Download and Documents folders in a window, folders first,
then files newest first. Double-click to open a file (documents, pictures, music and video open
in their app; anything else is shown in its folder), drag it out, or right-click to save it to
the Desktop or Downloads. Drop files from the computer on the window to copy them into the
folder it shows.

## Calls

Incoming calls ring on the Mac with Answer, Decline, or decline with a text, for phone calls and
app calls (WhatsApp, Messenger, Signal) alike. Answered or placed on the Mac, a call talks
through the Mac: its sound and the Mac's microphone, the phone's own microphone off. During a
call a small card under the menu-bar icon shows the time, Mute and End, and moves the call to the
phone and back in one click.

**Calls** in the panel opens a Calls window: your contacts, with their pictures, recent calls, and
a keypad. With Wireless debugging, **Call** places the call and you talk through the computer; it says
**Calling…** straight away, while the phone dials. You can also call a number from Messages or
from clipboard history.

**Without Wireless debugging:** calls ring, and you answer, decline or decline with a text; the call then
talks on the phone. The Calls window shows contacts and recent calls, without calling.

**On Windows:** calls ring as a Windows notification, and the in-call card sits above the
notification area.

## Phone camera as a webcam

**Needs Wireless debugging.** Pick "Nearside Camera" in FaceTime, Zoom, a browser or Photo Booth: the phone's back or front
camera, upright however you hold it. The phone's camera is on only while an app uses it, and the
phone says so, with a Stop button. Turn it on in **Settings → Phone apps → Phone camera** (macOS
asks you to allow the camera extension once).

**On Windows:** it's in Teams, Zoom, the Camera app and browsers, installed with the app. Windows 11
only: Windows 10 has no virtual cameras.

## Phone status

The menu bar shows your phone's battery, signal and network (5G, LTE) while it's connected,
and tells you once when its battery runs low.

## Now playing

What's playing on your phone (music, a podcast, a video) shows in the panel with its cover, and
play, pause and skip. Click the cover or title to open the app in a window.

While the phone plays, the computer's own media controls are the phone's: the play and skip keys,
Control Center's Now Playing on a Mac, and the media controls by the volume on Windows. A minute
after it stops, they go back to the computer's own players. **Settings → Notifications → Now
playing** turns that off, and the **Now playing** switch in **Settings → General** turns the whole
feature off.

## Notifications

Your phone's notifications appear as native macOS or Windows notifications, with their buttons
and inline replies. Dismiss one on either device and it's gone on both. **Open on Mac** (**Open
on PC**) opens a notification's app in a window, right where the notification points, and so
does a click on the notification (Settings can make a click open it on the phone instead). The
panel's Notifications tab lists what's on the phone now.

- **Mute** them from the bell in the panel, for 1 to 24 hours or until you turn them back on.
  When it ends, what's still on the phone appears.
- **Choose the apps.** **Settings → Notifications → Apps** has a switch per phone app, or use **Mute
  notifications from…** on a notification. A muted app's notifications never leave the phone for
  that computer (each computer has its own list); its calls still ring.
- **While the phone is away** they're cleared from the computer, and come back quietly when it
  reconnects. After a minute away, its apps also leave Spotlight, Applications or the Start
  menu until it's back.

## Text messages

Read and send SMS in a Messages window on the computer: conversations, threads and new messages.
Return sends, Shift-Return starts a new line.

Picture messages and group conversations (MMS) show there too: pictures in the bubbles (click
one to save it to Downloads) and, in a group, who sent each message. Reply to a group from the
phone. RCS chats stay in Google Messages, where most group chats and photos are today.

## Files

- **To the phone:** drag files onto the menu-bar icon, or onto the drop shelf that slides out
  while you drag toward the top of the screen. On Windows, drop them on the panel. A transfers
  list shows progress.
- **From Finder or Explorer:** right-click files and choose **Services → Send to Phone with
  Nearside**, or on Windows **Send to → Your phone (Nearside)**.
- **To the computer:** use **Send to computer** in Android's share sheet. Files land in your
  Downloads. Share a link (from Chrome, say) and the computer shows it in a notification: click **Open** to
  open it in the browser. Share some text and it's on the computer's clipboard, ready to paste.
- **Into an app:** drop files onto a phone app's window to share them straight into that app.

## Wi-Fi, USB and more than one computer

- **Plug in a USB cable** (with Wireless debugging) and the computer switches to it, then goes back to Wi-Fi when you
  unplug. Windows needs no driver. The panel's status shows a cable icon while it's on USB. If another
  program (adb's server, Android Studio) is using the phone's USB connection, the panel says so
  and Nearside stays on Wi-Fi until that program lets go.
- **After a reboot or a Wi-Fi change**, the phone turns Wireless debugging back on and the
  computer restarts the helper. You do nothing. Without Wireless debugging, the Nearside app
  reconnects by itself.
- **One computer at a time**, unless you choose otherwise. If your Mac has the phone, the PC
  shows where it is, with **Connect** to take it over, and the other way round.
- **Without Wireless debugging:** every computer paired with the phone can use it at once.
- **Several computers at once with Wireless debugging (experimental):** **Settings → Phone**, **Use this
  phone on several computers at once**. While it's on, the computers and the phone's helper log more about what goes where
  (names and counts, never what was copied or what a notification says). The
  switch is kept on the phone, so it applies to every computer paired with it. Then:
  - The clipboard is one for the phone and all of them, and notifications, texts and the
    phone's status show on each. Each computer mutes notification apps for itself.
  - An app can be in one window at a time. Opening it on another computer moves it there, and
    the first window says where it went, with **Bring Back**. The phone window works the same way.
  - Calls ring on every computer; the one that answers gets the sound. The webcam works on one
    computer at a time.
  - **Send to computer** on the phone asks which one, or all of them.
  - Turning it off keeps the phone on the computer you turned it off from.

## Keyboard shortcuts

| Mac | Windows | What it does |
|---|---|---|
| ⌥⌘P | Ctrl+Alt+N | Open the launcher (change it in **Settings → Phone apps**) |
| ⌥⇧⌘P | | Open the phone window |
| ⌘[ | Esc | Back |
| ⌘1, ⌘2, ⌘3 | | Home, Recents, Notifications (phone window) |
| ⌃⌘1, ⌃⌘2, ⌃⌘3 | | Phone, foldable, tablet size |
| ⌘+, ⌘-, ⌘0 | Drag the window's edge | Larger, smaller (⌘0: actual size) |
| ⌃⌘F | | Full screen |
| ⌥⌘I | | Show statistics (frame rate, bitrate, delay) |
| ⌘C, ⌘V | Ctrl+C, Ctrl+V | Copy and paste between the computer and the app |

On Windows the phone window's toolbar has Back, Home, Recents, Notifications and the sizes.

## Help

**Settings → Help** links to short [guides](https://ramiejleh.github.io/Nearside/guides/): setting
up Xiaomi, Redmi and POCO phones, an install Android blocks, a phone the computer can't find,
keeping Nearside running in the background, and switching setups. The phone app lists the same
guides. **Save Logs…** there writes one file with what Nearside did on the computer and, while
connected, on the phone: connection steps, errors, app and device names, never your messages,
notifications or clipboard. Attach it to a GitHub issue.

## Privacy and security

- **Nothing leaves your devices.** There is no server, account or telemetry.
- **Pinned to your phone.** During pairing, the computer pins your phone's TLS key (the pairing
  code authenticates it), so a look-alike device on the network is refused. Over USB, the phone
  must first prove it holds this computer's secret. Without Wireless debugging, the phone and
  the computer pin each other's keys when you scan the code, and talk only over TLS 1.3 on your
  network.
- **Mutual authentication.** The computer and the helper prove to each other that they share a
  per-computer secret, without ever sending it. The helper only trusts the shell user and the
  Nearside app, and phone-app streams need single-use tickets.
- **Touch ID, Windows Hello or your password** before phone apps, texts, calls, photos and files
  are shown, because they work while the phone is locked. The phone always shows that apps are open on your computer, with a
  Stop button.
- **Your data stays yours.** Clipboard history lives in your user account only, readable by you
  alone. Concealed clipboard items are never stored.

The full design and threat model are in [security.md](security.md). Found a vulnerability?
Please report it privately; see [SECURITY.md](../SECURITY.md).

## Known limitations

- Apps that block screen capture (many banking apps) show black in a window. The window says so
  and offers to open the app on the phone.
- Calls on the computer use Android's in-call audio paths (the ones Pixel's Call Screen uses);
  other phones may not offer them, and then a call talks on the phone.
- The Mac webcam needs Nearside from the releases (or your own Apple developer signing, see
  [development-mac.md](development-mac.md)): macOS loads camera extensions only when signed,
  provisioned and notarised.
- The phone's own on-screen keyboard can't show in a window; you type with the computer's.
- The phone works with one computer at a time unless it's shared (see above); **Connect** moves
  it from one to the other.
- Windows: the PC asks the phone for H.264, as Windows' own HEVC decoder is a paid extension.
- The Android app isn't on Google Play, because it needs SMS and notification access that
  Google restricts. Without Wireless debugging you install it from the pairing page, and Play Protect
  may block that until you pause it
  ([guide](https://ramiejleh.github.io/Nearside/guides/#install-blocked)).
- Photos in the panel and the Photos window need Android 13 or later.

How it all works underneath is in [architecture.md](architecture.md).
