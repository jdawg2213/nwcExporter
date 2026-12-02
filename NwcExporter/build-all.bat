@echo off
setlocal
rem Builds and installs NWC Exporter for every Revit version below that is installed.
rem Close Revit first: the add-in DLL can't be replaced while Revit is running.

cd /d "%~dp0"
set FAILED=

for %%V in (2022 2023 2024 2025) do (
    if exist "%ProgramW6432%\Autodesk\Revit %%V\RevitAPI.dll" (
        echo.
        echo ===== Revit %%V =====
        dotnet build NwcExporter.csproj -c Release -p:RevitVersion=%%V -nologo -v:minimal
        if errorlevel 1 set FAILED=%FAILED% %%V
    ) else (
        echo Skipping Revit %%V - not installed.
    )
)

echo.
if defined FAILED (
    echo Build FAILED for:%FAILED%
    pause
    exit /b 1
)
echo Done. Start Revit and click "Always Load" when asked about NWC Exporter.
pause
