# Architecture

How Nearside is put together, and the Android behaviour that shaped it. For the security
design see [security.md](security.md); for the phone-app stream format see
[display-protocol.md](display-protocol.md).

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="images/architecture-dark.png">
  <img src="images/architecture-light.png" alt="How Nearside works: the Mac or PC app with its built-in adb client talks over Wi-Fi with TLS 1.3 or a USB cable to a helper and the Nearside app on the phone. Clipboard, notifications, text messages and files travel both ways; app windows send picture and sound to the computer and receive touch, mouse and keys from it.">
</picture>

## The three pieces

```
Mac or PC app ──(adb over TLS, Wireless debugging)──> helper (shell user) <──(Binder)──> phone app
```

- **Computer app**: the computer's (`mac/`, Swift, a menu-bar app) or Windows' (`windows/`, a
  notification-area app). Both run the same engine (`core/`): `NearsideCore` holds the sync
  engine, protocols and the display, call and camera streams; `NativeAdb` is a complete adb
  client (TLS, pairing, streams, file sync, install, USB) so nothing else needs installing. What
  differs per computer is behind `Platform` (`core/Sources/NearsideCore/Platform.swift`):
  - the Mac's side, `NearsideMac`, decodes video with VideoToolbox, plays and records sound with
    AVAudioEngine, and handles the pasteboard, notifications, screenshots and quarantine;
    `Nearside` is the UI;
  - on Windows the engine is a DLL (`NearsideBridge`) under a C# WinUI 3 app, which decodes with
    FFmpeg and Direct3D 11, plays and records with WASAPI, and handles notifications; see
    [On Windows](#on-windows).

- **Helper** (`android/.../helper/`, Kotlin): a process the computer starts with
  `app_process` from the phone app's own APK, over adb, so it runs as the **shell user**, with the
  rights `adb shell` has. It reads the clipboard in the background, starts activities, creates
  virtual displays, injects input and captures app audio. It listens on the abstract socket
  `nearside-helper`; the computer reaches it through an adb stream (nothing listens on the
  network).
- **Phone app** (`android/.../`, Kotlin): notifications, SMS, the share target, the phone
  window's home screen, and the "apps open on your computer" notification. It talks to the computer
  through the helper.

### Why a shell helper

Android lets no ordinary app read the clipboard in the background (since Android 10), nor show
other apps' screens without asking every session (MediaProjection). The shell user can do
both. This is the technique scrcpy and Shizuku use; Nearside bundles its own helper rather
than depending on either.

### Staying connected

- **Pairing** is Wireless debugging's QR code (or its pairing code), handled natively by the
  computer (TLS 1.3, SPAKE2, AES-GCM, as in AOSP's adb).
- After a reboot or Wi-Fi change Android turns Wireless debugging back on by itself (on a
  trusted network); the computer finds the phone over mDNS (`_adb-tls-connect._tcp`) and restarts
  the helper if needed. It reconnects every 6 h so Android's 7-day adb authorisation never
  lapses.
- **Without mDNS:** some computers never see the phone's mDNS (a PC on a cable, behind a router
  that keeps its Wi-Fi's multicast to the Wi-Fi), and phones don't answer mDNS queries sent to
  them directly. Then the computer tries the phone's last address, and at most every 30 s every
  address of its /24 on the expected port: Wireless debugging's last one (learned on Wi-Fi, or
  over USB with `getprop service.adb.tls.port`), or 47414, where the phone app listens unless
  something else has it (`PhoneAddress`, `Neighbours`). Whatever answers still has to prove the
  pinned key, or the pairing secret.
- **USB:** plugging the paired phone in moves the connection to the cable (native IOUSBHost,
  adb's USB protocol with RSA auth; see security.md for how the phone is proven), and open
  windows resume on it; unplugging falls back to Wi-Fi. The cable is exclusive: if stock adb or
  Android Studio holds the phone's USB connection, Nearside stays on Wi-Fi.
- The computer updates the phone app when its bundled copy is newer (versionCode = commit count).
- **When it can't connect**, the panel says why, from what the last try saw: the phone isn't on
  this network, the computer is offline, the network keeps devices apart, the phone no longer
  accepts this computer's key, or a device answers as the phone with another key. Both key
  problems show only once they repeat. Only the first (the pinned phone itself refusing) puts
  **Set Up Again** first: a device with another key has proven nothing, so it never steers anyone
  into re-pairing. Opening the panel or
  **Try Again** looks at once. A helper that runs but doesn't answer three times in a row is
  stopped and started again, and a phone app that was uninstalled is installed again (once a
  launch).
- **Setup** tries each step after pairing a second time before showing it as failed. The phone
  already trusts the computer by then, so **Try Again** carries on from the failed step without a
  new code (unless the Wi-Fi changed). Pinning the phone's key is the exception: it only happens
  seconds after a code-checked pairing, so a failure there needs a new code.

### App ⇄ helper link

Apps can't open sockets to the shell user (SELinux denies it), but Binder calls work. The
helper calls the app's ContentProvider (`dev.nearside.link`) through
`ActivityManager.getContentProviderExternal` and hands it an `IHelper` Binder; the app answers
with its `IAppCallback` (as Shizuku does). Messages the computer sends that the helper doesn't
handle itself go to the app, and the app's messages go to the computer (types the helper reserves
are refused).

Android 17 freezes the app even while it's a bound notification listener, which queues every
Binder call to it. The helper unfreezes it (`cmd activity unfreeze --sticky`) on every link,
and wakes it with a broadcast after each message.

### Several computers (helper/Computers.kt)

The helper keeps a list of connected computers. Not shared (the default), a new computer takes
over and the list holds one. Shared, a phone-wide setting kept in the shell-only token folder,
each new computer joins the others.

- **Routing:** what the phone sends goes to every computer, except replies. A computer's message
  reaches the app with `"from"` (its id); the app answers with `"to"`, and only that computer
  gets it (texts, thumbnails, pongs, files from the share sheet, which asks which computer).
  Display requests (tickets, the app list, icons) are answered on the link that asked.
- **Clipboard:** a clip from one computer sets the phone's and is passed on to the others.
- **Notifications:** each computer has its own muted apps. The app gets the apps every computer
  mutes; the rest are filtered per computer in the helper, which keeps the latest of each
  notification so a computer that joins or unmutes an app gets what's showing (quietly).
- **Joining:** the app only hears of the first computer and the last one leaving. A computer that
  joins others gets the notifications, calls, status and call state from the helper.
- **Ownership:** windows, the call's sound and the camera belong to the computer whose stream
  opened them, and end when it leaves or loses the phone. A new call stream or camera stream
  from another computer takes over. An app opened on another computer's window moves there; the
  first window gets `TASK_GONE` with that computer's name, and its Bring Back moves it back. The
  phone window is one for the phone, so it moves the same way.
- **Turning it off** with several connected keeps the computer that turned it off; the others are
  taken over.

## Connections and feature modules

Two connections carry the same newline or framed JSON messages, behind one protocol
(`PhoneChannel` in `core/Sources/NearsideCore/Features/Feature.swift`):

- **The helper link** (`HelperLink`, Wireless debugging): adb over TLS to the shell helper, which
  relays to the phone app. Capabilities `app` and `shell`.
- **The direct link** (`DirectChannel`, without Wireless debugging): TLS 1.3 straight to the phone app's
  own listener (`direct/DirectServer.kt`), framed as a 4-byte length, a kind byte (0: JSON, 1: a
  file piece on a stream) and the bytes. Capability `app` only.

Each connection decodes messages on its reader thread; only finished messages reach the main
thread.

**Features** are modules on both sides, with the same ids (`FeatureID` on the computer, the
`id`s in `feature/Features.kt` on the phone):

- `FeatureID` says what each one **requires** (`app`, or `app` and `shell`). Whatever a connection
  can't do shows locked in the interface (`isAvailable`), with the way to turn on Wireless debugging.
- On the computer, a `Feature` owns its message types, and hears when the phone app links and
  when the connection goes. `FeatureRegistry` routes each incoming message to its feature, but
  only if the connection supports it, the phone app has it and the user has it on. Otherwise the
  message is dropped, and the trace says why. Notifications (`PhoneNotificationsFeature`) and the
  clipboard (`ClipboardFeature`) are features of their own; shared text, transfers and phone-app
  requests still reach `SyncEngine` through `EngineFeature` until they move out too.
- On the phone, a `PhoneFeature` owns its types the same way (`Features.dispatch`), whichever
  link the message came over. A slow feature works on its own bounded executor (`background`).
- **Negotiation:** the phone's `hello` carries its protocol version and feature list
  (`Protocol.features`, or `Protocol.direct` over the direct link). A computer turns off any
  feature an older phone app lacks, instead of sending messages nothing answers. A newer phone
  sending a type an older computer doesn't know is dropped with a trace line, so either side can
  be ahead.
- **Settings:** existing ones keep their names. A new feature's settings are named
  `<featureID>.<setting>`, so they can't collide.
- **Windows:** the bridge's snapshot is in slices, one per feature area (`Snapshot.slices`), each
  rebuilt and re-read only when what it reads changes.

To add a feature end to end, see [Adding a feature](adding-a-platform.md#adding-a-feature).

## Features

### Clipboard
The helper listens to the phone's clipboard (deduplicated: Android fires twice per copy) and
sets it from the computer. On the Mac, a pasteboard watcher sends copies (concealed and transient
types, used by password managers, are skipped) and keeps a searchable history
(`~/Library/Application Support/Nearside/history.json`, mode 0600).

Android shows "Shell pasted from your clipboard" on each phone copy. The only way to hide it is
the phone-wide "Show clipboard access" setting, so it's an explicit choice in setup.

### Notifications
`NotificationMirror` (a NotificationListenerService; the computer grants access with `cmd
notification allow_listener`, so there's no settings screen) sends each notification with its app
icon and up to three actions. The Mac shows one `UNNotificationRequest` per phone key (Windows, one
toast), so updates replace and removals clear; dismissing on either side clears both. Inline replies
fill the action's RemoteInput. Opening a notification fires its PendingIntent through the helper
(apps can't start activities from the background), on the phone or into a computer window. On
connect the phone catches the computer up: the newest three as banners, older ones quietly. The
panel's Notifications tab lists the same set. **Muting** (1 to 24 hours, or until turned back on) is
the computer's alone: notifications still arrive and fill the list, but aren't shown; when it ends,
the ones still on the phone are shown, the newest three as banners. **Muted apps** are per computer:
the computer sends its list (`notif-filter`) on each link and whenever it changes, and the phone
doesn't send those apps' notifications at all (calls still come); the computer drops any that arrive
anyway.

**While the phone is away** the computer shows nothing of it: the panel offers only Settings
and Connect (when another computer has the phone), the clipboard history is hidden and copies
aren't recorded, and the computer's notifications are cleared (they come back quietly on
reconnect). After a minute away, its apps leave Spotlight, Applications or the Start menu
until it's back; a shorter drop doesn't count.

### SMS
`SmsBridge` reads the Telephony provider and sends with `SmsManager`; the computer grants the
permissions over adb. MMS is read only: conversations and messages combine `content://sms` and
`content://mms`, a group's people come from `mms-sms/conversations?simple=true` and the
canonical addresses (everyone but you), and a message's pictures are its `image/*` parts. The
computer asks for a picture's preview (`sms-image`, at most 640 px, one per message for the
Binder's limit) and saves the full one with `sms-save`, which goes out as a received file.
Sending MMS isn't supported: Android has no public way for an app that isn't the default SMS app
to compose one. RCS chats live in Google Messages' private store and stay with
notification replies. Google Messages ignores the provider's read flag, so marking a
conversation read also presses that conversation notification's "Mark as read" action.

### Files
- **Phone → computer:** the "Send to computer" share target passes each file's descriptor to the
  helper, which stages it in a shell-only folder; the computer pulls it into Downloads (quarantined)
  and the staged copy is deleted.
- **Computer → phone:** files dropped on the Mac's menu-bar icon or Windows' panel, or the drop
  shelf that slides out under the Mac's icon while you drag toward the top of the screen are pushed
  into `Download/Nearside`, with fresh timestamps and a media scan; a transfers list shows progress.
- **Into a phone app:** files dropped on an app's window are pushed into the phone app's own
  folder and shared into the app on that display (`ACTION_SEND`) through a non-exported
  provider with a per-share read grant.

### Photos and screenshots
- **On the phone:** `PhotoFeed` in the phone app lists the 12 newest images from MediaStore, only while the computer asks (`photos-watch`). The computer asks while the panel is open, or while phone screenshots go to the computer.
  - A ContentObserver sends the list again when it changes.
  - Thumbnails go one per message, and only for ids the computer doesn't have (Binder messages are limited to about 1 MB).
- **The Photos window ("See all"):** the whole library a page at a time (`library-page`, 120 newest first, before a `{date,id}` cursor the phone hands back), only to the computer that asked.
  - Each page's thumbnails follow (`library-thumbs`), made on their own thread so the next page never waits behind them; closing the window drops those still queued (`library-close`).
  - Nothing is kept: the list and thumbnails live in memory while the window is open. Windows makes tiles only for the rows on screen.

### Files on the phone
- **The Files window** reads `/sdcard/Download` and `/sdcard/Documents` with adb sync's `LIST`, one folder at a time while it's open, so the phone app needs no storage permission. Names arrive as they are, with no shell in between.
- Only those two folders and what's under them can be listed (`PhoneFiles.allowed`: no `.` or `..`); hidden entries and anything that isn't a plain file or folder are left out.
- A file is pulled like a photo (quarantined, into the cache emptied at launch) only when it's opened, saved or dropped. Only documents, pictures, sound and video open in their app; anything else is shown in its folder.
- **Phone → computer:** the computer pulls a full photo with adb sync from its `/sdcard/…` path, only when the user drags or opens it, into a cache folder that's emptied at launch.
  - It only accepts plain paths under `/sdcard/`.
  - New screenshots, when that setting is on, are pulled into Downloads, quarantined.
- **Computer → phone:** on the Mac, screenshots are found with a live Spotlight query (`kMDItemIsScreenCapture`) and pushed to `Pictures/Nearside` with a media scan.
  - Spotlight hides files the app may not read, so turning it on reads the screenshot folder once, which makes macOS ask for Desktop access.

### Calls
- **Incoming and ongoing calls** come from the phone's call notifications
  (`Notification.CallStyle`), which the Phone app and VoIP apps post alike. `NotificationMirror`
  sends them as
  `{"t":"call","key","state":"incoming"|"ongoing"|"screening","name","photo","since","can":[…]}` and
  `call-ended`; the computer's buttons run the notification's own answer, decline and hang-up
  intents (`call-action`). The phone keeps its call screen.
- **The helper** (`Calls`, as shell) adds the ringing phone call's number (`call-number`, from
  `PhoneStateListener` with `READ_CALL_LOG`), places calls from the computer (`call-place`, via
  `TelecomManager.placeCall`, digits only) and mutes the phone's microphone (`call-mute`).
  `TelephonyManager` and `TelecomManager` are built with the helper's own context: the system
  context fails the package check.
- **On the Mac:** `PhoneCalls` keeps the calls; `CallPanel` shows a ringing card at the top right
  and, during a call, a card pinned under the menu-bar icon, unless the call's app is open in a
  computer window.
- **The Calls window** (`PhoneBook` in core, `CallsWindow` on each computer) shows the phone's
  contacts and recent calls and has a keypad. While it's open the computer asks the app
  (`PhoneBook.kt`) for `phonebook-contacts` and `phonebook-calls` (`READ_CONTACTS`,
  `READ_CALL_LOG`), then for contacts' thumbnails 20 at a time (`phonebook-photos`); the app
  says `phonebook-changed` when either list changes. Calls are placed with `call-place`, by the
  helper, so only with Wireless debugging (the call's sound comes to the computer); the simple
  setup shows the lists, with a note over the keypad on getting calling.
- **Missed calls** are the Phone app's own notification, mirrored with its buttons.
- **A phone call's sound on the computer** (`CallAudio` in the helper, `CallAudioSession` on the
  computer): a "call" stream on the display socket (role 4, same tickets and proofs). The helper
  records the call's downlink (`VOICE_DOWNLINK`) and sends it as Opus; the computer's microphone
  comes back as PCM and plays into the call's uplink through the telephony output (`TYPE_TELEPHONY`,
  telephony-tx). Meanwhile the phone's microphone is muted and its earpiece turned down, both
  restored when the stream closes. Calls answered or placed on the computer (or with the Phone app
  in a computer window) talk there; the in-call card moves a call either way.

### Webcam
- **Phone** (`CameraStream`): a "camera" stream on the display socket (role 5). The helper opens
  Camera2 as the shell, captures the whole 4:3 sensor (1920×1440), encodes HEVC and sends it like a
  window's video. It reads the accelerometer while on and sends the turn needed to make the picture
  upright (`CAMERA_INFO`). Open exactly while the stream is; the in-use notification says so.
- **Mac** (`Webcam`, `CameraSession`): watches the extension's "in use" property (with a property
  listener, else it goes stale) and while it's set opens the phone's camera, turns each frame
  upright, cuts the middle 16:9 and writes it into the extension's sink stream.
- **Extension** (`NearsideCamera`, a Core Media I/O camera extension): one device, "Nearside
  Camera", with a source stream for apps and a sink stream Nearside writes into; black until the
  phone's picture arrives.

### Phone status
`PhoneStatus` in the phone app reads the battery (the sticky `ACTION_BATTERY_CHANGED`), the
signal bars and network type (a `TelephonyCallback`), and whether it's on Wi-Fi (the default
network's capabilities).
- **Only while a computer is connected:** the listeners start when one connects and stop when it
  leaves.
- **Only on change:** `{"t":"phone-status",…}` goes out when something the computer shows changes.
  Changes to the battery percent alone are sent at most every 30 s.
- **On the Mac:** it shows in the panel's status pill, and one notification at 20% unless the
  phone is charging.
- **Permission:** the network type needs `READ_PHONE_STATE`, which the computer grants over adb.

### Now playing
- **On the phone:** the helper (`Media`, as shell) reads the media sessions the same way
  `cmd media_session` does, only while a computer asks (`{"t":"media-watch","on":true}`; any
  computer that asks is enough). It shows the session playing, else the most recent one with
  something loaded: a callback on that session, and a check every 2 s for another one.
- **To the computer:**
  `{"t":"media","pkg","app","title","artist","playing","pos","dur","rate","can":[…],"artId"}`, or
  `{"t":"media","none":true}`. It's sent when more than the position changes; the position
  counts from when it arrives. The cover (JPEG, at most 300 px) comes as `"art"` once per
  `artId`, and whole to a computer that starts watching.
- **From the computer:** `{"t":"media-cmd","do":"play"|"pause"|"toggle"|"next"|"prev"|"seek","pos"}`
  presses the session's own transport controls.
- **On the computer:** `PhoneMedia` keeps it for the panel's row. While the phone plays (and
  Settings allows it), the Mac's `MPNowPlayingInfoCenter` and remote commands, or Windows'
  `SystemMediaTransportControls`, show and control it; they're let go a minute after it stops.

