@echo off
rem Uruchamia filtr z oknem. Wejście/wyjście wybierasz w oknie (zapamiętuje się w midi-map.json).
start "" "%~dp0midi-filter.exe" --config "%~dp0midi-map.json"
