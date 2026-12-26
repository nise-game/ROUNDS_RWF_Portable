@echo off
setlocal
set "PACK=%~dp0"
cd /d "%TEMP%"
powershell -NoProfile -ExecutionPolicy Bypass -File "%PACK%scripts\rwf.ps1" uninstall & pause & exit /b