### Links and text from the phone
"Send to computer" with no files sends `{"t":"shared-text","text"}` (up to 100,000 characters,
`"to"` one computer when the phone is shared). When it's one http or https link, with at most a
short title around it (`SharedText.link`), the computer shows a notification with an Open button
(key `link:` and a random id); a click on it or the button opens the link in the default
browser. It never opens by itself: see [security.md](security.md). Anything else goes on the
clipboard and history, with the arrival toast.

## On Windows

The phone and the protocol are the same; a PC is another paired desktop (it says `"os":
"windows"` in its hello, so the phone words its text "PC").

- **Engine:** `NearsideBridge.dll` runs the engine on the app's UI thread (its main actor), pumped
  when its wake handle is signalled. The app reads a JSON snapshot after each change event and
  sends JSON commands; video, sound and the microphone use their own C calls.
- **adb:** Winsock sockets, mDNS through `DnsServiceBrowse`, and USB through WinUSB (adbd's own
  descriptors make Windows load WinUSB, so no driver).
- **Video:** the phone encodes H.264 for a PC that asks for it (`OPEN` carries the codec), since
  Windows' HEVC decoder is a paid extension. FFmpeg decodes on the graphics card (D3D11VA), or on
  the processor if that fails, and a Direct3D 11 swap chain draws.
