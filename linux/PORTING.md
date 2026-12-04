# Porting between windows/App and linux/App

`linux/App` (C#, Avalonia 12, .NET 10) is a twin of `windows/App` (C#, WinUI 3). The two match file for file: same file names, same class names, same methods, same comments and the same user-facing strings, wherever Linux allows. A Linux-specific line has a comment that starts `Linux:` and says why. That way an upstream change to the Windows app can be carried over by reading its diff next to the twin file.

The engine (`core/`, Swift) is shared. The Linux app loads it as `libNearsideBridge.so`, built by `swift build` in `linux/` into `linux/.build/<config>/`. `Nearside.csproj` copies it next to the app.

## Windows → Linux file map

| windows/App | linux/App | Notes |
|---|---|---|
| `Nearside.csproj` | `Nearside.csproj` | Avalonia 12.2.1, Tmds.DBus.Protocol 0.95.2, QRCoder 1.9.0. Copies `../.build/$(SwiftConfiguration)/libNearsideBridge.so` and `../build/phone-app.apk` + `phone-app.version`, when they exist. |
| `app.manifest` | not needed on Linux | Holds Windows' DPI awareness and OS compatibility; Avalonia handles scaling itself. |
| `Program.cs` | `Program.cs` | Same single-instance logic; then Avalonia's `StartWithClassicDesktopLifetime` on the process's main thread, which is also the engine's MainActor. |
| `App.xaml` | `App.axaml` | Fluent theme that follows the system's light or dark. WinUI's brush names (`TextFillColorSecondaryBrush`...) are defined there, so the code reads the same. |
| `App.xaml.cs` | `App.axaml.cs` | Same wiring and `--demo` handling. If `libNearsideBridge.so` is missing, it logs the problem and quits. |
| `AppSettings.cs` | `AppSettings.cs` | JSON in `$XDG_CONFIG_HOME/Nearside/app.json` (Windows uses the registry). Same keys. |
| `Log.cs` | `Log.cs` | `$XDG_STATE_HOME/Nearside/nearside.log` (default `~/.local/state`). |
| `SingleInstance.cs` | `SingleInstance.cs` | A Unix socket in `$XDG_RUNTIME_DIR` (Windows uses a mutex and a window message). |
| `Startup.cs` | `Startup.cs` | An XDG autostart file, `~/.config/autostart/nearside.desktop`. |
| `TrayIcon.cs` | `TrayIcon.cs` | Avalonia's TrayIcon, which appears as a StatusNotifierItem on KDE. Tray icons are PNGs. |
| `PanelWindow.xaml` | `PanelWindow.axaml` | Same layout and names. `Visibility` becomes `IsVisible`, `ThemeResource` becomes `DynamicResource`. |
| `PanelWindow.xaml.cs` | `PanelWindow.axaml.cs` | A StatusNotifierItem doesn't say where it is, so the panel opens in the corner nearest the system panel. Dragging a photo out is still to do (see seams). |
| `SetupWindow.xaml` | `SetupWindow.axaml` | `TextBox.Header` becomes a TextBlock above the box. |
| `SetupWindow.xaml.cs` | `SetupWindow.axaml.cs` | The QR code is a PNG from QRCoder, loaded as an Avalonia Bitmap. |
| `SettingsWindow.cs` | `SettingsWindow.cs` | Windows-only wording is adapted ("sign in", "application menu", "the desktop's media controls"). "Ask for Windows Hello" becomes "Ask for your password" (AuthGate is a stub). |
| `Controls.cs` | `Controls.cs` | Choice and Blocks as on Windows, plus Avalonia stand-ins for WinUI controls: FontIcon, ProgressRing, InfoBar, SelectorBar/SelectorBarItem and ContentDialog. |
| `NotificationList.cs` | `NotificationList.cs` | |
| `NotificationApps.cs` | `NotificationApps.cs` | |
| `Notifications.cs` | `Notifications.cs` | Uses freedesktop notifications over D-Bus (see below). |
| `ArrivalCard.cs` | `ArrivalCard.cs` | A borderless top-most window, not activated. |
| `Updates.cs` | `Updates.cs` | Checks the Linux fork's GitHub "latest release". Install opens the release page. There is no WinSparkle. |
| `UpdateWindow.cs` | `UpdateWindow.cs` | The button reads "Open Download Page" instead of "Install and Restart". |
| `Shots.cs` | `Shots.cs` | Renders the window with RenderTargetBitmap. |
| `AuthGate.cs` | `AuthGate.cs` | **Stub**: keeps the setting and the API, and always allows. |
| `SystemMedia.cs` | `SystemMedia.cs` | `MediaArt` is real. `SystemMedia` is a **stub**: MPRIS comes later. |
| `CallCard.cs` | `CallCard.cs` | **Stub**: a ringing call still shows as a notification. |
| `PhoneWindow.cs` | `PhoneWindow.cs` | **Stub**: `OpenAsync`, `Route` and `ShowDemo`. |
| `Recents.cs` | none yet | Comes with PhoneWindow (phone-windows phase). |
| `LauncherWindow.cs` | `LauncherWindow.cs` | **Stub**: a placeholder window. |
| `MessagesWindow.cs` | `MessagesWindow.cs` | **Stub**: a placeholder window. |
| `PhoneAppShortcuts.cs` | `PhoneAppShortcuts.cs` | `PackageFrom`, `SafePackage` and `Arguments` are real. Writing the shortcuts is a **stub** (later: `.desktop` files). |
| `TaskbarIdentity.cs` | not needed on Linux | Windows' AppUserModelID and taskbar grouping. On Linux the window class (`WmClass = "Nearside"`) and the `.desktop` file do this. |
| `Win32.cs` | not needed on Linux | Win32 P/Invoke for DPI, work area, foreground window and so on. Avalonia's `Screens` and `Window` APIs cover the same. |
| `Engine/Native.cs` | `Engine/Native.cs` | Same imports from `NearsideBridge`, plus `nearside_linux_wake_fd` and `nearside_linux_drain`. |
| `Engine/EngineHost.cs` | `Engine/EngineHost.cs` | Pumps the engine (see below). |
| `Engine/Snapshot.cs` | `Engine/Snapshot.cs` | Copied unchanged. |
| `Engine/Demo.cs` | `Engine/Demo.cs` | Copied unchanged. |
| `Audio/Sound.cs` | `Audio/Sound.cs` | **Stub**: `SoundRouter.Install`. |
| `Audio/Microphone.cs` | `Audio/Microphone.cs` | **Stub**: `MicRouter.Install`. |
| `Video/VideoRouter.cs` | `Video/VideoRouter.cs` | **Stub**: `VideoRouter.Install`. |
| `Video/CameraFeed.cs` | `Video/CameraFeed.cs` | **Stub**: keeps the `Front` setting; `Start` does nothing. |
| `Video/Decoder.cs` | none yet | Video phase (FFmpeg / VA-API). |
| `Video/VideoView.cs` | none yet | Video phase. |
| `Assets/Logo.png` | `Assets/Logo.png` | |
| `Assets/Nearside.ico` | `Assets/Nearside.png` | 256 px, taken from the ico. |
| `Assets/tray-*.ico` | `Assets/tray-*.png` | 48 px, taken from the icos. |

Linux-only files, with no Windows twin:

- `Glyphs.cs`: Windows draws icons with the Segoe Fluent Icons font, which Linux doesn't have. This file maps each Segoe codepoint the app uses to a Fluent UI System Icons outline, which Controls.cs's `FontIcon` then draws. When an upstream change uses a new glyph, add its codepoint here.
- `Desktop.cs`: what Windows does with explorer.exe and the shell.
  - `Open`: opens a file or link with xdg-open.
  - `Reveal`: shows a file in the file manager (FileManager1 over D-Bus).
  - `Folder`: looks up the XDG user folders.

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

## Seams left for later phases

Every stub is marked `TODO(phase: …)` in its file. To list them all:

```
grep -rn "TODO(phase" linux/App
```

| Phase | Where | What it needs |
|---|---|---|
| video | `Video/VideoRouter.cs`; to add: `Video/Decoder.cs`, `Video/VideoView.cs` | `Native.SetVideoHandler`, a decoder, and a view to draw the frames. |
| phone windows | `PhoneWindow.cs`; to add: `Recents.cs` | Built on the video phase. |
| audio | `Audio/Sound.cs`, `Audio/Microphone.cs`, `SystemMedia.cs` | PipeWire/PulseAudio for sound and the mic; MPRIS for media controls. |
| launcher | `LauncherWindow.cs`, `PhoneAppShortcuts.cs`, `TrayIcon.cs` | The Ctrl+Alt+N hotkey through kglobalaccel, and `.desktop` shortcuts. |
| messages | `MessagesWindow.cs` | |
| calls | `CallCard.cs` | |
| camera | `Video/CameraFeed.cs` | v4l2loopback. |
| lock gate | `AuthGate.cs`, `TrayIcon.cs` | A password prompt (polkit or similar), and logind's Lock/PrepareForSleep signals. |
| panel polish | `PanelWindow.axaml.cs` | Dragging a photo out of the panel; `FetchForDrag` is already in place. |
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
