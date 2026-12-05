@echo off
chcp 65001 >nul
rem Wersja awaryjna bez okna: sam filtr w konsoli. Klawisze: b = bypass, q = koniec.
cd /d "%~dp0"
midi-filter.exe --console --config "%~dp0midi-map.json"
echo.
pause
