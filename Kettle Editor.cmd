@echo off
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0engine\launch\launch.ps1" Editor
if errorlevel 1 pause
