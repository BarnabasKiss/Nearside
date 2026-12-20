# Porting between windows/App and linux/App

`linux/App` (C#, Avalonia 12, .NET 10) is a twin of `windows/App` (C#, WinUI 3). The two match file for file: same file names, same class names, same methods, same comments and the same user-facing strings, wherever Linux allows. A Linux-specific line has a comment that starts `Linux:` and says why. That way an upstream change to the Windows app can be carried over by reading its diff next to the twin file.

The engine (`core/`, Swift) is shared. The Linux app loads it as `libNearsideBridge.so`, built by `swift build` in `linux/` into `linux/.build/<config>/`. `Nearside.csproj` copies it next to the app.

## Windows → Linux file map

| windows/App | linux/App | Notes |
|---|---|---|
| `Nearside.csproj` | `Nearside.csproj` | Avalonia 12.2.1, Tmds.DBus.Protocol 0.95.2, QRCoder 1.9.0, FFmpeg.AutoGen 9.0.1.1 (binds the system's FFmpeg 9: `libavcodec.so.63`). Copies `../.build/$(SwiftConfiguration)/libNearsideBridge.so` and `../build/phone-app.apk` + `phone-app.version`, when they exist. |
| `app.manifest` | not needed on Linux | Holds Windows' DPI awareness and OS compatibility; Avalonia handles scaling itself. |
| `Program.cs` | `Program.cs` | Same single-instance logic (a link, or `--send-files <paths>` from Send to), plus `Nearside --launcher` (see "The launcher's shortcut"); then Avalonia's `StartWithClassicDesktopLifetime` on the process's main thread, which is also the engine's MainActor. |
| `App.xaml` | `App.axaml` | Fluent theme that follows the system's light or dark. WinUI's brush names (`TextFillColorSecondaryBrush`...) are defined there, so the code reads the same. |
| `App.xaml.cs` | `App.axaml.cs` | Same wiring and `--demo` handling. If `libNearsideBridge.so` is missing, it logs the problem and quits. |
| `AppSettings.cs` | `AppSettings.cs` | JSON in `$XDG_CONFIG_HOME/Nearside/app.json` (Windows uses the registry). Same keys. |
| `Log.cs` | `Log.cs` | `$XDG_STATE_HOME/Nearside/nearside.log` (default `~/.local/state`). |
| `SingleInstance.cs` | `SingleInstance.cs` | A Unix socket in `$XDG_RUNTIME_DIR` (Windows uses a mutex and a window message). One more line than Windows: `launcher`, sent by `Nearside --launcher`. Send to's files (Windows' `FilesMessage`) go as `files`, a line break, then each path ended by a NUL (a path may hold a line break); `OnFilesReceived` is the tray's `OnSendFiles` hook. |
| `SendToPhone.cs` | `SendToPhone.cs` | Explorer's Send to entry becomes a KDE service menu, "Send to your phone (Nearside)" in Dolphin's right-click menu: `$XDG_DATA_HOME/kio/servicemenus/nearside-send.desktop` (Plasma 6 runs only executable ones from there), on `all/allfiles`, `Exec=<launch command> --send-files %F`. Rewritten at each start when it changed. |
| `Startup.cs` | `Startup.cs` | An XDG autostart file, `~/.config/autostart/nearside.desktop`. |
| `TrayIcon.cs` | `TrayIcon.cs` | Avalonia's TrayIcon, which appears as a StatusNotifierItem on KDE. Tray icons are PNGs. Ctrl+Alt+N comes from `GlobalShortcut` (kglobalaccel) instead of RegisterHotKey, and from `Nearside --launcher`; `RegisterLauncherShortcut` asks kglobalaccel again after a change (its answer is logged). Send to's files from a second start come through `SingleInstance.OnFilesReceived`. |
| `PanelWindow.xaml` | `PanelWindow.axaml` | Same layout and names. `Visibility` becomes `IsVisible`, `ThemeResource` becomes `DynamicResource`. |
| `PanelWindow.xaml.cs` | `PanelWindow.axaml.cs` | A StatusNotifierItem doesn't say where it is, so the panel opens in the corner nearest the system panel. Photo tiles come from `PhotoTiles`. A press outside always closes it: Windows waits for the button's release, to stay for a file dropped on it, but XWayland can't read the button over Wayland windows (see seams). Locked features' explanation is a `ContentDialog`, with the panel kept open meanwhile. |
| `SetupWindow.xaml` | `SetupWindow.axaml` | `TextBox.Header` becomes a TextBlock above the box. |
| `SetupWindow.xaml.cs` | `SetupWindow.axaml.cs` | The QR codes (Wireless debugging's, and the simple setup's DirectPairLink) are PNGs from QRCoder, loaded as Avalonia Bitmaps. Same two setups, pages and 640 x 680 size. |
| `SettingsWindow.cs` | `SettingsWindow.cs` | Same six tabs; SelectorBarItem has no Icon, so each tab's glyph sits before its title. Windows-only wording is adapted ("sign in", "application menu", "the desktop's media controls", the webcam's apps, file drags' risks without Windows' downloaded-file mark). "Ask for Windows Hello" becomes "Ask for your password" (AuthGate asks through polkit). Save Logs uses Avalonia's StorageProvider (the desktop's save dialog), else Documents, then `Desktop.Reveal`. The launcher's shortcut changes through `GlobalShortcut.ChangeAsync` (Windows: `TrayIcon.RegisterLauncherShortcut`); without kglobalaccel the row says to bind `Nearside --launcher`. The recorder is a tunnelling KeyDown. |
| `LauncherShortcut.cs` | `LauncherShortcut.cs` | Same stored "modifiers,key" (RegisterHotKey's values, defined here as Linux has no Win32). `From` takes Avalonia's Key and only allows what KDE can be given (letters, digits, F1 to F24, Space). `QtKey`/`FromQt` convert for kglobalaccel. |
| `KeyboardLayout.cs` | `KeyboardLayout.cs` | The layout is XKB's: KDE's `kxkbrc` (first of LayoutList/VariantList, via `kreadconfig6`), else `localectl status`'s X11 layout, else `XKB_DEFAULT_LAYOUT`. The XKB code is named as Android names its layouts ("at" → "German\nde"). |
| `WindowsPassword.cs` | not needed on Linux | Windows asks for the Windows password where Hello can't. On Linux polkit already asks for the user's password, so AuthGate needs no second prompt. |
| `Controls.cs` | `Controls.cs` | Choice and Blocks as on Windows, plus Avalonia stand-ins for WinUI controls: FontIcon, ProgressRing, InfoBar, SelectorBar/SelectorBarItem and ContentDialog. ContentDialog takes a `Body` control in place of its text (WinUI's `Content = panel`). |
| `NotificationList.cs` | `NotificationList.cs` | |
| `NotificationApps.cs` | `NotificationApps.cs` | |
| `Notifications.cs` | `Notifications.cs` | Uses freedesktop notifications over D-Bus (see below). |
| `ArrivalCard.cs` | `ArrivalCard.cs` | A borderless top-most window, not activated. |
| `Updates.cs` | `Updates.cs` | Checks the Linux fork's GitHub "latest release" (the daily check only with `AppSettings.AutomaticUpdates`, as on Windows). Install opens the release page. There is no WinSparkle. |
| `UpdateWindow.cs` | `UpdateWindow.cs` | The button reads "Open Download Page" instead of "Install and Restart". |
| `Shots.cs` | `Shots.cs` | Renders the window with RenderTargetBitmap. |
| `AuthGate.cs` | `AuthGate.cs` | polkit instead of Windows Hello: `pkcheck --allow-user-interaction` for Nearside's action `dev.nearside.unlock` (`linux/polkit`, `auth_self_keep`), so KDE's agent asks for the user's password. If the action isn't installed it allows and logs it (unless polkit already worked in this run), as Windows did without Hello; there is no WindowsPassword twin. `LockCover` covers the Messages, Calls, Photos and Files windows as on Windows (one unlock for all). `auth_self_keep` remembers the password for about five minutes, so within that time "every open" and the settings' confirmation pass without a prompt. |
| `SystemMedia.cs` | `SystemMedia.cs` | MPRIS instead of SMTC: `org.mpris.MediaPlayer2.Nearside` on its own session-bus connection, claimed and let go as Windows claims and releases SMTC. Title, artist, length, position and art (a file under `$XDG_CACHE_HOME/Nearside`, as `mpris:artUrl`). Play/Pause/Next/Previous/Seek/SetPosition send the same engine commands. |
| `CallCard.cs` | `CallCard.cs` | A borderless, top-most window shown without focus, placed at the work area's bottom right. On Wayland, KWin may ignore that position. A ringing call stays a notification, as on Windows. |
| `PhoneWindow.cs` | `PhoneWindow.cs` | Same toolbar, sizes (phone, foldable, tablet), overlay, notes list, Recents and commands. Pointer events become touches (the mouse is finger 0; its right button and hovering go as "mouse" commands, as on Windows); the wheel scrolls. Keys go to `Native.SessionKey` as Windows VK codes (`VirtualKeys.From`, from Avalonia's `Key`); typed text comes from `TextInput`; Ctrl+V pastes the clipboard's text. X11 has no WM_SIZING, so a user's resize is corrected to the picture's shape 250 ms after it ends (`KeepShape`). The notes layer uses the app's theme instead of a fixed dark one. Also holds `WindowIdentity` (see TaskbarIdentity). `ShowTest` is for `--video-test`. No WM_INPUTLANGCHANGE: the keyboard layout is told to the phone on opening, on each activation and on `AppSettings.KeyboardLayoutChanged`. "Return after minutes" uses a DispatcherTimer stopped after one tick. |
| `Recents.cs` | `Recents.cs` | Same cards. Snapshots load as Avalonia Bitmaps. |
| `LauncherWindow.cs` | `LauncherWindow.cs` | Same sections, search, keys and wording. The grouped GridView becomes a WrapPanel per section, with buttons as tiles; each `Section` keeps its panel's tiles in step with the list (moves, inserts, removals) as WinUI's ObservableCollection does. Icons are decoded once at 96 px (`Bitmap.DecodeToWidth`). |
| `MessagesWindow.cs` | `MessagesWindow.cs` | Same layout, drafts and wording. ListView becomes ListBox; PreviewKeyDown becomes a tunnelling KeyDown handler (Enter sends, Shift+Enter makes a new line). MMS pictures are decoded at 220 px (`Bitmap.DecodeToWidth`). |
| `CallsWindow.cs` | `CallsWindow.cs` | Same lists, keypad, notes and wording. The rows' ListView is a ListBox that keeps no selection; contact pictures decode at 68 px; selectable numbers are a SelectableTextBlock. |
| `PhotosWindow.cs` | `PhotosWindow.cs` | WinUI's ItemsRepeater becomes an ItemsControl on a VirtualizingStackPanel (rows made only while on screen; a new panel per row instead of RowFactory's reuse). Thumbnails decode at 224 px. |
| `PhotoTiles.cs` | `PhotoTiles.cs` | Same tiles, menus and `Fetched`/`Deliver`. Drags out with `Draggable` (see "Dragging a phone file out"). The mark on Nearside's own drags is an application data format, plus the `Dragging` flag. Copies to Downloads or the desktop keep `user.xdg.origin.url` (File.Copy drops extended attributes). |
| `FilesWindow.cs` | `FilesWindow.cs` | Same bar, rows, menus, drops and FileDrags setting. Rows drag out with `PhotoTiles.Draggable`. Linux has no Mark of the Web; "safe" drags are the same kinds as on Windows (a dragged copy has no `user.xdg.origin.url`), and the note says "loses the mark that it was downloaded". Avalonia's drag has no caption. |
| `PhoneAppShortcuts.cs` | `PhoneAppShortcuts.cs` | Start-menu shortcuts become `.desktop` files in `$XDG_DATA_HOME/applications/nearside-phone-apps`, in a "Phone apps" submenu (an `applications-merged` menu file plus a `.directory`). Icons are drawn as on Windows and saved as PNGs. `nearside.desktop` registers `x-scheme-handler/nearside` for Nearside itself. Exec is the running app's launch command (`dotnet Nearside.dll` when run that way; packaging will fix it). Turning the setting off removes everything; `update-desktop-database` runs if present. `WriteShortcut` writes any such entry (its `arguments` go into Exec as given, already `Quote`d; optional `name` and `category`); `Target` reads one's Exec back. |
| `TaskbarIdentity.cs` | `WindowIdentity` in `PhoneWindow.cs` | Windows gives each app's window its own AppUserModelID. On Linux each app's window gets its own X11 class, `nearside-phone-apps-<package>` (XSetClassHint before it's shown). That matches the desktop-file id PhoneAppShortcuts writes (`nearside-phone-apps/<package>.desktop`), so Plasma's task manager groups the window under the app's own name and icon. The window icon is the app's icon, drawn as for shortcuts into `$XDG_DATA_HOME/Nearside/window-icons`. Nearside's own windows keep `WmClass = "Nearside"`. Avalonia runs on X11 (XWayland under Plasma Wayland), so this is WM_CLASS, not a Wayland app id. |
| `Win32.cs` | not needed on Linux | Win32 P/Invoke for DPI, work area, foreground window and so on. Avalonia's `Screens` and `Window` APIs cover the same. `LeftButtonDown`/`GetCursorPos` (the panel's drop watch) have no XWayland equivalent; `UnregisterHotKey` → `GlobalShortcut`; `FilesMessage` → `SingleInstance`. |
| `Engine/Native.cs` | `Engine/Native.cs` | Same imports from `NearsideBridge`, plus `nearside_linux_wake_fd` and `nearside_linux_drain`. |
| `Engine/EngineHost.cs` | `Engine/EngineHost.cs` | Pumps the engine (see below). |
| `Engine/Snapshot.cs` | `Engine/Snapshot.cs` | Copied unchanged. |
| `Engine/Demo.cs` | `Engine/Demo.cs` | Copied unchanged. |
| `Audio/Sound.cs` | `Audio/Sound.cs` | Same Opus decoding (FFmpeg) and kinds (0 configure, 1 decode, 2 silence, 3 stop). The output is PulseAudio's simple API (`libpulse-simple.so.0`, served by PipeWire's pipewire-pulse) as float32, about 30 ms of buffer written in 10 ms pieces, on a thread per window that reads `Native.AudioRead`. Windows uses WASAPI. |
| `Audio/Microphone.cs` | `Audio/Microphone.cs` | PulseAudio's simple API records 48 kHz mono s16 directly, so there is no mixing or resampling. Its thread reads 20 ms chunks and passes each to `Native.MicChunk`. |
| `Video/VideoRouter.cs` | `Video/VideoRouter.cs` | Same routing by session. Frames go to the view as FFmpeg frames when it draws with OpenGL, as BGRA otherwise. Install does nothing if FFmpeg's libraries are missing. |
| `Video/Smoother.cs` | `Video/Smoother.cs` | Copied unchanged. `PhoneStream` uses it when Settings' Motion is smooth (not for `--video-test`). |
| `Video/CameraFeed.cs` | `Video/CameraFeed.cs` | A v4l2loopback device labelled "Nearside Camera" (`linux/modprobe`) instead of the camera DLL and its pipe. The Webcam switch (`SetOn`) opens or closes the device; `Supported` is always true. Pictures go as 1920x1080 YUYV via write(). The phone's camera turns on while an app streams, detected by v4l2loopback's client-usage event (0.13 or later). |
| `Video/Decoder.cs` | `Video/Decoder.cs` | FFmpeg through FFmpeg.AutoGen, with VA-API in place of D3D11VA. If the card can't decode the stream (FFmpeg then falls back quietly; seen as a first frame without `hw_frames_ctx`), it reopens on the processor with slice threads. `NEARSIDE_SOFTWARE_DECODE=1` skips the card. There's no keeping frames on the card: they're copied to memory (NV12) for the view. |
| `Video/VideoView.cs` | `Video/VideoView.cs` | An Avalonia `OpenGlControlBase` uploads NV12 or YUV420 planes and converts them in a shader (BT.601 or BT.709, limited or full range, from the frame's tags). Where OpenGL doesn't start within 2 s, or with `NEARSIDE_VIDEO_BITMAP=1`, sws converts to BGRA into a WriteableBitmap. Windows uses a SwapChainPanel. |
| `Assets/Logo.png` | `Assets/Logo.png` | |
| `Assets/Nearside.ico` | `Assets/Nearside.png` | 256 px, taken from the ico. |
| `Assets/tray-*.ico` | `Assets/tray-*.png` | 48 px, taken from the icos. |

Linux-only files, with no Windows twin:

- `Glyphs.cs`: Windows draws icons with the Segoe Fluent Icons font, which Linux doesn't have. This file maps each Segoe codepoint the app uses to a Fluent UI System Icons outline, which Controls.cs's `FontIcon` then draws. When an upstream change uses a new glyph, add its codepoint here.
- `Desktop.cs`: what Windows does with explorer.exe and the shell.
  - `Open`: opens a file or link with xdg-open.
  - `Reveal`: shows a file in the file manager (FileManager1 over D-Bus).
  - `Folder`: looks up the XDG user folders.
- `GlobalShortcut.cs`: Ctrl+Alt+N through KDE's kglobalaccel (see below).
- `DevTests.cs`: hidden `--video-test <file.h264> [seconds]` and `--sound-test <file.ogg>`, to check video and sound with no phone (see below).

## The launcher's shortcut

On KDE, `GlobalShortcut` registers the launcher's shortcut (`LauncherShortcut.Current`, Ctrl+Alt+N by default) with kglobalaccel over D-Bus: component `nearside`, action `launcher`. It then listens for `globalShortcutPressed`. The shortcut appears in System Settings → Keyboard → Shortcuts under "Nearside", where it can be changed too; Nearside's setting then follows what's in force at the next start. Nearside's own Settings (Phone apps → Open the launcher) changes it with kglobalaccel's `setShortcut` (`NoAutoloading`); if another app holds the new one, the old one is put back and the row says so.

Without kglobalaccel (other desktops), bind a key to this command in the desktop's own shortcut settings:

```
Nearside --launcher
```

(Run from a build, that's `dotnet /path/to/Nearside.dll --launcher`.) The command asks the running Nearside to open its launcher, through SingleInstance. On KDE you can do the same in System Settings → Keyboard → Shortcuts → Add New → Command or Script.

## Video and sound

These use the system's FFmpeg 9 (`libavcodec.so.63`; on Fedora, `ffmpeg-libs` from RPM Fusion) and PulseAudio's client library (`libpulse-simple.so.0`, which pipewire-pulse serves).

To decode on the graphics card, VA-API needs a driver that can decode H.264 and HEVC. Fedora's stock `mesa-va-drivers` has these codecs turned off; swap it for RPM Fusion's:

```
sudo dnf swap mesa-va-drivers mesa-va-drivers-freeworld
```

Without that driver, video decodes on the processor; the log says "decoding on the processor".

To test without a phone:

- `--video-test <file.h264> [seconds]` feeds an H.264 Annex B file at 60 frames a second and logs each second's frame rate and decode and draw times.
- `--sound-test <file.ogg>` plays an Ogg Opus file's packets through the sound path, for 2 s at most.

To make test files:

```
ffmpeg -f lavfi -i testsrc2=size=1080x2400:rate=60 -t 10 -c:v libx264 -profile:v main -bf 0 -bsf:v h264_mp4toannexb test.h264
ffmpeg -f lavfi -i "sine=frequency=440:duration=1.5" -af volume=0.15 -ac 2 -c:a libopus test.ogg
```

## How the engine is pumped

On Linux, Swift's MainActor is the process's main thread, which is Avalonia's UI thread. `Native.LinuxWakeFd()` returns a file descriptor that becomes readable when the engine has work.

1. A background thread polls that descriptor.
2. When it wakes, it posts `LinuxDrain()` + `Pump()` to the UI thread, and waits for that to finish before polling again.
3. A 100 ms DispatcherTimer does the same, as a backstop.

## Notifications on Linux

Notifications use `org.freedesktop.Notifications` over D-Bus, the same as Plasma's own.

- **Matching the Windows behaviour.** The same engine events (`notify`, `notifyLocal`, `notifyRemove`, `notifyKeepOnly`, `notifyRemoveAll`, `notifyReconcile`) lead to the same commands (`notifAction`, `notifOpenHere`, `notifOpened`, `notifDismissed`, `callAct`, `callDeclineText`).
- **Dismissals.** `NotificationClosed` with reason 2 means the user dismissed it, and sends `notifDismissed` at once. So `notifyReconcile` has nothing to do.
- **Inline reply.** A reply button uses KDE's inline reply: the `inline-reply` action, then the `NotificationReplied` signal. On servers without the `inline-reply` capability, reply buttons are left out.
- **Quiet notifications** get urgency low and `suppress-sound`.
- **Calls** get urgency critical. Each quick reply is its own button, because freedesktop notifications have no combo box.
- **Not ported:** Windows' right-click "Mute notifications from {app}". Freedesktop notifications have no menu; the panel's card still offers it.

## Installing the system pieces

Two features need files outside the user's home folder. Without them, Nearside still runs: phone apps open without a password, and there is no camera.

**Password before phone apps (polkit):**

```
sudo install -m 644 linux/polkit/dev.nearside.unlock.policy /usr/share/polkit-1/actions/
```

**Nearside Camera (v4l2loopback):** you need the v4l2loopback module (on Fedora, `akmod-v4l2loopback`).

```
sudo install -m 644 linux/modprobe/nearside-camera.conf /etc/modprobe.d/nearside-camera.conf
sudo install -m 644 linux/modprobe/nearside-camera-load.conf /etc/modules-load.d/nearside-camera.conf
sudo modprobe -r v4l2loopback; sudo modprobe v4l2loopback
```

The camera then appears as `/dev/video42`. A module already loaded with other options has to be reloaded, as in the last line.

**Locking again.** Phone apps lock again on logind's session `Lock` signal, when `LockedHint` turns true (Plasma's screen locker sets it), and on `PrepareForSleep(true)`. The display turning off alone doesn't lock them.

## Dragging a phone file out

Windows hands a drop a streamed file at once and fills it while the phone sends it. Avalonia's drag
(XDND, through XWayland) gives the drop target a path it reads right away, and the engine needs the
UI thread to pull the file, so a drag can't wait at the drop. `PhotoTiles.Draggable(control, name,
fetch, log, allowed, refused)` starts the drag once the file is here: resting on a tile or pressing
it already starts pulling it, moving with the button down waits for it (busy cursor), and letting go
first cancels. The file goes as an `IStorageFile` (`DataTransferItem.CreateFile`) through
`DragDrop.DoDragDropAsync`, marked as Nearside's own. A name that needs cleaning gets a copy beside
the pulled file. The panel's photo strip uses it through `PhotoTiles.Tile`.

## Seams left for later phases

Every stub is marked `TODO(phase: …)` in its file. To list them all:

```
grep -rn "TODO(phase" linux/App
```

| Phase | Where | What it needs |
|---|---|---|
| panel polish | `PanelWindow.axaml.cs` | Dragging a photo out of the panel (`PhotoTiles`). Staying open for a file picked up in another app after a press outside (needs the mouse button's state outside XWayland). |
| packaging | `Updates.cs` | Installing updates in place. |

## Porting an upstream Windows UI commit

1. See what changed: `git show <sha> -- windows/App`.
2. For each file in the diff, find its twin in the table above and make the same change there. Use the same names, comments and strings. For anything that has no direct Avalonia equivalent, use these swaps:
   - **WinUI properties:**
     - `Visibility.Visible/Collapsed` → `IsVisible = true/false`
     - `ThemeResource` → `DynamicResource`
     - `(Brush)Application.Current.Resources["X"]` → `Blocks.Brush("X")`
     - `Padding` on a Panel → `Margin`
     - `FontWeights.X` → `FontWeight.X`
   - **Styles:**
     - `Style = AccentButtonStyle` → `Classes.Add("accent")`
     - `SubtleButtonStyle` → `Classes.Add("subtle")`
   - **Events and input:**
     - `ToolTipService.SetToolTip` → `ToolTip.SetTip`, or `Blocks.Describe` (tooltip plus name)
     - `ToggleSwitch.IsOn`/`Toggled` → `IsChecked`/`IsCheckedChanged`
     - `MenuFlyoutItem` → `MenuItem`
     - `ListView.ItemClick` → `Tapped`, then read the row's `DataContext`
   - **Images:**
     - `BitmapImage` → `new Bitmap(path)`, or `Bitmap.DecodeToHeight` / `DecodeToWidth`
   - **Windows and the shell:**
     - `AppWindow.*` → the `Window`'s own properties: `Position`, `Width`/`Height`, `Topmost`, `ShowInTaskbar`, `WindowDecorations`
     - explorer `/select` → `Desktop.Reveal`
     - shell-execute → `Desktop.Open`
   - **Glyphs:** a new Segoe glyph needs an entry in `Glyphs.cs`.
3. If the commit touches a file that is still a stub, note it on that phase (or port that file in full).
4. Build and check:

```
cd linux/App && dotnet build
timeout 8 dotnet run -- --demo
dotnet run -- --demo --shot /tmp/panel.png
```

The last command saves a screenshot of the panel. Add `--settings`, or `--setup <page>`, to capture those windows instead.

Other demo flags:

- `--messages`, `--call`: the Messages window and the call card. These work with `--shot`.
- `--media`: a made-up track in the desktop's media controls (MPRIS).
- `--shortcuts` writes the demo's apps as desktop entries when the setting is on; `--shortcuts-off` removes them. Point `XDG_DATA_HOME`, `XDG_CONFIG_HOME` and `XDG_RUNTIME_DIR` at a scratch folder first.
- `--camera-test` (not a demo flag): a test picture in place of the phone's camera.
