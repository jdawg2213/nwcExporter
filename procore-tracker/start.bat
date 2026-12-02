@echo off
rem Starts the dashboard and opens it in your browser. Keep this window open while you use it.
cd /d "%~dp0"
call "%~dp0find-python.bat"
if not defined PYEXE (echo Run setup.bat first. & pause & exit /b 1)
"%PYEXE%" -m procore_tracker serve
pause
