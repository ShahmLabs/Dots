<#
.SYNOPSIS
Build and sign a Dots release.
.DESCRIPTION
Runs checks, publishes Windows binaries, verifies the Android package and stages signed updates.
.PARAMETER Gradle
Gradle executable, default gradle on PATH.
.EXAMPLE
.\Build-Dots.ps1
.NOTES
Name: Build-Dots.ps1
Component: Dots
Maintainer: HomeLab
Execution: Manual
Trigger: Developer invocation
Dependencies: PowerShell 7, Git, .NET 8, JDK 21, Android SDK 35 and Gradle
Permissions: Publisher with access to Dots.Update.RSA3072
Inputs: Working tree, HEAD, Android version and signing keys
Outputs: Versioned dist directory, ZIP and Data\updates
Logging: Console and release checks.txt
ExitCodes: No explicit codes. Unhandled exceptions fail the invocation.
SideEffects: Replaces local release and update artifacts
Recovery: Restore prior updates and rerun from the intended commit
#>
param([string]$Gradle='gradle')
$ErrorActionPreference='Stop'
Set-Location $PSScriptRoot
$version = (Select-String -Path Android/app/build.gradle -Pattern "versionName '([^']+)'").Matches.Groups[1].Value
$release = Join-Path $PSScriptRoot "dist\Dots-$version"
New-Item -ItemType Directory -Force $release | Out-Null
dotnet run --project Checks -c Release | Tee-Object -FilePath "$release\checks.txt"
if ($LASTEXITCODE) { throw 'Checks failed' }
foreach ($project in 'Host','Client') {
    $folder = if ($project -eq 'Host') {'Desktop'} else {'Windows'}
    $buildVersion = if ($project -eq 'Client') { ([xml](Get-Content Client/Client.csproj -Raw)).Project.PropertyGroup.Version } else { $version }
    dotnet publish $project "-p:Version=$buildVersion" -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -o "$release\$folder"
    if ($LASTEXITCODE) { throw "$project publish failed" }
}
& $Gradle -p Android --max-workers=2 assembleDebug
if ($LASTEXITCODE) { throw 'Android build failed' }
Copy-Item Android\app\build\outputs\apk\debug\app-debug.apk "$release\Dots.apk"
& "$env:ANDROID_HOME\build-tools\35.0.0\apksigner.bat" verify "$release\Dots.apk"
if ($LASTEXITCODE) { throw 'APK signature verification failed' }
Copy-Item 'StartDots.cmd',README.md,settings.example.json,Export-WindhawkPreview.ps1,Connect-Discord.ps1,Install-Startup.ps1 $release
git archive --format=zip "--output=$release\source.zip" HEAD
if ($LASTEXITCODE) { throw 'Could not package source' }
$paths = @('Desktop\Dots.Host.exe','Windows\Dots.exe','Dots.apk','StartDots.cmd','README.md','checks.txt','settings.example.json','Export-WindhawkPreview.ps1','Connect-Discord.ps1','Install-Startup.ps1','source.zip')
$paths | ForEach-Object { "$((Get-FileHash -LiteralPath (Join-Path $release $_)).Hash)  $_" } | Set-Content "$release\SHA256SUMS.txt"
$archive="$release.zip"
$zip=[IO.Compression.ZipFile]::Open($archive+'.tmp',[IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($file in ($paths+'SHA256SUMS.txt')) {
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,(Join-Path $release $file),$file.Replace('\','/')) | Out-Null
    }
} finally { $zip.Dispose() }
Move-Item -LiteralPath ($archive+'.tmp') -Destination $archive -Force
$metadata = Get-Content Android/app/build/outputs/apk/debug/output-metadata.json -Raw | ConvertFrom-Json
$code = [int]$metadata.elements[0].versionCode
if ($metadata.applicationId -ne 'local.dots' -or $code -le 0) { throw 'Invalid Dots APK metadata' }
$updates = Join-Path $PSScriptRoot 'Data\updates'
New-Item -ItemType Directory -Force $updates | Out-Null
Copy-Item "$release\Dots.apk" "$updates\$code.tmp"
Move-Item -LiteralPath "$updates\$code.tmp" -Destination "$updates\$code.apk" -Force
$key = [Security.Cryptography.CngKey]::Open('Dots.Update.RSA3072')
$rsa = [Security.Cryptography.RSACng]::new($key)
try {
    $exe = "$release\Windows\Dots.exe"
    $build = [Diagnostics.FileVersionInfo]::GetVersionInfo($exe).FileVersion
    $hash = [Convert]::FromHexString((Get-FileHash $exe).Hash)
    $sig = $rsa.SignHash($hash, 'SHA256', [Security.Cryptography.RSASignaturePadding]::Pss)
    Copy-Item $exe "$updates\$build.tmp"
    Move-Item -LiteralPath "$updates\$build.tmp" -Destination "$updates\$build.exe" -Force
    [IO.File]::WriteAllText("$updates\windows.tmp", (@{Build=$build;Signature=[Convert]::ToBase64String($sig)}|ConvertTo-Json -Compress))
    Move-Item -LiteralPath "$updates\windows.tmp" -Destination "$updates\windows.json" -Force
} finally { $rsa.Dispose(); $key.Dispose() }
Write-Output $archive
