@echo off
rem Build the IIS deployment package (runs publish-iis.ps1, bypassing the PowerShell execution policy)
rem
rem   publish-iis.bat                          -> package only: publish\VisionGate-iis.zip
rem   publish-iis.bat D:\Sites\VisionGate      -> also deploy to that IIS site folder
rem   publish-iis.bat D:\Sites\VisionGate MySite  -> deploy, with a custom IIS site name
rem
rem Deploying needs "Run as administrator" (it writes to the site folder).
cd /d "%~dp0"

if "%~1"=="" (
  powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0publish-iis.ps1"
) else if "%~2"=="" (
  powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0publish-iis.ps1" -Deploy "%~1"
) else (
  powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0publish-iis.ps1" -Deploy "%~1" -SiteName "%~2"
)

if errorlevel 1 (
  echo.
  echo Failed. See the messages above.
  pause
  exit /b 1
)
echo.
if "%~1"=="" (
  echo Done. Package: "%~dp0publish\VisionGate-iis.zip"
) else (
  echo Done. Deployed to "%~1"
)
pause
