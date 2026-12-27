<#
.SYNOPSIS
Export a Dynamic Island integration preview.
.DESCRIPTION
Checks source anchors and writes a review copy without installing the mod.
.PARAMETER Source
C++ fork path, default local@dynamic-island-for-windows-fork.wh.cpp in ProgramData\Windhawk\ModsSource.
.EXAMPLE
.\Export-WindhawkPreview.ps1
.NOTES
Name: Export-WindhawkPreview.ps1
Component: Dots
Maintainer: HomeLab
Execution: Manual
Trigger: Developer invocation
Dependencies: PowerShell and the Dynamic Island fork
Permissions: Read fork and write dist
Inputs: Source C++ file
Outputs: dist\island-dots.wh.cpp
Logging: Console
ExitCodes: No explicit codes. Unhandled exceptions fail the invocation.
SideEffects: Overwrites preview only
Recovery: Regenerate from the unchanged fork
#>
# Produce a review copy only.
param([string]$Source = "$env:ProgramData\Windhawk\ModsSource\local@dynamic-island-for-windows-fork.wh.cpp")
$ErrorActionPreference = 'Stop'
$cpp = Get-Content -LiteralPath $Source -Raw
$title = 'const wchar_t* title = L"Homelab";'
$click = 'case WM_LBUTTONDBLCLK: {'
foreach ($anchor in $title,$click) {
    if ([regex]::Matches($cpp,[regex]::Escape($anchor)).Count -ne 1) {
        throw "Missing or ambiguous mod anchor $anchor"
    }
}
$cpp = $cpp.Replace($title, @"
static const wchar_t* labels[] = {
                L"Homelab", L"Homelab    /    Dot ready", L"Homelab    /    Dot working",
                L"Homelab    /    Dot needs approval", L"Homelab    /    Dot paused", L"Homelab    /    Dot offline"
            };
            static HWND dots = nullptr;
            static ULONGLONG nextLookup = 0;
            if (GetTickCount64() >= nextLookup) {
                dots = FindWindowW(nullptr, L"Dots");
                nextLookup = GetTickCount64() + 2000;
            }
            const auto dotStatus = dots ? reinterpret_cast<UINT_PTR>(GetPropW(dots, L"Dots.Status.v1")) : 0;
            const wchar_t* title = labels[dotStatus <= 5 ? dotStatus : 0];
"@)
$cpp = $cpp.Replace($click, @"
case WM_LBUTTONDBLCLK: {
            if (GetKeyState(VK_SHIFT) & 0x8000) {
                HWND dots = FindWindowW(nullptr, L"Dots");
                if (dots && GetPropW(dots, L"Dots.Status.v1")) {
                    PostMessageW(dots, RegisterWindowMessageW(L"Dots.Show.v1"), 0, 0);
                    return 0;
                }
            }
"@)
$target = Join-Path $PSScriptRoot 'dist\island-dots.wh.cpp'
New-Item -ItemType Directory -Force (Split-Path $target) | Out-Null
[IO.File]::WriteAllText($target,$cpp)
Write-Output $target
