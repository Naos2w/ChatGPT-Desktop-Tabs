@echo off
if not exist "%~dp0chatgpt-desktop-tabs.exe" (
    echo Missing chatgpt-desktop-tabs.exe. Extract the complete release ZIP first.
    pause
    exit /b 1
)
start "" "%~dp0chatgpt-desktop-tabs.exe" --run
