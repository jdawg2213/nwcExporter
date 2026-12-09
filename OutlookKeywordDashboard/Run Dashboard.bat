@echo off
rem Double-click to scan Outlook and open the keyword dashboard.
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Run-Dashboard.ps1" %*
if errorlevel 1 pause
