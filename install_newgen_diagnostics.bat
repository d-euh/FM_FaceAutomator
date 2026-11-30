@echo off
cd /d "%~dp0"
if exist ".venv\Scripts\python.exe" (
  ".venv\Scripts\python.exe" release_tools.py --install-newgen-diagnostics
) else if exist "FMFaceTools.exe" (
  "FMFaceTools.exe" --install-newgen-diagnostics
) else (
  echo Run setup_windows.bat first.
  pause
  exit /b 1
)
if errorlevel 1 pause
