@echo off
rem Builds DevHub.exe into artifacts\app and opens it once to prove that it works.
cd /d "%~dp0"
where dotnet >nul 2>nul
if errorlevel 1 (
  echo Microsoft's free .NET 10 SDK is missing. Get it here, then run this file again:
  echo https://dotnet.microsoft.com/download/dotnet/10.0
  exit /b 1
)
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\build.ps1
exit /b %errorlevel%
