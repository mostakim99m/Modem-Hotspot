# Modem Hotspot

Share your USB modem, mobile broadband or LAN internet as a WiFi hotspot — with live speed, data use, speed limits and blocking for every connected device.

<p align="center"><img src="docs/screenshot.png" alt="Modem Hotspot" width="640"></p>

## Features

- One-tap power button; WiFi name, password and internet source right on the main screen.
- Two hotspot types: **Wi-Fi Direct** (also with USB modems) or Windows' own **Mobile Hotspot**.
- Works with USB modems and mobile broadband (where Windows' own Mobile Hotspot often refuses), LAN and WiFi.
- Works on lines that only allow the PC itself (replies sent with TTL 1), where Windows' Mobile Hotspot shows "No internet".
- Connected devices with live download/upload speed and data used.
- **Speed limit per device** — one default for all, or a different limit for any device (download and upload).
- **Block** a device's internet without kicking it off the WiFi; rename devices.
- **Ad blocker** and **block social networks** for every connected device.
- **Maximum devices**: only the first devices get internet.
- **Usage statistics** per device (today, this month, ...) and a list of **sites visited**.
- Turns itself off after a chosen time with no devices, to save mobile data.
- Start with Windows (no UAC prompt), runs in the tray, light/dark theme that can follow Windows.

## Download

Get the latest version from **[Releases](https://github.com/mostakim99m/Modem-Hotspot/releases/latest)**:

| File | Description |
|---|---|
| `ModemHotspot-Setup-x.y.exe` | Installer |
| `ModemHotspot-Portable-x.y.zip` | Portable — unzip to a permanent folder and run `ModemHotspot.exe` |

Requires 64-bit Windows 10 or 11 with a WiFi adapter, and administrator rights.

> Windows SmartScreen may warn on first run because the app is not code-signed: choose **More info › Run anyway**.

## How it works

The hotspot is a Wi-Fi Direct access point shared with Windows Internet Connection Sharing. Windows has no way to limit the speed of shared traffic (its QoS policies only pace the PC's own programs), so speed limits and blocking use [WinDivert](https://reqrypt.org/windivert.html): the hotspot devices' packets are held back until their speed allows. WinDivert's signed driver (`WinDivert64.sys`) ships with the app and runs only while a limit or a block is set; without one the hotspot is plain Internet Connection Sharing. Live speed and data use per device are shown while the limiter runs.

## Building

Run **Actions › Build Windows › Run workflow** (version from the `VERSION` file). To build locally, run `build.bat` — it uses the C# compiler built into Windows; copy `WinDivert.dll` and `WinDivert64.sys` from the x64 folder of the [WinDivert 2.2 zip](https://github.com/basil00/WinDivert/releases) next to the exe.

You can also upload a `.zip` of the updated source to the repo root (**Add file › Upload files**): it is unpacked into the repo, built and released automatically. Bump the version first.

WinDivert is free software under the LGPL v3; its licence is included with the app.

---

Developed by **Mostakim Alam**
