@echo off
rem Lets Pejvak Messenger receive messages through Windows Firewall on this PC.
rem Right-click this file and choose "Run as administrator". Keep it next to PejvakMessenger.exe.
net session >nul 2>&1
if errorlevel 1 (
  echo Please right-click this file and choose "Run as administrator".
  pause
  exit /b 1
)
set "EXE=%~dp0PejvakMessenger.exe"
if not exist "%EXE%" (
  echo PejvakMessenger.exe was not found next to this file.
  pause
  exit /b 1
)
rem Remove the rule from before the rename (Hallway), then add the new one.
netsh advfirewall firewall delete rule name="Hallway" >nul 2>&1
netsh advfirewall firewall delete rule name="Pejvak Messenger" >nul 2>&1
netsh advfirewall firewall add rule name="Pejvak Messenger" dir=in action=allow program="%EXE%" enable=yes profile=domain,private
if errorlevel 1 (pause & exit /b 1)
echo.
echo Done. Pejvak Messenger can now receive messages on office (domain/private) networks.
pause
