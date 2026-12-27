# Wireless Battery

Previously known as BtBattery.

Shows the battery level of connected wireless devices, on Bluetooth or a USB receiver, on the Windows taskbar, left of the tray.

- **Install:** open `WirelessBatterySetup.exe` from the [latest release](https://github.com/YiXuanSee/WirelessBattery/releases/latest).
  You choose the folder, a desktop shortcut and whether it starts with Windows. It needs no administrator rights.
  The file isn't signed yet, so Windows may warn about it.
- **Update:** by itself. It looks for a new release on GitHub once a day and installs it in the background.
- **Change, repair or uninstall:** in Windows Settings > Apps > Installed apps, choose Modify or Uninstall. Opening the setup file again also offers all three.
- **Coming from the 1.0.0 `BtBattery.exe`:** install as above, then delete the old file.
- **Stop it starting with Windows:** right-click it and choose "Exit and don't start with Windows". To turn that on again, use Change.
- **Build:** run `build.cmd`. It uses the C# compiler that ships with Windows; nothing to install. The built `BtBattery.exe`
  runs without installing and doesn't update itself; a copy with "Setup" in its name is the installer.
- **List readings:** `BtBattery.exe --check` prints each connected device.
  The prompt may return before the output; use `start /wait BtBattery.exe --check` in cmd to avoid that.

A level at or below 25% turns orange with a `!`. Change `LowPercent` in `Program.cs` to adjust it.

A charging device turns green with a bolt on its icon, if it says that it is charging. Bluetooth devices mostly don't: Windows
keeps only their level. Neither do Xbox controllers, nor the brands whose charging state needs a separate query, such as Razer.

## Which Windows versions

Windows 10 version 1903 or later, and Windows 11.

## Which devices work

- **Bluetooth**, LE or classic, any brand: the level Windows knows, or else the one the device declares over HID.
- **USB receivers**, any brand, if the device declares a standard HID battery.
- **Receivers with a maker's own protocol**, by the table in `Protocols.cs`: Razer, Corsair, SteelSeries, HyperX, ASUS,
  Jabra, JBL, PlayStation controllers, and the receiver chips behind many keyboards and mice (AULA, AJAZZ, Akko, ATK, VXE,
  VGN, MCHOSE, Redragon, DAREU, Pulsar, ...).
- **Logitech** receivers and gaming devices (HID++ 2.0). Models that only report a voltage get an estimated level.
- **Xbox controllers**: Empty, Low, Medium or Full; they report nothing finer.

Hover to see every connected Bluetooth device; those without a known level are listed with a `-`.

Only a Logitech PRO X Wireless mouse, a keyboard on a `05AC:024F` "2.4G Dongle" and a Bluetooth speaker were tested with
this app. The rest of the table follows published protocols and has not been tried on real devices here.

**A device is missing?** There is no common standard for USB receivers, so an unknown one can't be read. Add a line to
`Protocols.cs` (its header explains the format), run `build.cmd`, then `test.ps1` to check the table.

`Protocols.cs` is adapted from [Battery Hub](https://github.com/battery-hub/battery-hub) (MIT, see `THIRD-PARTY.txt`).

## Compared with similar apps

As of 24 December 2026. The other columns come from each project's README and latest release (for Pips, also its source), not from testing.

| | Wireless Battery 1.3.1 | [BatteryHub](https://github.com/krisgfx9/Wireless-Device-Battery-Monitor) 1.1.5 | [Battery Hub](https://github.com/battery-hub/battery-hub) 2.1.3 | [Pips](https://github.com/a-mayur/pips) 1.0.5 |
|---|---|---|---|---|
| Windows download | 112 KB installer | 2.4 MB zip or 3.9 MB installer | 113 MB installer | 539 KB exe |
| Levels shown | On the taskbar | On the taskbar or as tray icons | Tray icons and a dashboard | On the taskbar |
| Taskbars on other monitors | No | Yes | Not applicable | Not stated |
| Bluetooth devices | Yes | Yes | Yes | Yes |
| USB receivers | Many | Many | Many, plus a setup scan for unknown ones | No |
| Low battery | Turns orange | Turns red, notification | Notification | Turns red |
| Battery history | No | Yes | Yes | Not stated |
| Goes online | Daily update check and download (Store version: licence check by Windows) | Update check, can be turned off; device requests you send | Update check and download | Update check, can be turned off |
| Windows versions | 10, 11 (1.0.0 also 7 and 8.1) | 10, 11 | 10, 11 | 11 |
| Licence | MIT | GPL-3.0 | MIT | GPL-3.0 |

**Pick another app** for low-battery notifications, battery history or levels on every monitor. Wireless Battery is for a small,
read-only display.

## Limits

- Only a taskbar at the bottom of the primary monitor. Sits left of the weather widget when that is next to the tray.
- When app icons leave too little room, each device shrinks to an icon with a small bar and number. If even that doesn't fit,
  only the lowest ones show; hover to see the rest. Without room for one, they hide until there is.
- Shows exactly what the device last reported, within about 5 seconds. How often a device reports is up to the device;
  hover to see when it last did.
- Devices on a USB receiver are asked once a minute. A sleeping one keeps its last level; if it was already asleep when
  BtBattery started, it appears within a minute of waking up.
