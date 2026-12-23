@echo off
rem Uses the C# compiler that ships with Windows (.NET Framework 4.8); nothing to install.
cd /d "%~dp0"
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /unsafe /optimize /win32manifest:app.manifest /out:BtBattery.exe Program.cs Protocols.cs
