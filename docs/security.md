# Security design

Nearside runs a helper with `adb shell` rights on the phone and can show and control the
phone's apps from your computer, so it is designed so that only *your* computer, talking to *your*
phone, can use any of it. The design is the same on a Mac and a Windows PC; what differs on
Windows is in [its own section](#on-windows). To report a vulnerability, see
[SECURITY.md](../SECURITY.md).

## What's protected, from whom

- **Other devices on the network** must not read or inject anything, nor pose as the phone or
  the computer.
- **Other apps on the phone** must not reach the helper's rights, read what's synced, or forge
  messages.
- **Other users and processes on the computer** must not read the history or the secrets.

Out of scope: an attacker who has already unlocked the computer as you, or who has root on the
phone.

## Transport: adb over TLS, pinned

- The computer app's own adb client speaks Wireless debugging's TLS 1.3. Stock adb accepts any phone
  certificate; Nearside **pins the phone's TLS key**. It's learned seconds after the
  code-checked pairing, only from the address the pairing reached and only if exactly one key
  answers there (several stop setup with a warning). Any other key is refused before adb data.
- Every adb operation is tied to the phone pinned during pairing; nothing is adopted
  automatically.
- Residual risk, stated plainly: an attacker on your network during those seconds of setup who
  also takes over the phone's address, and is the only one answering, could be pinned. Android
  gives no way to show the key on the phone to compare.
- The computer's adb key is stock adb's (`~/.android/adbkey`) if it made one, else its own
  (RSA 2048, mode 0600).
- **USB cable.** When the paired phone is plugged in, the computer uses the cable instead of Wi-Fi.
  A cable has no TLS key to pin (the phone checks the computer's RSA key, as stock adb does; if it
  doesn't know it yet it asks "Allow USB debugging?"), and a USB serial number is easy to fake.
  So before anything else is sent, the device must prove it's the paired phone: it must hold this
  computer's token, which was written over the pinned Wi-Fi connection into a folder only the shell
  user can read. The computer reads it back and compares locally; the token is never sent to an
  unproven device. A device that fails is not tried again until it's plugged in again.
- Residual risk on the cable, stated plainly: adb's USB auth signs whatever challenge the device
  sends before it can be proven (stock adb does the same). Someone with your phone plugged into
  their own computer and a device in your computer's USB port could relay one challenge and get adb
  on your phone over their cable. The signature can't be reused on Wi-Fi (TLS 1.3 signs
  differently), and nothing of yours is sent to their device.

## Without Wireless debugging: the phone app's own listener

Without Wireless debugging, the phone app itself is what the computer connects to
(`direct/DirectServer.kt`, the computer's side in `DirectChannel.swift`).

- **Only while that setup is in use.** The listener runs in a foreground service, with a
  notification saying which computers are connected. It starts when you tap Pair or when a paired
  computer uses this setup. It stops when you move to Wireless debugging, or when a pairing link
  expires with nothing paired. The app has the internet permission for the local network only:
  it never contacts anything outside it.
- **TLS 1.3, both keys pinned.** The phone's key is made in the Android Keystore and never leaves
  its secure hardware. The computer's is its adb key. Each side shows its certificate, and each
  pins the other's key at pairing. A computer whose key isn't paired is disconnected right after
  the handshake, before a single message is read.
- **Pairing.** The computer's code links to Nearside's website with a 128-bit one-time secret,
  the computer's key fingerprint and its name, all in the URL's fragment, which browsers never
  send to the server.
  - The phone app opens from the link and asks first, every time. It waits ten minutes for that
    one computer only.
  - The computer proves it knows the secret with an HMAC bound to both keys, and the phone
    answers with its own. Proofs are compared in constant time. The secret works once.
  - A device posing as the phone gets a proof tied to its own key, which is useless anywhere
    else.
- **Limits before a computer proves itself:** at most four such connections at once, and ten
  seconds each to finish the handshake. More are refused, so a device on the network can't wear
  the app down.
- **What a paired computer can reach** is what the Nearside app itself may: notifications, texts,
  contacts, recent calls, photos, and shared storage outside `Android/` (where apps keep their own
  files). It can't reach anything that needs the shell. Files it sends land in `Download/Nearside`
  or `Pictures/Nearside`.
- **Phone app updates** a computer offers are installed only after you confirm. Android accepts
  an update only if it's signed with the same key as the installed app.
- Residual risk, stated plainly: any web page or app can open the pairing link with a name of its
  choosing. The phone asks before pairing, and the computer would have to be on your Wi-Fi, so
  only tap Pair right after scanning your own computer's code. The Pair button ignores taps when
  another app draws over it.

## Phone-app launchers (optional)

- With **Add to Applications** on, each phone app gets a small launcher app in
  `~/Applications/Nearside Phone Apps` (for Raycast, Alfred, Launchpad). A launcher only opens
  `nearside://open?package=<package>`. Nearside accepts that link only for a package of the
  phone's own app list (letters, digits, dots, underscores), and opening it goes through the same
  Touch ID gate as any window. Anything can send the link (a web page, after the browser asks),
  but all it can do is open one of your phone's apps in a window, behind that gate.
- Nearside removes only launchers it made (marked in their Info.plist); turning the setting off
  removes them all.

## Computer ⇄ helper

- Each computer has a 256-bit token (on a Mac `~/Library/Application Support/Nearside/token`,
  mode 0600) that never crosses the network: it reaches the phone inside the encrypted adb
  connection, as the helper's environment (readable only by the shell user) or a file in a
  shell-only folder (`/data/local/tmp/nearside-macs`, 0700/0600, one per computer).
- **Mutual challenge-response:** the helper sends a nonce, the computer answers with
  HMAC(token, "nearside-mac:" + nonce) plus its own nonce, and the helper must answer
  HMAC(token, "nearside-phone:" + macNonce). Neither side sends anything until the other has
  proven itself; one challenge per connection, a 5 s deadline, bounded sizes.
- The computer only trusts a process named exactly `nearside-helper` owned by `shell` (no app can
  run as shell).
- **More than one computer:** each has its own token and proves itself with it. The newest
  takes over and the other is told so, unless the phone is shared: then each joins the others.
  Sharing is one switch for the phone (a file in the shell-only token folder) that any connected,
  authenticated computer can change; pairing already trusts a computer with everything on the
  phone. While it's shared, every connected computer sees the notifications, texts, status and
  clipboard. Replies (texts, thumbnails, files) go only to the computer that asked, the call's
  sound and the camera belong to the computer whose stream opened them, and window tickets stay
  per computer.

## Helper ⇄ phone app

- The helper only accepts Binder calls from the Nearside app's uid, and only hands its
  Binder to the provider belonging to `dev.nearside`.
- The link provider is guarded by `INTERACT_ACROSS_USERS_FULL` (shell has it, third-party apps
  can't) and only accepts calls from the shell uid.
- Message types the helper produces itself (files ready, display control) are reserved: the
  app can't forge them. Messages are capped at 1 MB.
- `sendIntentOnDisplay` (used to open notifications and share files into windows) is callable
  only by the app's uid and only targets Nearside's own displays.

## Phone apps on the computer

- Each window's streams need a **single-use ticket** (10 s, bound to the session) issued over
  the authenticated control link, and every stream starts with an HMAC proof in both
  directions. The display socket only accepts the shell uid, and no tickets are issued if
  another process holds the socket name.
- Phone apps, and the Messages, Calls, Photos and Files windows, work while the phone is locked,
  so the computer asks for **Touch ID or your password** (Windows Hello or the Windows password on
  a PC; by default after the computer wakes or unlocks; configurable) and covers open windows when
  the computer sleeps or locks.
- The phone always shows a notification while apps are open on a computer, with a **Stop** button.
- Apps that block screen capture (FLAG_SECURE) stay black; the window says so.
- Files dropped into a window are shared with that one app through a non-exported provider with
  a per-share read grant.
- **Enter sends messages** (on by default, a switch in Settings → Phone apps): for an Enter
  without modifiers, the helper connects to Android's accessibility API (`UiAutomation`, which
  the shell user may use, with the phone's own accessibility services left running), reads the
  focused text field on that window's display and the controls around it, and taps a Send
  button it finds there. It reads nothing else, keeps nothing and logs no content; the
  connection closes after a minute without such an Enter. While it's open, apps that check for
  accessibility services can see one.

## Calls and the microphone

- Call buttons on the computer only press the phone's own call buttons, over the authenticated link;
  nothing answers by itself, and the phone keeps its call screen.
- Calling from the computer takes digits and a leading `+` only, checked on both devices: `*` and
  `#` would make service codes (call forwarding) that change the phone's settings.
- Mute fails closed: a mute set from the computer stays through a dropped link until the phone has
  seen the call end three checks in a row, and the phone reports the microphone's real state on
  reconnecting.
- The computer's microphone opens only while an app in a phone window records, so macOS's
  orange dot (or Windows' microphone icon) shows exactly then. It needs the system's microphone
  permission and can be turned off in Settings,
  which stops it at once, mid-recording.

## Files and data

- Received files are quarantined (`com.apple.quarantine`), so Gatekeeper checks anything
  executable, and always announced with a notification.
- The share target only accepts `content://` URIs from other apps' providers (never
  `file://`, never our own files). File names are sanitised on both sides.
- Photos: the phone app holds `READ_MEDIA_IMAGES` only while "Show the phone's recent photos" or
  "New phone screenshots go to this computer" is on (the computer revokes it otherwise). It
  lists photos only while the computer asks: the panel or the Photos window is open, or the
  screenshot hand-off is on.
- Files: the Files window lists only the phone's Download and Documents folders (and folders in
  them), over adb, while it's open. Pulled files are quarantined or get the Mark of the Web like
  any download; only documents, pictures, sound and video open directly, anything else (an APK,
  a script, an archive) is only shown in its folder.
  On Windows a file dragged out is a copy without the Mark of the Web, so by default only
  pictures, sound, video and plain text drag out; Settings can allow documents or every file,
  saying what each loses. Saving from the menu keeps the mark.
  The computer keeps
  thumbnails in memory only. Full files are pulled when the user takes one, into a cache emptied
  at launch, and only from plain paths under `/sdcard/`.
- Muted apps' notifications aren't sent to that computer at all: the phone filters them.
- Phone status (battery, signal bars, network type, Wi-Fi on or off) goes only to the
  connected computer. `READ_PHONE_STATE` is used for the network type alone. Call state and the
  caller's number are read by the helper only while a computer is connected, for the call card.
- Clipboard history stays in your user account on the computer (mode 0600 on a Mac); concealed
  clipboard items are never recorded. Nothing is sent anywhere but between your two devices: no
  server, no telemetry.

## Updates

- **Mac app:** release builds check `https://ramiejleh.github.io/Nearside/appcast.xml` once a day with
  Sparkle, over HTTPS.
  - An update installs only if its EdDSA signature matches the public key built into the app, and its
    Developer ID signature matches the installed app's.
  - The private key never leaves the maintainer's keychain. Someone who takes over the website or the
    GitHub release can't push an update without it.
  - Development builds contain no feed or key, so they never update themselves.
- **Phone app:** updated by the computer from the APK that ships inside the computer app. Android
  also refuses an update signed with a different key.

## Developer test hooks

The Mac app reads a few `NEARSIDE_*` environment variables
([development-mac.md](development-mac.md#test-hooks)) so its windows can be tested without clicking.
They only take effect when someone starts the app's binary with them set, which already means
running programs as you. Windows they open still go through the Touch ID gate; some can save
what a window shows to a file of the caller's choosing.

## On Windows

The phone side and the link are the same as with a Mac. What's specific to the PC:

- **Secrets and history** live in your Windows profile's application data, which only your
  account (and administrators) can read.
- **Windows Hello** (or your PIN) before phone apps, texts, calls, photos and files show, as Touch
  ID on the Mac; windows are covered while the PC is locked. Without Hello set up, Windows' own
  sign-in dialog asks for the account's password, as the Mac asks for its password without Touch
  ID; it's checked against this account only. Only an account with no password at all lets you
  in.
- **Received files** get the Mark of the Web, so Windows treats them as downloaded (SmartScreen,
  Office's Protected View), and are always announced with a notification.
- **The camera** (`NearsideCamera.dll`) is installed only in `C:\Program Files\Nearside`, which
  only administrators can change, and registered machine-wide. A machine-wide registration that
  points at a user-writable path would let other users' programs run inside Windows' camera
  service. The DLL accepts pictures only from `Nearside.exe` in its own folder (it checks the
  process on its named pipe, whose process id Windows' camera service sets itself). That's a
  stronger check than macOS allows.
- **`nearside:` links and Start-menu shortcuts** start `Nearside.exe --link <link>`, and a link
  launch ignores every other switch. As on the Mac, a link only opens one of the phone's own apps
  (by package: letters, digits, dots, underscores) behind the Hello gate. A second start hands the
  link to the running app (`WM_COPYDATA`, size-checked). Shortcuts carry a Nearside badge so
  they aren't mistaken for PC apps, and only the ones Nearside made are ever removed.
- **Updates:** WinSparkle checks `https://ramiejleh.github.io/Nearside/appcast-windows.xml`. An
  update installs only if its Ed25519 signature matches the public key built into the app. The
  installer refuses downgrades and any folder but `Program Files\Nearside`. The feed override and
  the install-now switch exist only in builds made for testing (`release.ps1 -UpdateTest`), which
  are never published.
- **Installers** aren't code-signed yet (a certificate costs money every year; until there is
  one, check the SHA-256 checksum in the release). They install per
  machine (administrator once, for the camera).

## Known limitations

- On the Mac, Nearside Camera takes pictures from one writer at a time, and refuses one macOS names as
  anything but Nearside, but it can't prove the writer is Nearside: macOS gives camera extensions
  no audit token, their sandbox blocks code-signature lookups, and they run as their own user
  (no files shared with the app). So a program already running on your Mac could feed it pictures;
  such a program could equally create a camera of its own. Apple's own sample accepts any writer.

- Any foreground phone app can invoke "Send to computer" with a file of its choosing (Android's share
  sheet doesn't tell the target who started it). The notification and quarantine contain this.
  The same goes for a link, so, as a security choice, a shared link never opens by itself: the
  computer shows it in a notification, and it opens only when you click it or its Open button.
  Only links the computer offered can be opened that way (it keeps them by the notification's
  random key), and only http and https links are offered (`SharedText.link`, checked again on
  Windows before it's handed to the shell); `file:`, `javascript:` and apps' own links are
  treated as text and only put on the clipboard.
- The helper can read and control any media session on the phone (the shell may, as
  `cmd media_session` does). It does so only while a computer shows Now playing, and sends only
  what's playing: the title, artist, app, position and cover.
- Android's own "Wireless debugging connected" notification stays while the computer is attached.
- One-time codes may arrive redacted in mirrored notifications (Android 17 hides them from
  listeners it doesn't trust).
