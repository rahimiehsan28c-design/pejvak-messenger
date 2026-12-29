@echo off
rem Prepares a release in out\release: the programs and update.json. Nothing goes on the internet:
rem send it to the office from the app (Settings - Push to everyone). The first run makes the signing key and asks for
rem its password; the app asks for it at every push. Before running it, set the new version number in
rem src\Util.cs, src\App.cs, mac\PejvakMessenger.csproj, mac\package-mac.cmd and mac\package-linux.cmd,
rem and add it to the top of CHANGELOG.fa.md.
rem   release.cmd           Windows, Mac and Linux (needs the .NET 10 SDK, takes a few minutes)
rem   release.cmd windows   Windows only
setlocal
cd /d "%~dp0"
set "REL=out\release"
set FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319
if not exist "%FW%\csc.exe" set FW=%WINDIR%\Microsoft.NET\Framework\v4.0.30319
for /f "tokens=5 delims==; " %%V in ('findstr /c:"const string Version" src\Util.cs') do set VERSION=%%~V
if "%VERSION%"=="" (echo Couldn't find the version in src\Util.cs & exit /b 1)
findstr /c:"%VERSION%.0" src\App.cs >nul || (echo src\App.cs has a different version & exit /b 1)
findstr /c:"<Version>%VERSION%<" mac\PejvakMessenger.csproj >nul || (echo mac\PejvakMessenger.csproj has a different version & exit /b 1)
findstr /c:"VERSION=%VERSION%" mac\package-mac.cmd >nul || (echo mac\package-mac.cmd has a different version & exit /b 1)
findstr /c:"VERSION=%VERSION%" mac\package-linux.cmd >nul || (echo mac\package-linux.cmd has a different version & exit /b 1)

if exist "%REL%" rmdir /s /q "%REL%"
if exist out\release-build rmdir /s /q out\release-build
mkdir "%REL%"
mkdir out\release-build
set MAKE="%FW%\csc.exe" /nologo /target:exe /out:out\release-build\MakeUpdate.exe src\Util.cs src\Net.cs src\Dates.cs src\Updater.cs src\UpdateKey.cs src\SigningKey.cs tools\MakeUpdate.cs
%MAKE% || exit /b 1
out\release-build\MakeUpdate.exe key src\UpdateKey.cs update-key.enc "%USERPROFILE%\Pejvak signing key\update-key.xml" || exit /b 1
call "%~dp0build.cmd" out\release-build || exit /b 1
copy /y out\release-build\PejvakMessenger.exe "%REL%\" >nul
copy /y allow-firewall.cmd "%REL%\" >nul

if /i not "%~1"=="windows" (
  call "%~dp0mac\package-mac.cmd" || exit /b 1
  call "%~dp0mac\package-linux.cmd" || exit /b 1
  copy /y "out\mac\Pejvak Messenger (Apple Silicon).tar.gz" "%REL%\Pejvak-Messenger-%VERSION%-mac-apple-silicon.tar.gz" >nul || exit /b 1
  copy /y "out\mac\Pejvak Messenger (Intel).tar.gz" "%REL%\Pejvak-Messenger-%VERSION%-mac-intel.tar.gz" >nul || exit /b 1
  copy /y "out\linux\pejvak-messenger-%VERSION%-*.tar.gz" "%REL%\" >nul || exit /b 1
  copy /y "out\linux\pejvak-messenger_%VERSION%_*.deb" "%REL%\" >nul || exit /b 1
)

%MAKE% || exit /b 1
out\release-build\MakeUpdate.exe "%REL%" CHANGELOG.fa.md || exit /b 1
move /y "%REL%\notes.md" out\release-notes.md >nul
echo.
echo Ready in %REL%. To give it to everyone on the network (no internet needed):
echo   in Pejvak Messenger, Settings - Push to everyone, and choose %CD%\%REL%\update.json
