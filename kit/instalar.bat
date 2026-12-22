@echo off
rem Charlie Murder for PS Vita: builds the vpk from your own Steam copy of the game. See LEEME.md / README.md.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0instalar.ps1" %*
echo.
pause
