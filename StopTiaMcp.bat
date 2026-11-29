@echo off
setlocal
cd /d "%~dp0"
set "EXE=%~dp0src\TiaPortalSourceBridge\bin\Release\net48\TiaPortalSourceBridge.exe"
if not exist "%EXE%" (
  echo TiaPortalSourceBridge.exe missing. Extract the entire ZIP first.
  pause
  exit /b 1
)
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\LocalMcpHost.ps1" -Mode Stop -ToolRoot "%~dp0." -Executable "%EXE%"
set "code=%errorlevel%"
pause
exit /b %code%
