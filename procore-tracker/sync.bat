@echo off
rem Syncs once without opening the dashboard. Used by Windows Task Scheduler.
cd /d "%~dp0"
call "%~dp0find-python.bat"
"%PYEXE%" -m procore_tracker sync >> "%~dp0last-sync.log" 2>&1
