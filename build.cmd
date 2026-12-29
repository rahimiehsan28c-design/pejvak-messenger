@echo off
rem Builds out\PejvakMessenger.exe using the C# compiler that ships with Windows (.NET Framework 4.8).
rem Nothing needs to be installed. Optional: build.cmd <output folder>   (default: out)
setlocal
cd /d "%~dp0"
set OUT=out
if not "%~1"=="" set "OUT=%~1"
set FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319
if not exist "%FW%\csc.exe" set FW=%WINDIR%\Microsoft.NET\Framework\v4.0.30319
set WPF=%FW%\WPF
if not exist "%OUT%" mkdir "%OUT%"

if "%~1"=="" (
  tasklist /fi "imagename eq PejvakMessenger.exe" 2>nul | find /i "PejvakMessenger.exe" >nul
  if not errorlevel 1 (
    echo Pejvak Messenger is running. Quit it first: right-click its icon next to the clock, then Quit.
    exit /b 1
  )
)

"%FW%\csc.exe" /nologo /target:winexe /optimize+ /out:"%OUT%\PejvakMessenger.exe" ^
  /win32icon:assets\app.ico /win32manifest:assets\app.manifest ^
  /r:"%WPF%\PresentationCore.dll" /r:"%WPF%\PresentationFramework.dll" /r:"%WPF%\WindowsBase.dll" ^
  /r:System.Xaml.dll /r:System.Xml.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Security.dll ^
  /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll ^
  /resource:ui\Styles.xaml,Hallway.Styles.xaml ^
  /resource:ui\MainWindow.xaml,Hallway.MainWindow.xaml ^
  /resource:ui\Settings.xaml,Hallway.Settings.xaml ^
  /resource:ui\Group.xaml,Hallway.Group.xaml ^
  /resource:ui\Prompt.xaml,Hallway.Prompt.xaml ^
  /resource:ui\Forward.xaml,Hallway.Forward.xaml ^
  /resource:CHANGELOG.fa.md,Hallway.changelog ^
  /resource:assets\app.ico,Hallway.app.ico ^
  /resource:assets\logo.svg,Hallway.logo.svg ^
  src\*.cs
if errorlevel 1 (echo. & echo BUILD FAILED & exit /b 1)

"%FW%\csc.exe" /nologo /target:exe /optimize+ /out:"%OUT%\EngineTest.exe" /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll ^
  src\Util.cs src\Net.cs src\Models.cs src\Storage.cs src\ChatService.cs src\ScreenShare.cs src\Emoji.cs src\Contacts.cs src\RemoteControl.cs src\Social.cs src\Dates.cs src\Gifs.cs src\LinkCards.cs src\Updater.cs src\UpdateKey.cs src\SigningKey.cs tests\EngineTest.cs
if errorlevel 1 (echo. & echo TEST BUILD FAILED & exit /b 1)

copy /y allow-firewall.cmd "%OUT%\" >nul
echo Built %OUT%\PejvakMessenger.exe
