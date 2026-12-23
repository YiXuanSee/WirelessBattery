@echo off
rem Uses the C# compiler that ships with Windows (.NET Framework 4.8); nothing to install.
rem 32-bit where possible: the app then takes about a quarter less memory.
rem Optional argument: another output file.
setlocal
set "OUT=%~f1"
if "%~1"=="" set "OUT=%~dp0BtBattery.exe"
cd /d "%~dp0"
set "NET=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319"
rem The .winmd files describe the Store licence API; they come with Windows too.
set "MD=%WINDIR%\System32\WinMetadata"
"%NET%\csc.exe" /nologo /r:System.Runtime.dll /r:System.Runtime.InteropServices.WindowsRuntime.dll /r:"%MD%\Windows.Services.winmd" /r:"%MD%\Windows.Foundation.winmd" /r:"%MD%\Windows.System.winmd" /target:winexe /platform:anycpu32bitpreferred /unsafe /optimize /win32manifest:app.manifest /win32icon:app.ico /resource:THIRD-PARTY.txt /resource:LICENSE "/out:%OUT%" Program.cs Protocols.cs Setup.cs Wizard.cs
