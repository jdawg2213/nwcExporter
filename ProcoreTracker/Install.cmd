@echo off
rem Installs Procore Tracker for the current Windows user. No administrator rights needed.
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Install.ps1"
if errorlevel 1 (
  echo.
  echo Installation did not finish. See the message above.
  pause
)
