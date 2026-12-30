@echo off
title AetherSave Launcher
set ROOT=%~dp0
if not exist "%ROOT%dist\AetherSave.exe" (
    echo [AetherSave] Building native x64 executable...
    powershell -ExecutionPolicy Bypass -File "%ROOT%build.ps1"
)
start "" "%ROOT%dist\AetherSave.exe"
