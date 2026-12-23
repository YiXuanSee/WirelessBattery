# Wireless Battery

Previously known as BtBattery.

Shows the battery level of connected wireless devices, on Bluetooth or a USB receiver, on the Windows taskbar, left of the tray.

- **Download:** `BtBattery.exe` from the [latest release](https://github.com/YiXuanSee/WirelessBattery/releases/latest).
- **Build:** run `build.cmd`. It uses the C# compiler that ships with Windows; nothing to install.
- **Run:** start `BtBattery.exe`. This also registers it to start with Windows.
- **Undo:** right-click it and choose "Exit and don't start with Windows".
- **List readings:** `BtBattery.exe --check` prints each connected device.
  The prompt may return before the output; use `start /wait BtBattery.exe --check` in cmd to avoid that.

A level at or below 25% turns orange with a `!`. Change `LowPercent` in `Program.cs` to adjust it.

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

## Limits

- Only a taskbar at the bottom of the primary monitor. Sits left of the weather widget when that is next to the tray.
- Shows exactly what the device last reported, within about 5 seconds. How often a device reports is up to the device;
  hover to see when it last did.
- Devices on a USB receiver are asked once a minute. A sleeping one keeps its last level; if it was already asleep when
  BtBattery started, it appears within a minute of waking up.
