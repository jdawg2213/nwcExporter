@echo off
rem Syncs once without opening the dashboard. Used by Windows Task Scheduler.
cd /d "%~dp0"
.venv\Scripts\python -m procore_tracker sync >> "%~dp0last-sync.log" 2>&1
