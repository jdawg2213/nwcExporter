@echo off
rem Starts the dashboard and opens it in your browser. Keep this window open while you use it.
cd /d "%~dp0"
if not exist .venv\Scripts\python.exe (echo Run setup.bat first. & pause & exit /b 1)
.venv\Scripts\python -m procore_tracker serve
pause
