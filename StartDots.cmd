@echo off
rem Name: StartDots.cmd
rem Component: Dots
rem Maintainer: HomeLab
rem Summary: Launch a local Dots release.
rem Description: Prefer the extracted release, otherwise use dist\Dots-0.5.21.
rem Execution: Manual
rem Trigger: Developer invocation
rem Parameters: None
rem Dependencies: Windows cmd and both published binaries
rem Permissions: Interactive user with write access to Data
rem Inputs: Desktop\Dots.Host.exe and Windows\Dots.exe
rem Outputs: Host and client processes
rem Logging: Console
rem ExitCodes: 1 for missing host, otherwise the final start status
rem SideEffects: Starts applications with host state under Data
rem Recovery: Close both processes and use a complete release
rem Example: StartDots.cmd
setlocal
set "app=%~dp0dist\Dots-0.5.21"
if exist "%~dp0Desktop\Dots.Host.exe" set "app=%~dp0"
if not exist "%app%\Desktop\Dots.Host.exe" (
  echo Run Build-Dots.ps1 first.
  exit /b 1
)
start "" "%app%\Desktop\Dots.Host.exe" --data "%~dp0Data"
start "" "%app%\Windows\Dots.exe"
