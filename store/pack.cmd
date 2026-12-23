@echo off
rem Builds BtBattery.exe and packs store\BtBattery.msix for upload to Partner Center.
rem Needs the Windows SDK (for makeappx). The Store signs the package; no certificate needed.
setlocal
call "%~dp0..\build.cmd" || exit /b 1
cd /d "%~dp0"
if exist layout rmdir /s /q layout
mkdir layout\Assets || exit /b 1
copy /y ..\BtBattery.exe layout\ >nul || exit /b 1
copy /y AppxManifest.xml layout\ >nul || exit /b 1
copy /y Assets\*.png layout\Assets\ >nul || exit /b 1
set "MAKEAPPX="
for /d %%k in ("%ProgramFiles(x86)%\Windows Kits\10\bin\10.*") do if exist "%%k\x64\makeappx.exe" set "MAKEAPPX=%%k\x64\makeappx.exe"
if not defined MAKEAPPX echo The layout folder is ready, but makeappx was not found: install the Windows SDK. & exit /b 1
"%MAKEAPPX%" pack /o /d layout /p BtBattery.msix
