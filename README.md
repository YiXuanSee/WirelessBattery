# BtBattery

Shows the battery level of connected Bluetooth devices on the Windows taskbar, left of the tray.

- **Build:** run `build.cmd`. It uses the C# compiler that ships with Windows; nothing to install.
- **Run:** start `BtBattery.exe`. This also registers it to start with Windows.
- **Undo:** right-click it and choose "Exit and don't start with Windows".
- **List readings:** `BtBattery.exe --check` prints each connected device.
  The prompt may return before the output; use `start /wait BtBattery.exe --check` in cmd to avoid that.

A level at or below 25% turns orange with a `!`. Change `LowPercent` in `Program.cs` to adjust it.

## Which devices work

Any brand or model, Bluetooth LE or classic. Hover to see every connected device; the taskbar shows those whose
battery level Windows knows, and the rest are listed with a `-`. If Windows Settings shows no battery for a device, BtBattery can't either: some devices
don't report one, or only report it to their maker's own app.

## Limits

- Only a taskbar at the bottom of the primary monitor.
- Shows exactly what the device last reported, within about 5 seconds. How often a device reports is up to the device;
  hover to see when it last did.
