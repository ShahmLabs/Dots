<#
.SYNOPSIS
Register Dots for the current user.
.DESCRIPTION
Registers interactive logon and one-minute recovery triggers and starts the applications.
.PARAMETER AppDirectory
Extracted release directory, default script directory.
.EXAMPLE
.\Install-Startup.ps1
.NOTES
Name: Install-Startup.ps1
Component: Dots
Maintainer: HomeLab
Execution: Manual
Trigger: Developer invocation
Dependencies: Windows ScheduledTasks module and published Dots binaries
Permissions: Interactive user with permission to register tasks
Inputs: Desktop and Windows release directories
Outputs: Dots Backend and Dots Client tasks
Logging: Task Scheduler history when enabled
ExitCodes: No explicit codes. Unhandled exceptions fail the invocation.
SideEffects: Replaces both registrations and starts Dots
Recovery: Unregister both tasks and close both applications
#>
param([string]$AppDirectory = $PSScriptRoot)
$ErrorActionPreference = 'Stop'
$hostExe = (Resolve-Path -LiteralPath (Join-Path $AppDirectory 'Desktop\Dots.Host.exe')).Path
$clientExe = (Resolve-Path -LiteralPath (Join-Path $AppDirectory 'Windows\Dots.exe')).Path
$data = Join-Path $PSScriptRoot 'Data'
$user = [Security.Principal.WindowsIdentity]::GetCurrent().Name
$principal = New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel Limited
$logon = New-ScheduledTaskTrigger -AtLogOn -User $user
$watch = New-ScheduledTaskTrigger -Once -At (Get-Date).AddMinutes(1) -RepetitionInterval (New-TimeSpan -Minutes 1)
$settings = New-ScheduledTaskSettingsSet -ExecutionTimeLimit ([TimeSpan]::Zero) -MultipleInstances IgnoreNew -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable
$backend = New-ScheduledTaskAction -Execute $hostExe -Argument ('--data "' + $data + '"') -WorkingDirectory (Split-Path $hostExe)
$client = New-ScheduledTaskAction -Execute $clientExe -Argument '--tray' -WorkingDirectory (Split-Path $clientExe)
Register-ScheduledTask -TaskName 'Dots Backend' -Action $backend -Trigger $logon,$watch -Settings $settings -Principal $principal -Description 'Start Dots at sign-in and recover the backend after exit.' -Force | Out-Null
Register-ScheduledTask -TaskName 'Dots Client' -Action $client -Trigger $logon -Settings $settings -Principal $principal -Description 'Open Dots in the notification area at sign-in.' -Force | Out-Null
Start-ScheduledTask -TaskName 'Dots Backend'
if (!(Get-Process -Name Dots -ErrorAction SilentlyContinue)) { Start-ScheduledTask -TaskName 'Dots Client' }
