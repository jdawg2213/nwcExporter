@echo off
rem One-time setup: creates a private Python environment and installs what the tracker needs.
cd /d "%~dp0"
where py >nul 2>nul && (set PY=py -3) || (set PY=python)
%PY% --version >nul 2>nul || (
  echo Python 3 is not installed. Install it from https://www.python.org/downloads/ ^(tick "Add python.exe to PATH"^), then run setup.bat again.
  pause & exit /b 1
)
if not exist .venv %PY% -m venv .venv || (pause & exit /b 1)
.venv\Scripts\python -m pip install --upgrade pip >nul
.venv\Scripts\python -m pip install -r requirements.txt || (pause & exit /b 1)
if not exist config.json copy config.example.json config.json >nul
echo.
echo Setup finished. Edit config.json if you want to change the export folder or add API keys,
echo then double-click start.bat.
pause
