@echo off
rem Builds the Linux version on this PC into out\linux:
rem   pejvak-messenger_VERSION_amd64.deb and _arm64.deb      for Ubuntu, Debian, Mint and similar
rem   pejvak-messenger-VERSION-x64.tar.gz and -arm64.tar.gz  for any distro, with install.sh
rem Needs the .NET 10 SDK (uses the copy in %USERPROFILE%\.dotnet-sdk when present).
setlocal
cd /d "%~dp0"
set "DOTNET=dotnet"
if exist "%USERPROFILE%\.dotnet-sdk\dotnet.exe" set "DOTNET=%USERPROFILE%\.dotnet-sdk\dotnet.exe"
"%DOTNET%" --list-sdks 2>nul | findstr /b "10." >nul || (echo The .NET 10 SDK wasn't found. Get it from https://aka.ms/dotnet/download, or run "release.cmd windows" for Windows only. & exit /b 1)
set VERSION=1.12.0
rem Not called OUTDIR: MSBuild would take that as its own output folder.
set "PKGDIR=%~dp0..\out\linux"

if not exist "..\assets\linux\pejvak-messenger-512.png" powershell -NoProfile -STA -ExecutionPolicy Bypass -File "..\assets\make-icon.ps1" || exit /b 1

for %%R in (linux-x64 linux-arm64) do (
  echo Publishing %%R...
  if exist "publish\%%R" rmdir /s /q "publish\%%R"
  "%DOTNET%" publish PejvakMessenger.csproj -nologo -v q -c Release -r %%R --self-contained true ^
     -p:PublishSingleFile=false -p:DebugType=none -p:UseAppHost=true -o "publish\%%R" || (echo PUBLISH FAILED & exit /b 1)
)

rem "--file" matters: without it, dotnet run would start the messenger project in this folder instead.
"%DOTNET%" run --file tools\PackLinux.cs -- "publish\linux-x64" "%PKGDIR%" %VERSION% "..\assets\linux" amd64 x64 || exit /b 1
"%DOTNET%" run --file tools\PackLinux.cs -- "publish\linux-arm64" "%PKGDIR%" %VERSION% "..\assets\linux" arm64 arm64 || exit /b 1
echo.
echo Done. Most office PCs need amd64 / x64. arm64 is for ARM machines (e.g. Raspberry Pi 4/5 with a 64-bit OS).
