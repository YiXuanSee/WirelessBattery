@echo off
rem Builds BtBattery.exe and packs store\WirelessBattery.msix for upload to Partner Center.
rem Needs the Windows SDK (for makeappx). The Store signs the package; no certificate needed.
setlocal
cd /d "%~dp0"
if exist layout rmdir /s /q layout
mkdir layout\Assets || exit /b 1
rem Built straight into the layout, so a running ..\BtBattery.exe is no obstacle.
call ..\build.cmd layout\BtBattery.exe || exit /b 1
copy /y ..\THIRD-PARTY.txt layout\ >nul || exit /b 1
copy /y AppxManifest.xml layout\ >nul || exit /b 1
copy /y Assets\*.png layout\Assets\ >nul || exit /b 1
set "MAKEAPPX="
for /d %%k in ("%ProgramFiles(x86)%\Windows Kits\10\bin\10.*") do if exist "%%k\x64\makeappx.exe" set "MAKEAPPX=%%k\x64\makeappx.exe"
if not defined MAKEAPPX echo The layout folder is ready, but makeappx was not found: install the Windows SDK. & exit /b 1
rem resources.pri lets Windows pick the right icon size.
set "MAKEPRI=%MAKEAPPX:makeappx.exe=makepri.exe%"
"%MAKEPRI%" createconfig /cf priconfig.xml /dq en-us /pv 10.0.0 /o >nul || exit /b 1
rem Without this, makepri splits the 200%% icons off into a file that only app bundles use.
powershell -NoProfile -Command "$x = [xml](Get-Content priconfig.xml); $n = $x.SelectSingleNode('//packaging'); if ($n) { [void]$n.ParentNode.RemoveChild($n) }; $x.Save('%~dp0priconfig.xml')" || exit /b 1
"%MAKEPRI%" new /pr layout /cf priconfig.xml /mn layout\AppxManifest.xml /of layout\resources.pri /o >nul || exit /b 1
del priconfig.xml
"%MAKEAPPX%" pack /o /d layout /p WirelessBattery.msix || exit /b 1
exit /b 0