- **Sound and microphone:** WASAPI, with the same jitter buffer as the computer.
- **Notifications:** Windows app notifications, with buttons, a reply box and "Open on PC".
- **Webcam:** `NearsideCamera.dll`, a Media Foundation media source registered machine-wide,
  which Windows' camera service (Frame Server) loads. The app feeds it NV12 frames over a named
  pipe; the DLL only accepts `Nearside.exe` from its own folder. Windows 11 only: the DLL links
  `MFCreateVirtualCamera` (build 22000), so the installer leaves it out on Windows 10 and the app
  doesn't start the camera there (`CameraFeed.Supported`).
- **Phone apps:** windows with their own taskbar buttons, Start-menu shortcuts (`nearside:`
  links), a launcher (Ctrl+Alt+N), and Windows Hello before they show.
- **Updates:** WinSparkle reads `site/appcast-windows.xml`; installers are Inno Setup, per machine.

## Phone apps on the computer

Each window is an Android **virtual display** the helper creates; the app is launched on it (or
its task moved there) and the display is encoded and streamed to the computer.

- **Displays live on a VirtualDevice** (Android's virtual device manager, through a
  shell-owned companion association): the device's own clipboard works while the phone is
  locked, its virtual keyboard and touchscreen give the display real input devices, and its
  virtual audio device captures only that display's sound (one per device, so one device per
  window). Plain displays with a UHID keyboard remain the fallback.
