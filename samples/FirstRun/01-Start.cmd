@echo off
setlocal DisableDelayedExpansion
cd /d "%~dp0"
if not exist "Runtime\Ecu.Simulator.exe" (
 echo Run this file in the extracted Handbook ZIP.
 pause
 exit /b 1
)
start "" "Runtime\Ecu.Simulator.exe" --virtual-only --table "Runtime\Products\Series\StarterSeries.xlsx" --part CAM-01
if errorlevel 1 pause
