# AGENTS.md

This file provides guidance to coding agents, including Claude Code (claude.ai/code), when working with code in this repository.

Wireless Battery (internal name: BtBattery) draws the battery levels of connected wireless devices on the Windows taskbar, left of the tray. It is one small exe, shipped both as its own installer on GitHub and as a paid Microsoft Store package with a free trial.

## Commands

Run from the repository root, in PowerShell:

```powershell
.\build.cmd                              # builds BtBattery.exe
.\build.cmd C:\some\other.exe            # builds elsewhere, e.g. while BtBattery.exe is running and locked
powershell -NoProfile -File test.ps1     # checks BtBattery.exe; needs no device
cmd /c "start /wait BtBattery.exe --check"   # prints each connected device's reading and exits
store\pack.cmd                           # builds store\WirelessBattery.msix; needs the Windows SDK
```

- `test.ps1` loads the built `BtBattery.exe` from the root, not the source: build there first, or it tests old code. It always runs whole; there is no single-test option and no linter.
- Starting a built `BtBattery.exe` without `--check` registers it in the user's Run key to start with Windows. Use `--check` to try out device reading.

## Constraints

- **C# 5 only.** `build.cmd` uses the `csc.exe` of .NET Framework 4.8 that ships with Windows: no `?.`, `$""`, `nameof`, `out var` or expression-bodied members. No project file and no NuGet; a new source file must be added to the `csc` line in `build.cmd`.
- **Device queries only read.** Never add one that changes a device setting.
- **Two names.** Users see "Wireless Battery" (`AppName`). `BtBattery` stays for the exe, mutex, window class, Run value and package identity (`Coffeemou.BtBattery`), which must match Partner Center.
- `PRIVACY.md` lists everything the app reads and saves; keep it true when that changes.

## Architecture

Everything is in `static partial class App`: `Program.cs` holds the code, `Protocols.cs` only the protocol table, `Setup.cs` installing and updating the GitHub version, `Wizard.cs` its setup window.

**Two sources of readings, merged in `Read()`:**

1. Bluetooth devices, from the devnode properties Windows keeps (cfgmgr32). This is cheap and runs on the UI thread. Battery and "connected" can sit on different nodes of one device, joined by `AepIdKey`. Don't replace this with GATT reads: some devices answer those with a frozen level.
2. Devices asked directly over HID, in `ReadDirect()`: standard HID battery usages, then Logitech HID++ 2.0, then the `Protocols` table, then XInput. A Logitech device that the table covers skips HID++. For Bluetooth devices these levels only fill in when Windows has none.

A sleeping device doesn't answer, so the direct readers carry over its entry from the `previous` list. `Raw < 0` means connected with an unknown level: such devices appear in the tooltip only.

**Threads.** Direct reads can block, so they run on a background thread that publishes its result by replacing the volatile `direct` list. The Store licence (`WatchLicence`) and the positions of the Widgets button and the app icons (`WatchWidgets`, slow UI Automation) have their own threads and publish through `licence`, `widgets` and `apps` the same way. Only the UI thread draws; its timers pick up the changes. `Prop()` returns its data in the thread-static `buf`, which the next call overwrites.

**UI.** The levels are a layered child window of the taskbar (`bar`), so Windows shows, hides and stacks the two together. Don't go back to a topmost window over it: Windows raises the taskbar above that when Start opens over a fullscreen game. The hidden top-level `hwnd` owns the timers and gets the broadcasts, which child windows don't; it survives an Explorer restart, which destroys `bar`, and `Hook` makes a new one. Never block the UI thread: it shares its input queue with the taskbar. `bar` repositions on a WinEvent hook; the timers cover what has no event, such as the Widgets button. Redraw only on a real change (`Fingerprint`, `ShouldShow`). Only a bottom taskbar on the primary monitor is supported. It must not cover app icons: `Reposition` measures the room left of the tray, and `Draw` falls back to the small version (icon, bar, number), then to only the lowest devices that fit; without room for one, the window hides. Space can't be reserved: Windows 11 ignores a resized `TrayNotifyWnd`. A full taskbar makes room itself, by shrinking Search, the weather and then the app icons.

