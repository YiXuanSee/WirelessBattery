# Microsoft Store package

The Store version is called Wireless Battery. `pack.cmd` builds it as `WirelessBattery.msix`; it needs the Windows SDK. No
code-signing certificate is needed: the Store signs the package.

For an update, raise `Version` in `AppxManifest.xml` (the last number stays 0) and `AssemblyVersion` in `Program.cs`, and run `pack.cmd`.

## The free trial

- Windows doesn't start an app whose trial is over; it offers the purchase instead (Microsoft's documentation).
- The app runs for weeks, so it also watches for the end itself: levels are hidden, and a message offers the Store page or
  closing the app. After a purchase the levels come back without a restart.
- It locks only when an end date has passed. Without a licence Windows answers "inactive trial until 9999", which must not lock.
- `test.ps1` checks these rules. Microsoft has no licence simulator for this API, so a real trial needs a published app.

## Test the package locally

Needs Developer Mode, which allows installing without a certificate. Exit any running BtBattery, then from this folder:

    Add-AppxPackage -Register layout\AppxManifest.xml

This adds Wireless Battery to the startup apps once you open it. Check that:

- the first message appears once, and opening the app again shows the levels
- the levels appear left of the tray, and hovering lists every connected device
- with Bluetooth off and USB receivers unplugged, a single icon appears and hovering says no devices are connected
- right-click > "Startup settings..." opens Windows Settings, and Wireless Battery is listed there
- it starts by itself after signing out and in

Remove it with `Get-AppxPackage *BtBattery* | Remove-AppxPackage`.
