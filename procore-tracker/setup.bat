@echo off
rem One-time setup. Uses Python if it's already installed; otherwise downloads a
rem portable copy of Python (a zip, nothing is installed) into this folder.
setlocal
cd /d "%~dp0"
set PYVER=3.12.8
set PYTAG=python312

rem 1. Python already installed on this PC?
set PY=
where py >nul 2>nul && py -3 --version >nul 2>nul && set "PY=py -3"
if not defined PY (python --version >nul 2>nul && set "PY=python")
if defined PY goto :installed

rem 2. Otherwise use (or download) portable Python in the .python folder.
if exist ".python\python.exe" goto :portable_pkgs
echo Python isn't installed, so downloading a portable copy into this folder (about 11 MB)...
powershell -NoProfile -ExecutionPolicy Bypass -Command ^
  "[Net.ServicePointManager]::SecurityProtocol='Tls12';" ^
  "$ProgressPreference='SilentlyContinue';" ^
  "Invoke-WebRequest 'https://www.python.org/ftp/python/%PYVER%/python-%PYVER%-embed-amd64.zip' -OutFile 'python.zip';" ^
  "Expand-Archive 'python.zip' '.python' -Force; Remove-Item 'python.zip';" ^
  "Invoke-WebRequest 'https://bootstrap.pypa.io/get-pip.py' -OutFile '.python\get-pip.py'" || goto :failed
rem Let portable Python load installed packages and find the tracker's code in the folder above it.
> ".python\%PYTAG%._pth" (
  echo %PYTAG%.zip
  echo .
  echo Lib\site-packages
  echo ..
  echo import site
)
".python\python.exe" ".python\get-pip.py" --no-warn-script-location || goto :failed

:portable_pkgs
".python\python.exe" -m pip install --no-warn-script-location -r requirements.txt || goto :failed
goto :config

:installed
if not exist .venv %PY% -m venv .venv || goto :failed
.venv\Scripts\python -m pip install --upgrade pip >nul
.venv\Scripts\python -m pip install -r requirements.txt || goto :failed

:config
if not exist config.json copy config.example.json config.json >nul
echo.
echo Setup finished. Edit config.json if you want to change the export folder,
echo then double-click start.bat.
pause
exit /b 0

:failed
echo.
echo Setup didn't finish. If your network blocks downloads from python.org,
echo ask IT for Python 3, or install "Python 3.12" from the Microsoft Store, then run setup.bat again.
pause
exit /b 1
