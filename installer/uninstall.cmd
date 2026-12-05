@echo off
rem Notulist verwijderen. Je vergaderingen in Documenten\Notulist blijven staan.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0install.ps1" -Uninstall %*
echo.
pause