- **Video:** HEVC from the phone's hardware encoder; the Mac decodes with VideoToolbox and draws
  with Metal (Windows: FFmpeg and Direct3D 11, below). **Smooth** motion (the default) holds frames
  in a small jitter buffer, only as deep as the connection's recent unevenness needs (capped at 100
  ms), and presents each at its own time so motion is even; **Responsive** shows the newest frame at
  once. The phone measures how far behind the computer is from per-frame acks and lowers the bitrate
  when Wi-Fi can't keep up. Windows you aren't looking at drop to a lower rate or pause; a shared
  budget keeps the encoder within what it can do; quality drops when the phone is warm.
- **Audio:** captured per window (48 kHz), encoded to Opus on the phone, decoded on the
  computer (AudioToolbox on the Mac) behind an adaptive jitter buffer. The phone stays silent.
- **Input:** clicks and drags are touches; trackpad scrolling is a finger drag (so Android's own
  flings feel right); pinch is two fingers; right-click and hover are a mouse pointer. The computer
  decides what's typed (its layout, dead keys, input methods) and the phone types it on the
  display's own keyboard with the matching Android layout; shortcuts map ⌘ to Ctrl.
- **Sizes:** phone, foldable and tablet presets at the phone's own density, so an app moving
  between the phone and a window only ever changes size.
