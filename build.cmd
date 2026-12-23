@echo off
rem Uses the C# compiler that ships with Windows (.NET Framework 4.8); nothing to install.
rem Optional argument: another output file.
setlocal
set "OUT=%~f1"
if "%~1"=="" set "OUT=%~dp0BtBattery.exe"
cd /d "%~dp0"
set "NET=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319"
"%NET%\csc.exe" /nologo /r:"%NET%\WPF\UIAutomationClient.dll" /r:"%NET%\WPF\UIAutomationTypes.dll" /r:"%NET%\WPF\WindowsBase.dll" /target:winexe /unsafe /optimize /win32manifest:app.manifest "/out:%OUT%" Program.cs Protocols.cs
