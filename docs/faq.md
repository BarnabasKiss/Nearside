# Questions

Short answers. Everything Nearside does is in [features.md](features.md); setting it up is in
[Getting started](getting-started.md).

## Does my phone need root?

No. Nearside uses Android's Wireless debugging (or a USB cable), like scrcpy and Shizuku, or
without it, only its own phone app. Either way you pair once with a QR code, and after a
reboot or a Wi-Fi change the two reconnect by themselves.

## Do I have to turn on developer options?

No. Without it, Nearside covers notifications, texts, incoming calls, contacts, now playing,
photos, files and links, and the clipboard to the phone. Phone apps in windows, calls through the
computer, the phone's folders, the webcam and USB need Wireless debugging, because Android lets only
Wireless debugging (or a cable) do those things. You can move up later without pairing again;
see [Getting started](getting-started.md#two-ways-to-set-up).

## With or without Wireless debugging?

With it, if you're comfortable turning on developer options: it has every feature, and the
computer keeps the phone app up to date. Go without it if you'd rather not, or if your
work or school manages the phone and blocks developer options.

## Is Wireless debugging safe?

Wireless debugging accepts only computers you pair with it. Nearside only talks to the phone you
paired: it pins the phone's key when you pair, and both sides prove who they are before doing
anything. Phone apps, and your texts, calls, photos and files, show only after Touch ID, Windows
Hello or your password, and the phone always shows when apps are open. To stop a computer
connecting, remove it under **Wireless debugging → Paired devices** on the phone. The details are in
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

It should on Android 11 or later, but so far it's only tested on a Pixel. Xiaomi, Redmi and POCO
phones need two more switches for Wireless debugging; see
[their guide](https://ramiejleh.github.io/Nearside/guides/#xiaomi).
[Send a device report](https://github.com/ramiejleh/Nearside/issues/new?template=device_report.yml),
working or not; each one adds a row to the [device list](devices.md). Calls through the computer
may stay on the phone on other brands.

## Do I have to unlock my phone?

No. Phone apps open on the computer while the phone stays locked, and you can keep using the phone
at the same time.

## Why isn't the phone app on Google Play?

It needs SMS and notification access that Google restricts. With Wireless debugging your computer
installs and updates it. Without it, you install it from the pairing page, and the
computer offers its updates.

## Android won't let me install the phone app

Play Protect blocks apps from outside an app store that read notifications and texts. Pause it for
the install; [this guide](https://ramiejleh.github.io/Nearside/guides/#install-blocked) shows how.
With Wireless debugging this doesn't happen, because the computer installs the app.

## Why does Windows warn about the installer?

It isn't code-signed yet, as a certificate costs money every year. Choose **More info**, then
**Run anyway**. Each release lists its checksums. The Mac app is signed and notarised by Apple.

## Why do some apps show black?

Banking apps and some screens block capture. The window says so and offers to open the app on your
phone.

## The computer can't find my phone

The panel says why and what to try. Most often the phone is on another Wi-Fi, or Wireless
debugging went off when it changed networks: turn it back on, or plug the phone in. Guest and
office networks often keep devices from reaching each other; a USB cable works there. A PC on a
network cable works too: if it can't see the phone the usual way, Nearside tries the addresses on
its network, which takes a few seconds longer. With Wireless debugging, set it up there with the
phone plugged in; Nearside then finds it over Wi-Fi until the phone restarts or Wireless
debugging is turned off and on, when plugging it in once more shows Nearside the way again. If the
phone was reset or removed this computer from its paired devices, choose **Set up again** in the
panel. Without Wireless debugging, open the Nearside app on the phone once. More in
[this guide](https://ramiejleh.github.io/Nearside/guides/#not-found).

## What about battery?

Windows you aren't looking at slow down or pause, and the phone's helper idles when nothing is
open. If you notice a difference, open an issue with your phone model.

## How do I report a problem?

Right after it happens, choose **Save Logs…** in **Settings → Help**, then
[open an issue](https://github.com/ramiejleh/Nearside/issues/new/choose) and attach the file. With
the phone connected, it includes the phone's logs too. Logs never hold your messages,
notifications or clipboard.

## Linux?

Not yet. The engine already builds on Linux, and [adding-a-platform.md](adding-a-platform.md)
describes the rest. Help is welcome.

## Something else?

Ask in [Discussions](https://github.com/ramiejleh/Nearside/discussions). Found a vulnerability?
Report it privately; see [SECURITY.md](../SECURITY.md).
