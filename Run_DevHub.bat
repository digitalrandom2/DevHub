@echo off
rem Opens DevHub. Run Setup_And_Run_DevHub.bat first if it has not been built yet.
cd /d "%~dp0"
if not exist "artifacts\app\DevHub.exe" (
  echo DevHub has not been built yet. Double-click Setup_And_Run_DevHub.bat.
  pause
  exit /b 1
)
start "" "artifacts\app\DevHub.exe"
