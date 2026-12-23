# BtBattery

Shows the battery level of connected wireless devices, on Bluetooth or a USB receiver, on the Windows taskbar, left of the tray.

- **Build:** run `build.cmd`. It uses the C# compiler that ships with Windows; nothing to install.
- **Run:** start `BtBattery.exe`. This also registers it to start with Windows.
- **Undo:** right-click it and choose "Exit and don't start with Windows".
- **List readings:** `BtBattery.exe --check` prints each connected device.
  The prompt may return before the output; use `start /wait BtBattery.exe --check` in cmd to avoid that.

A level at or below 25% turns orange with a `!`. Change `LowPercent` in `Program.cs` to adjust it.

## Which devices work

- **Bluetooth**, LE or classic, any brand: the level Windows knows, or else the one the device declares over HID.
- **USB receivers**, any brand, if the device declares a standard HID battery.
- **Logitech** receivers and gaming devices (HID++ 2.0). Models that only report a voltage get an estimated level.
- **Xbox controllers**: Empty, Low, Medium or Full; they report nothing finer.

Hover to see every connected Bluetooth device; those without a known level are listed with a `-`.

Other makers' receivers (Razer, Corsair, SteelSeries, ...) that use a private protocol don't show up: each one needs
its own code, like `ReadLogitech` in `Program.cs`.

## Limits

- Only a taskbar at the bottom of the primary monitor.
- Shows exactly what the device last reported, within about 5 seconds. How often a device reports is up to the device;
  hover to see when it last did.
- Devices on a USB receiver are asked once a minute. A sleeping one keeps its last level; if it was already asleep when
  BtBattery started, it appears within a minute of waking up.
