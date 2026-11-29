@echo off
setlocal
set "EXE=%~dp0src\TiaPortalSourceBridge\bin\Release\net48\TiaPortalSourceBridge.exe"
if not exist "%EXE%" set "EXE=%~dp0online-bin\TiaPortalSourceBridge.exe"
if not exist "%EXE%" if exist "%~dp0build-online.ps1" powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0build-online.ps1"
if not exist "%EXE%" (
  echo TiaPortalSourceBridge.exe missing. Extract the entire ZIP first.
  pause
  exit /b 1
)
"%EXE%" online-host --config "%~dp0mcp-config.json"
set "code=%errorlevel%"
pause
exit /b %code%
