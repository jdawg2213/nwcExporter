@rem Used by start.bat and sync.bat: finds the Python that setup.bat prepared.
@if exist "%~dp0.venv\Scripts\python.exe" (set "PYEXE=%~dp0.venv\Scripts\python.exe") else if exist "%~dp0.python\python.exe" (set "PYEXE=%~dp0.python\python.exe") else (set "PYEXE=")
