@echo off
rem Notulist installeren of bijwerken.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0install.ps1" %*
echo.
pause
