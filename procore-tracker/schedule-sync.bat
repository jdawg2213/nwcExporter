@echo off
rem Makes Windows run sync.bat every hour, even when the dashboard is closed.
rem Runs as you, so it doesn't need admin rights.
schtasks /Create /F /SC HOURLY /TN "Procore Tracker Sync" /TR "\"%~dp0sync.bat\""
if errorlevel 1 (pause & exit /b 1)
echo Scheduled. To stop it: schtasks /Delete /TN "Procore Tracker Sync" /F
pause
