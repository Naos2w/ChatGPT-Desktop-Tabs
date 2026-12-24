@echo off
cd /d "%~dp0"
if not exist "bin\rail-v0.5.6\ChatGPT.Workspace.Native.exe" (
  dotnet build -c Release -o bin\rail-v0.5.6
  if errorlevel 1 (
    pause
    exit /b 1
  )
)
start "" "%~dp0bin\rail-v0.5.6\ChatGPT.Workspace.Native.exe"
