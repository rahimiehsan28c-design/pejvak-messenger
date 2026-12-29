@echo off
rem Builds the Mac version on this PC: out\mac\Pejvak Messenger (Apple Silicon).tar.gz and (Intel).tar.gz
rem Needs the .NET 10 SDK (uses the copy in %USERPROFILE%\.dotnet-sdk when present).
setlocal
cd /d "%~dp0"
set "DOTNET=dotnet"
if exist "%USERPROFILE%\.dotnet-sdk\dotnet.exe" set "DOTNET=%USERPROFILE%\.dotnet-sdk\dotnet.exe"
"%DOTNET%" --list-sdks 2>nul | findstr /b "10." >nul || (echo The .NET 10 SDK wasn't found. Get it from https://aka.ms/dotnet/download, or run "release.cmd windows" for Windows only. & exit /b 1)
set VERSION=1.10.0
set "PKGDIR=%~dp0..\out\mac"

rem Regenerate the icon if it's missing (needs Windows PowerShell for the SVG renderer).
if not exist "..\assets\AppIcon.icns" powershell -NoProfile -STA -ExecutionPolicy Bypass -File "..\assets\make-icon.ps1" || exit /b 1

for %%R in (osx-arm64 osx-x64) do (
  echo Publishing %%R...
  if exist "publish\%%R" rmdir /s /q "publish\%%R"
  "%DOTNET%" publish PejvakMessenger.csproj -nologo -v q -c Release -r %%R --self-contained true ^
     -p:PublishSingleFile=false -p:DebugType=none -p:UseAppHost=true -o "publish\%%R" || (echo PUBLISH FAILED & exit /b 1)
)

rem "--file" matters: without it, dotnet run would start the messenger project in this folder instead.
"%DOTNET%" run --file tools\Pack.cs -- "publish\osx-arm64" "%PKGDIR%\Pejvak Messenger (Apple Silicon).tar.gz" %VERSION% "..\assets\AppIcon.icns" "Apple Silicon" || exit /b 1
"%DOTNET%" run --file tools\Pack.cs -- "publish\osx-x64" "%PKGDIR%\Pejvak Messenger (Intel).tar.gz" %VERSION% "..\assets\AppIcon.icns" "Intel" || exit /b 1
echo.
echo Done. Apple Silicon = Macs from late 2020 on (M1, M2, M3, M4). Intel = older Macs.
