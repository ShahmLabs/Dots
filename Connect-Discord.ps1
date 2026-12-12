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