**Store and plain builds are the same exe.** `packaged` (package identity at run time) switches the behaviour: startup task instead of Run key, welcome message, licence check. Windows Runtime types may appear only in `QueryLicence()`, so the plain exe never loads them. The trial locks only once a known end date has passed (`Judge`, `TrialEnd`); any unclear licence answer must not lock, so paying users are never shut out.

**Installer and updates (GitHub version).** The exe opens the setup window when its file name contains "Setup" (`SetupCommand`). It installs per user, by default into `%LOCALAPPDATA%\Programs`; the chosen folder is kept in the uninstall entry (`InstallLocation`). Whether the installed copy starts with Windows is chosen there, so only a copy that isn't installed sets the Run key at start. Windows Forms may be used only in `Wizard.cs`, so the running app never loads it. Windows Settings calls it with `--modify` and `--uninstall`. A timer starts a short-lived `--update` process until that day's check got an answer; it follows `releases/latest` to the tag, silently swaps in a newer exe, and swaps back if that one crashes at once. Only the copy in `InstallDir` updates itself, never the Store version or a local build. Released copies rely on the tag format `v1.2.3`, the file name `WirelessBatterySetup.exe`, the exe's title and the repository address: changing one strands them. Don't move to an `.msi`: Windows can't roll back a failed silent per-user update, which leaves the app impossible to update or uninstall.

## Adding a device protocol

Add a line to `Protocols.cs`; its header documents the format. Exact product ids win over `vendor:*`, and matching rows are tried in table order. With a captured reply, also add it to `$captures` in `test.ps1`. A level of 0 is treated as "asleep or unknown" except on the coarse scales (see `Match`).

`test.ps1` calls `Bytes`, `Match`, `Judge`, `TrialEnd`, `TimeLeft` and `VersionOf` and reads `Protocols` by name through reflection, so renaming, overloading or changing the parameters of these breaks it.

The table is adapted from Battery Hub (MIT); keep `THIRD-PARTY.txt`, which `pack.cmd` ships in the package.

## Store release

Raise `Version` in `store/AppxManifest.xml` (the last number must stay 0) and `AssemblyVersion` in `Program.cs` to the same number, then run `store\pack.cmd`. Pushing the new `Version` also publishes a GitHub release, which installed copies then install by themselves within a day. `store/README.md` has the local package test and its checklist. The trial can't be simulated locally; `test.ps1` checks only its rules.

## How to work

- Think first: state assumptions, ask when unclear, push back when a simpler way exists. Minimum code, no speculative features, touch only what the task needs.
- **Bug:** reproduce it first, with `--check` output for a wrong reading or a screenshot of the taskbar for a display problem. Explain the root cause, and fix only after I confirm it's the issue I mean.
- **Design change:** show 3 mockups side by side at actual size, on a light and a dark taskbar. Don't touch `Program.cs` until I pick one.
- **Verify:** never call a fix done after only a build. Device reading → `--check`; protocol table or trial rules → `test.ps1`; taskbar, tooltip or menu → a screenshot of the running app.
- **When done:** a table of each change, how it was verified (screenshot, test, build only), and what I still need to check on a real device or with the Store package.

## Commit / push / release

- Code changes: run `build.cmd`, then `test.ps1`. Changes to `*.md` only need neither.
- Small commits by topic, short one-line messages, **no `Co-Authored-By` or other trailer**. When splitting work into several commits, each one must build.
- Push to `origin/main`, the default branch, and only when I ask. Run the checks before pushing: `.github/workflows/release.yml` repeats them on every push, and publishes a GitHub release with `WirelessBatterySetup.exe` when `Version` in `store/AppxManifest.xml` has none yet.
- A Store release is separate from a push: I upload the package to Partner Center myself.
- Never include other sessions' uncommitted files without asking.
