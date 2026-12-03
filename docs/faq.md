# Questions

Short answers. Everything Nearside does is in [features.md](features.md); setting it up is in
[Getting started](getting-started.md).

## Does my phone need root?

No. Nearside uses Android's wireless debugging (or a USB cable), like scrcpy and Shizuku. You pair
once with a QR code. After a reboot or a Wi-Fi change, the computer reconnects by itself.

## Is wireless debugging safe?

Nearside only talks to the phone you paired: it pins the phone's key when you pair. Both sides
prove who they are before doing anything. Phone apps open only after Touch ID, Windows Hello or
your password, and the phone always shows when they're open. The details are in
[security.md](security.md).

## Does anything go through a server?

No. There's no server, account or tracking. Your phone and computer talk directly.

## How is it different from scrcpy?

scrcpy mirrors your phone when you need it, on any computer. Nearside runs in the background and
adds notifications, texts, calls, a clipboard history, and apps as real windows. It builds on
scrcpy's techniques and credits them.

## What about Phone Link or KDE Connect?

Phone Link is Windows only. KDE Connect doesn't open phone apps in windows on a Mac. Nearside does
both computers.

## Does it work on Samsung, OnePlus or Xiaomi?

It should on Android 11 or later, but so far it's only tested on a Pixel.
[Send a device report](https://github.com/ramiejleh/Nearside/issues/new?template=device_report.yml),
working or not; each one adds a row to the [device list](devices.md). Calls through the computer
may stay on the phone on other brands.

## Do I have to unlock my phone?

No. Phone apps open on the computer while the phone stays locked, and you can keep using the phone
at the same time.

## Why isn't the phone app on Google Play?

It needs SMS and notification access that Google restricts. Your computer installs and updates it.

## Why does Windows warn about the installer?

It isn't code-signed yet, as a certificate costs money every year. Choose **More info**, then
**Run anyway**. Each release lists its checksums. The Mac app is signed and notarised by Apple.

## Why do some apps show black?

Banking apps and some screens block capture. The window says so and offers to open the app on your
phone.

## The computer can't find my phone

The panel says why and what to try. Most often the phone is on another Wi-Fi, or wireless
debugging went off when it changed networks: turn it back on, or plug the phone in. Guest and
office networks often keep devices from reaching each other; a USB cable works there. If the
phone was reset or removed this computer from its paired devices, choose **Set up again** in the
panel.

## What about battery?

Windows you aren't looking at slow down or pause, and the phone's helper idles when nothing is
open. If you notice a difference, please open an issue with your phone model.

## Linux?

Not yet. The engine already builds on Linux, and [adding-a-platform.md](adding-a-platform.md)
describes the rest. Help is welcome.

## Something else?

Ask in [Discussions](https://github.com/ramiejleh/Nearside/discussions). Found a vulnerability?
Report it privately; see [SECURITY.md](../SECURITY.md).
