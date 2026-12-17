@echo off
rem Double-click to run dev.ps1 (bypasses the PowerShell execution policy)
cd /d "%~dp0"
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0dev.ps1"
if errorlevel 1 (
  echo.
  echo Failed. See the messages above.
  pause
  exit /b 1
)
