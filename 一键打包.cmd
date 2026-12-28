@echo off
setlocal
set "PSModulePath=%SystemRoot%\System32\WindowsPowerShell\v1.0\Modules"
set "PYTHONUTF8=1"
set "PYTHONDONTWRITEBYTECODE=1"
cd /d "%~dp0"
set "DEPS=%USERPROFILE%\.cache\codex-runtimes\codex-primary-runtime\dependencies"
if exist "%DEPS%\python\python.exe" set "PATH=%DEPS%\python;%PATH%"
if exist "%DEPS%\node\bin\node.exe" set "PATH=%DEPS%\node\bin;%PATH%"
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\Build-Installer.ps1"
set "BUILD_RC=%ERRORLEVEL%"
if not "%BUILD_RC%"=="0" echo Packaging failed. Check the messages above.
if /i not "%~1"=="--no-pause" pause
exit /b %BUILD_RC%
