#Requires -Version 5.1
<#
.SYNOPSIS
    Removes Codex First Person View. Double-click Uninstall.cmd instead of running this
    directly.

.DESCRIPTION
    Removes the plugin from both places it can be installed - the per-user folder and the
    all-users one - and reports which it found.

    Settings and key bindings are KEPT by default. They live outside the plugin folder, they
    are tiny, and somebody uninstalling to fix a problem usually reinstalls straight after;
    losing their walk speed and their remapped keys in the process would be a poor reward.
    Pass -RemoveSettings to clear them out as well.

.PARAMETER RemoveSettings
    Also delete %APPDATA%\Codex\FirstPersonView, which holds the settings and key bindings.

.PARAMETER Quiet
    Do not pause at the end.
#>
[CmdletBinding()]
param(
    [switch]$RemoveSettings,
    [switch]$Quiet
)

$ErrorActionPreference = "Stop"
$bundleName = "Codex.FirstPersonView.bundle"

Write-Host ""
Write-Host "  ==================================================" -ForegroundColor Cyan
Write-Host "   Codex First Person View - uninstaller" -ForegroundColor Cyan
Write-Host "  ==================================================" -ForegroundColor Cyan
Write-Host ""

$running = @(Get-Process -Name "Roamer" -ErrorAction SilentlyContinue)
if ($running.Count -gt 0) {
    Write-Host "  Navisworks is open, and it holds the plugin file while it runs." -ForegroundColor Yellow
    Write-Host "  Close Navisworks completely and run this again." -ForegroundColor Yellow
    Write-Host ""
    if (-not $Quiet) { Read-Host "  Press Enter to close" | Out-Null }

    # 3 means "ran, and already explained itself" - see Setup.ps1. PowerShell's own refusal
    # to run the file is 1, and the launcher retries that a different way.
    exit 3
}

$removed = 0

# Both locations, because an install can be either per-user or all-users and somebody
# uninstalling should not have to know which they got. A folder Windows does not report at
# all is skipped rather than crashing the uninstall on a Join-Path binding error.
$roots = @()
foreach ($pair in @(
    @("ApplicationData", "APPDATA"),
    @("CommonApplicationData", "ProgramData"))) {

    $base = [Environment]::GetFolderPath($pair[0])
    if (-not $base) { $base = [Environment]::GetEnvironmentVariable($pair[1]) }
    if ($base) { $roots += (Join-Path $base "Autodesk\ApplicationPlugins") }
}

foreach ($pluginsRoot in $roots) {
    $bundle = Join-Path $pluginsRoot $bundleName
    if (-not (Test-Path -LiteralPath $bundle)) { continue }

    try {
        Remove-Item -LiteralPath $bundle -Recurse -Force
        Write-Host "  Removed $bundle" -ForegroundColor Green
        $removed++
    }
    catch {
        Write-Host "  Could not remove $bundle" -ForegroundColor Red
        Write-Host "  $($_.Exception.Message)" -ForegroundColor Red
        Write-Host "  An all-users install needs administrator rights: right-click" -ForegroundColor Yellow
        Write-Host "  Uninstall.cmd and choose Run as administrator." -ForegroundColor Yellow
    }
}

if ($removed -eq 0) {
    Write-Host "  Nothing to remove - the plugin is not installed for this user." -ForegroundColor Yellow
}

$settingsBase = [Environment]::GetFolderPath("ApplicationData")
if (-not $settingsBase) { $settingsBase = $env:APPDATA }
$settings = if ($settingsBase) { Join-Path $settingsBase "Codex\FirstPersonView" } else { $null }
if ($RemoveSettings -and $settings) {
    if (Test-Path -LiteralPath $settings) {
        Remove-Item -LiteralPath $settings -Recurse -Force
        Write-Host "  Removed the settings and key bindings." -ForegroundColor Green
    }
}
elseif ($settings -and (Test-Path -LiteralPath $settings)) {
    Write-Host ""
    Write-Host "  Your settings and key bindings were kept, in case you reinstall:" -ForegroundColor Yellow
    Write-Host "    $settings"
    Write-Host "  Run Uninstall.ps1 -RemoveSettings to clear them too."
}

Write-Host ""
if (-not $Quiet) { Read-Host "  Press Enter to close" | Out-Null }