- **System bars:** an invisible window per display provides the phone's status and navigation
  bar insets, so apps lay out exactly as on the phone (the computer hides the status-bar strip).
  Adding it needs shell permissions *and* a real app process, so it's an instrumentation that
  joins the app's process (without restarting it), started by the helper when phone-app windows
  are about to be used and finished ten minutes after the last one closes.
- **Moving back:** closing a window, or opening the app on the phone, moves the task to the
  phone (first resized to the phone's size, so apps restore their phone layout).
- **Display flags:** `PUBLIC | OWN_CONTENT_ONLY | SUPPORTS_TOUCH | TRUSTED | OWN_DISPLAY_GROUP |
  ALWAYS_UNLOCKED | TOUCH_FEEDBACK_DISABLED | OWN_FOCUS | STEAL_TOP_FOCUS_DISABLED`.
  `OWN_CONTENT_ONLY` stops an empty display from mirroring the phone's screen. `OWN_FOCUS` with
  `STEAL_TOP_FOCUS_DISABLED` keeps the phone fully usable while windows are open: a window's
  display never becomes the phone's focused display, so the phone's on-screen keyboard and apps
  started on the phone stay on the phone, while the computer's input, aimed at the display by id,
  still arrives. No system decorations: on Android 17 they divert launches into desktop "desks"
  (which fail while the phone is locked); the phone's on-screen keyboard therefore never shows in
  a window, and the computer's keyboard types instead.
- **Hidden windows:** a window left minimised or out of sight for a chosen time (Settings →
  Return hidden apps to the phone) closes and its app goes back to the phone.
- **Phone window:** a whole second phone with Nearside's own home screen (Android 17
  doesn't start the Pixel launcher on such displays), Recents built from task snapshots, and a
  dock.
- **Locked phone:** displays are always-unlocked and keep a wake lock of their own, so apps work
  with the phone locked in a pocket; the computer asks for Touch ID, Windows Hello or your password
  first. The same gate (`AuthGate`, one unlock for all) covers the Messages, Calls, Photos and
  Files windows, which also work with the phone locked; open windows cover themselves when the
  computer locks or sleeps.

### The computer's microphone
Each window's virtual audio device also injects sound: what apps on that display record comes from
the injection, never the phone's microphone (it's set up when the window opens, before anything
records). The device's recording callback tells the computer (`MIC` on the audio stream) when an app
there starts or stops recording; only then does the computer open its microphone and send 48 kHz
mono PCM back (`MIC_AUDIO`). A computer that can't, or whose setting is off, sends `MIC_UNAVAILABLE`
and the window's apps record from the phone again. If an app's call screen opens as another task
(WhatsApp, Messenger), the window follows it there and back.

