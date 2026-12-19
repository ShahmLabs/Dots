<#
.SYNOPSIS
Configure the local Discord integration.
.DESCRIPTION
Prompts for a bot token and protects it for the current Windows account.
.PARAMETER Channel
Required numeric channel ID.
.PARAMETER Server
Required numeric server ID.
.PARAMETER Owner
Required numeric owner ID.
.PARAMETER DataDirectory
Output directory, default Data beside this script.
.EXAMPLE
.\Connect-Discord.ps1 -Channel $channelId -Server $serverId -Owner $ownerId
.NOTES
Name: Connect-Discord.ps1
Component: Dots
Maintainer: HomeLab
Execution: Manual
Trigger: Developer invocation
Dependencies: .NET ProtectedData on Windows
Permissions: Host account with write access to DataDirectory
Inputs: Channel, server, owner and interactive token
Outputs: DataDirectory\discord.key
Logging: PowerShell errors only
ExitCodes: No explicit codes. Unhandled exceptions fail the invocation.
SideEffects: Replaces saved Discord configuration
Recovery: Restore the previous key under the same account or configure again
#>
param([Parameter(Mandatory)][ValidatePattern('^\d{17,20}$')][string]$Channel,
      [Parameter(Mandatory)][ValidatePattern('^\d{17,20}$')][string]$Server,
      [Parameter(Mandatory)][ValidatePattern('^\d{17,20}$')][string]$Owner,
      [string]$DataDirectory = "$PSScriptRoot\Data")
$ErrorActionPreference = 'Stop'
$secret = Read-Host 'Discord bot token' -AsSecureString
if (!$secret.Length) { throw 'Missing bot token' }
$bytes = [Text.Encoding]::UTF8.GetBytes([Net.NetworkCredential]::new('', $secret).Password)
try {
    $protected = [Security.Cryptography.ProtectedData]::Protect($bytes, $null, 'CurrentUser')
    New-Item -ItemType Directory -Force -Path $DataDirectory | Out-Null
    [IO.File]::WriteAllLines((Join-Path $DataDirectory 'discord.key'), [string[]]@($Channel, [Convert]::ToBase64String($protected), $Server, $Owner))
} finally {
    [Array]::Clear($bytes, 0, $bytes.Length)
    $secret.Dispose()
}
