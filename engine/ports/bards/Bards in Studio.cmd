@echo off
rem Bards on Kettle: converts the Bards Unity project (C:\Projects\bards or KETTLE_BARDS; only read, never changed),
rem builds it for this PC, then starts it. Kettle's engine is found beside this folder (C:\Projects\engine, where
rem Get Kettle puts it) or in KETTLE_ENGINE (its engine folder, the one holding Kettle.slnx).
set "KETTLE_AT=%KETTLE_ENGINE%"
if "%KETTLE_AT%"=="" set "KETTLE_AT=%~dp0..\engine\engine"
if not exist "%KETTLE_AT%\launch\launch.ps1" (
  echo Kettle's engine isn't at %KETTLE_AT%. Clone Kettle-Games/engine beside this folder, or set KETTLE_ENGINE.
  pause
  exit /b 1
)
powershell -NoProfile -ExecutionPolicy Bypass -File "%KETTLE_AT%\launch\launch.ps1" Studio -Port "%~dp0."
if errorlevel 1 pause
