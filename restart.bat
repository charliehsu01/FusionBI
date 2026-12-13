@echo off
cd /d "%~dp0"
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0restart.ps1"
if errorlevel 1 (
  echo.
  echo Restart failed. See the messages above.
  pause
  exit /b 1
)
