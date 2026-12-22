@echo off
setlocal
title Build Modem Hotspot
cd /d "%~dp0"

set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" goto nocsc

echo Building ModemHotspot.exe ...
"%CSC%" /nologo /target:winexe /optimize+ /platform:x64 /out:ModemHotspot.exe /win32icon:app.ico /win32manifest:app.manifest /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll *.cs
if errorlevel 1 goto failed

echo.
echo Build successful: %~dp0ModemHotspot.exe
echo For speed limits, put WinDivert.dll and WinDivert64.sys (x64 folder of the WinDivert 2.2 zip,
echo https://github.com/basil00/WinDivert/releases) next to ModemHotspot.exe.
pause
exit /b 0

:nocsc
echo ERROR: the 64-bit .NET Framework 4.x compiler (csc.exe) was not found.
pause
exit /b 1

:failed
echo.
echo BUILD FAILED. Please copy the error text above and send it.
pause
exit /b 1
