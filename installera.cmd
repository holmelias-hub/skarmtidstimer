@echo off
rem Startar installera.ps1 utan att andra datorns skriptinstallningar.
cd /d "%~dp0"
set "SKT_DIR=%~dp0."
net session >nul 2>&1
if errorlevel 1 (
  echo.
  echo Hogerklicka pa installera.cmd och valj "Kor som administrator".
  echo.
  pause
  exit /b 1
)
powershell.exe -NoProfile -ExecutionPolicy Bypass -Command "Get-ChildItem -LiteralPath $env:SKT_DIR -Recurse | Unblock-File; & (Join-Path $env:SKT_DIR installera.ps1)"
echo.
pause
