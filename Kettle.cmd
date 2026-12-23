@echo off
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0engine\launch\launch.ps1" Kettle
if errorlevel 1 pause
