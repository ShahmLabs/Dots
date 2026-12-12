@echo off
setlocal
set "app=%~dp0dist\Dots-0.5.14"
if exist "%~dp0Desktop\Dots.Host.exe" set "app=%~dp0"
if not exist "%app%\Desktop\Dots.Host.exe" (
  echo Run Build.ps1 first.
  exit /b 1
)
start "" "%app%\Desktop\Dots.Host.exe" --data "%~dp0Data"
start "" "%app%\Windows\Dots.exe"
