# Publishing BtBattery to the Microsoft Store

## Steps

1. Register as an individual developer at https://storedeveloper.microsoft.com and reserve the name in Partner Center.
2. Copy the three Product identity values from Partner Center into `AppxManifest.xml`.
3. Install the Windows SDK, then run `pack.cmd`. It builds the app and creates `BtBattery.msix`.
4. Test the package before uploading (below).
5. Create a submission: upload `BtBattery.msix`, paste the listing text, add screenshots, submit.

For an update: raise `Version` in `AppxManifest.xml`, run `pack.cmd`, and upload it as a new submission.

## Test the package locally

Turn on Developer Mode in Windows Settings, exit any running BtBattery, then in PowerShell from this folder:

    Add-AppxPackage -Register layout\AppxManifest.xml

Open BtBattery from Start and check that:

- the levels appear left of the tray, and hovering lists every connected device
- with Bluetooth off, a single icon appears and hovering says no devices are connected
- right-click > "Startup settings..." opens Windows Settings, and BtBattery is listed there
- it starts by itself after signing out and in

Remove it with `Get-AppxPackage *BtBattery* | Remove-AppxPackage`.

## Listing text

**Category:** Utilities & tools

**Short description:** See the battery level of your Bluetooth devices on the taskbar.

**Description:**

BtBattery shows the battery level of your connected Bluetooth devices right on the Windows taskbar, next to the tray.
No clicking and no digging through Settings.

It works with mice, keyboards, headsets and other Bluetooth devices, from any brand, that report their battery level to
Windows. Hover to see every connected device and when it last reported. Devices that don't share a battery level with
Windows are listed with a "-".

BtBattery starts with Windows. You can turn that off in Settings > Apps > Startup.

Requires a taskbar at the bottom of the main display.

**Features:**

- Battery levels always visible on the taskbar
- Bluetooth LE and classic devices
- Low batteries (25% or less) turn orange with a "!"
- Hides during fullscreen video and games
- Light and dark taskbars
- No ads, no tracking, no network access

**Search terms:** bluetooth battery, battery level, headset battery, mouse battery, keyboard battery, taskbar battery

**Privacy policy URL:** https://github.com/YiXuanSee/BtBattery/blob/main/PRIVACY.md

**Support URL:** https://github.com/YiXuanSee/BtBattery/issues

**Logo:** `listing-logo-300.png`

**Screenshots:** take at least one on Windows, 1366 x 768 or larger, showing the taskbar and the hover text. Check that
no personal device names or windows are visible.

**Why runFullTrust is needed:** BtBattery is a Win32 desktop app. It reads Bluetooth battery levels through the Windows
Configuration Manager API and draws a small window over the taskbar; neither is possible from an app container.

**Notes for certification:** BtBattery has no main window. After launch it appears on the taskbar, left of the tray.
With no Bluetooth device connected it shows a single Bluetooth icon; hover for status, right-click for the menu.
It needs a bottom taskbar on the primary display.