### Focus apps (which apps are in computer windows)
Android tells a focus or screen-time app that another app came to the front, but
not on which screen, so such an app would pause an app on the phone while it opens in a computer
window. The phone app offers those apps, and only those the person allows, a small interface: the
permission `dev.nearside.permission.COMPUTER_APPS` (`dev.nearside.dev.` for Nearside Dev) is
*dangerous*, so the person grants it on the phone, app by app. With it, the provider
`content://dev.nearside.computer` answers two calls:
- `call("apps")`: `{"apps": [Bundle{"package", "display"}]}`, the apps in computer windows now.
  The caller can then open its own screen there (`ActivityOptions.setLaunchDisplayId`). Its
  screens may cover a window's app without the window closing; the window shows its app again
  when they go.
- `call("close", package, {"display": Int})`: ends that app's use of its window. An app window
  closes ("was closed" on the computer) and the app goes back to the phone, behind whatever is
  there; in the phone window, the app goes back to the phone and the window stays.

Nothing else is shared: no window contents and no other app's data. A focus app can use it to open
its pause or reminder in the window where the app is, instead of on the phone.

## Battery and idling

Nearside should cost the phone nothing while nothing is open, and little while a window is.

- **Nothing open:** the helper only waits. The computer sends a TCP keepalive every 15 minutes
  (every 10 s only while windows are open), and its writes to a vanished phone fail within
  ~20 s. Task events, the app list and the system-bars host all start on first use; the
  host (an instrumentation joining the app's process) finishes ten minutes after the last
  window. While the phone can't be found, the computer looks less and less often (3 s up to a
  minute) and tries again at once on a network change or wake.
