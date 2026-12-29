@echo off
rem Builds DevHub from this folder, then opens it. It installs nothing.
cd /d "%~dp0"
call compile.bat
if errorlevel 1 (
  echo.
  echo DevHub was not built. Read the message above.
  pause
  exit /b 1
)
call Run_DevHub.bat
