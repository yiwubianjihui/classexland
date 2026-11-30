@echo off
chcp 65001 >nul
cd /d "%~dp0"
echo Starting tips workbench at http://127.0.0.1:8766/ ...
python server.py
if errorlevel 1 (
  echo.
  echo [ERROR] server exited unexpectedly. Make sure Python 3 is on PATH.
  pause
)
