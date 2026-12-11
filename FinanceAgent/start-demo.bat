@echo off
rem Starts the Finance Agent demo and opens it in your browser.
rem Close this window (or press Ctrl+C) to stop it.
cd /d "%~dp0"
where dotnet >nul 2>nul
if errorlevel 1 (
  echo The .NET 8 SDK isn't installed. Get it from https://dotnet.microsoft.com/download/dotnet/8.0
  pause
  exit /b 1
)
echo Starting Finance Agent. The first start takes a minute while it builds.
start "" cmd /c "timeout /t 20 >nul & start http://localhost:5048"
dotnet run --project src\FinanceAgent.Api --launch-profile FinanceAgent
pause