- **Reconnects:** one shell command prepares the helper; permissions are applied once per
  launch; the authorisation is renewed daily, never while windows are open.
- **Phone app:** nothing is built or sent while no computer is connected; each app icon goes once
  per connection; restarts back off if the app keeps dying.
- **Windows:** sound isn't sent while silent (an empty AUDIO packet marks the silence); task
  changes come as events (a 3 s fallback poll, 10 s when hidden); hidden windows suspend
  their encoder and their display sleeps after 30 s of silence; no encoding while no computer is
  receiving; the secure-window check backs off and stops while hidden.
- **The computer's pings** (they keep the phone's Wi-Fi awake for instant input) are fast (40 ms)
  only for the window in use while the pointer is over it or within 10 s of input; 1 s for
  other visible windows, 5 s for hidden ones. The phone ends a window's control stream after
  15 s of silence, so a computer that vanished releases the display within ~45 s.

## Android behaviour worth knowing

Measured on a Pixel 9 Pro with Android 17; earlier versions may differ.

- App ↔ shell unix sockets are denied by SELinux in both directions; Binder works.
- A bare `app_process` can't add windows ("Unknown pid"); that's why the system-bars window
  lives in an instrumentation.
- Injected key events are relabelled as the virtual US keyboard, so text is pressed on a real
  (virtual or UHID) keyboard device instead.
- Android refuses all reads of the phone's own clipboard while locked; a VirtualDevice's
  clipboard isn't affected.
- One virtual audio device per virtual device, tied to one display.
- The Exynos HEVC encoder ignores a runtime frame-rate cap: a new cap means a new encoder.
- `VirtualDisplay.setSurface(null)` stops the app; suspending the encoder keeps it running.
- Starting an instrumentation force-stops its package (the app restarts once per helper start).
