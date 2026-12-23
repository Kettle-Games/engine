@echo off
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0engine\launch\launch.ps1" Play
if errorlevel 1 pause
