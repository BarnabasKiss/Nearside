# Phones Nearside is tested on

Nearside depends on parts of Android that phone makers can change: Wireless debugging, virtual
displays, the in-call audio paths and the camera. So it can work fully on one phone and only
partly on another. This page lists every phone someone has tried, and how each feature did.

**Tried Nearside on your phone?**
[Send a device report](https://github.com/ramiejleh/Nearside/issues/new?template=device_report.yml),
whether it worked or not. Each report becomes a row here, with your name if you'd like.

## The matrix

| Phone | Android | Computer | Clipboard | Notifications | Text messages | Files | Phone apps in windows | Computer's mic in apps | Calls | Webcam | USB | Reported by |
|---|---|---|---|---|---|---|---|---|---|---|---|---|
| Google Pixel 9 Pro | 17 beta (API 37) | Mac (macOS 27), Windows 11 | Works | Works | Works | Works | Works | Works | Works | Works | Works | Maintainer |
| Google Pixel 8 Pro | 17 | Mac (macOS 15) | Works | Works | Works | Works | Works | Works | Works | Not tried | Not tried | [cnmnzo](https://github.com/cnmnzo) ([#6](https://github.com/ramiejleh/Nearside/issues/6)) |

**Works**: everything in that feature did what the [feature list](features.md) says.
**Partly**: some of it worked; the notes below say what didn't. **No**: it didn't work.
**Not tried**: the reporter didn't get to it.

## Notes per phone

### Google Pixel 9 Pro (Android 17 beta)

The phone Nearside is built on, used every day with a MacBook Air (Apple M5) and a Windows 11 PC.
Every feature works, over Wi-Fi and over USB. Phone-app windows at 90 or 120 frames a second
haven't been checked yet.

### Xiaomi, Redmi and POCO (HyperOS, MIUI)

Wireless debugging alone isn't enough on these phones: HyperOS blocks installing apps over it, and
stops Nearside from turning Wireless debugging back on after the phone changes Wi-Fi. Before
setup ([#2](https://github.com/ramiejleh/Nearside/issues/2), found on a POCO F6):

1. Sign in to a Xiaomi account on the phone (Settings, Xiaomi account). HyperOS won't change the
   next two switches without one.
2. Switch Wi-Fi off and use mobile data for a moment: Xiaomi's check of the switches often fails
   over Wi-Fi.
3. In Settings, Additional settings, Developer options, turn on **Install via USB** and **USB
   debugging (Security settings)**. Despite the names, both apply to Wireless debugging too.
4. Turn Wi-Fi back on, on the same network as the computer, and run setup.

Setup says which switch is missing if it hits either block.

## What tends to differ between phones

- **Calls through the computer** use the in-call audio paths that Pixel's Call Screen uses. Phones
  that don't offer them keep the call's sound on the phone: Nearside then leaves calls there.
- **Phone apps in windows** use Android's virtual displays. Makers can limit them, or how many
  apps can run on them at once; these reports will show which do.

## Adding a row

Maintainers add a row from each device report: the phone and Android version as reported, each
feature's result, and a note for anything that was Partly or No (with a link to its issue). A
second report for the same phone and Android version updates its row; a different Android version
gets a row of its own.
