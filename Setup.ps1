#Requires -Version 5.1
<#
.SYNOPSIS
    Installs Codex First Person View into Navisworks. Double-click Install.cmd instead of
    running this directly.

.DESCRIPTION
    This is the whole installation, written so that somebody who has never opened PowerShell
    can run it: it finds the plugin, refuses to run while Navisworks has the DLL open, backs
    up whatever is already installed, copies the new bundle in, READS THE INSTALLED FILE BACK
    to prove which build actually landed, and finishes with the keyboard conflict report.

    It works from two different shapes of folder, and does not need to be told which:

      * a redistributable folder - Codex.FirstPersonView.bundle sitting next to this script.
        Nothing is compiled, so no .NET SDK is needed. This is what colleagues get.
      * the source tree - builds first via build.ps1, then installs what it built.

    WHY IT READS THE DLL BACK. Navisworks holds the plugin open while it is running, so a
    copy that silently fails leaves the previous assembly in place - and every symptom of
    that looks exactly like a bug in the new code. Hours went into chasing behaviour that
    turned out to be a stale DLL. The build stamp is embedded in the assembly as a UTF-16
    string, so it can be read straight out of the installed file, and this script prints the
    stamp it finds AFTER the copy. If that line does not match the version you expected, the
    install did not land, and you know it before you start using it rather than an hour in.

.PARAMETER AllUsers
    Install to %PROGRAMDATA% for every user on the machine. Needs administrator rights.
    The default is a per-user install, which needs none.

.PARAMETER SkipBuild
    In a source tree, install the bundle already in dist\ instead of rebuilding it. Off by
    default, because installing a stale build over fresh edits is the most expensive mistake
    this project has made.

.PARAMETER Quiet
    Do not prompt and do not pause at the end. For unattended or scripted installs.

.EXAMPLE
    .\Setup.ps1

.EXAMPLE
    .\Setup.ps1 -AllUsers
#>
[CmdletBinding()]
param(
    [switch]$AllUsers,
    [switch]$Quiet,
    [switch]$SkipBuild,
    [switch]$SkipConflictReport,
    [string]$NavisworksDir = ""
)

$ErrorActionPreference = "Stop"
# Where this script lives, resolved three ways because it is run three ways.
#
# $PSScriptRoot is the right answer and is set when the file is run as a file. It is EMPTY
# when the script is run as an in-memory script block, which is exactly what the .cmd
# launchers fall back to on a machine whose execution policy refuses to run script files at
# all (an AllSigned policy pushed by Group Policy ignores -ExecutionPolicy Bypass). The
# launchers cd to their own folder first, so the working directory is the correct last
# resort rather than a guess.
$root = $PSScriptRoot
if (-not $root -and $MyInvocation.MyCommand.Path) { $root = Split-Path -Parent $MyInvocation.MyCommand.Path }
if (-not $root) { $root = (Get-Location).Path }
$bundleName = "Codex.FirstPersonView.bundle"

# ----------------------------------------------------------------------------------------
# Helpers
# ----------------------------------------------------------------------------------------

function Write-Head([string]$text) {
    Write-Host ""
    Write-Host $text -ForegroundColor Cyan
}

function Write-Step([string]$text) { Write-Host "  $text" }
function Write-Good([string]$text) { Write-Host "  $text" -ForegroundColor Green }
function Write-Warn([string]$text) { Write-Host "  $text" -ForegroundColor Yellow }
function Write-Bad([string]$text)  { Write-Host "  $text" -ForegroundColor Red }

<#
    Reports a failure and stops.

    Exit code 3, not 1, and the number carries information: it means "this script ran, and
    it has already told the user what went wrong". PowerShell itself exits 1 when it refuses
    to run the file at all - an AllSigned execution policy, say - and the .cmd launchers use
    the difference to decide whether to retry a different way. A shared exit code would make
    them re-run a genuine failure a second time, printing the same bad news twice.
#>
function Stop-WithError([string]$text) {
    Write-Host ""
    Write-Host "  INSTALL FAILED" -ForegroundColor Red
    Write-Host "  $text" -ForegroundColor Red
    Write-Host ""
    if (-not $Quiet) { Read-Host "  Press Enter to close" | Out-Null }
    exit 3
}

<#
    The build stamp, read out of a compiled assembly.

    .NET stores string literals as UTF-16, so the stamp the plugin shows in its panel is
    sitting in the file as plain text. No reflection, no loading the assembly into this
    process - which matters, because loading it would need the Navisworks assemblies it
    references and would lock the file we are about to overwrite.
#>
function Get-BuildStamp([string]$dllPath) {
    try {
        if (-not (Test-Path -LiteralPath $dllPath)) { return $null }
        $bytes = [System.IO.File]::ReadAllBytes($dllPath)
        $text = [System.Text.Encoding]::Unicode.GetString($bytes)
        $match = [regex]::Match($text, 'build \d+\.\d+\.\d+\s+\d{4}-\d{2}-\d{2}')
        if ($match.Success) { return $match.Value }
    }
    catch {
        # A stamp we cannot read is a warning, never a failed install.
    }

    return $null
}

<#
    A Windows special folder, with the environment variable as a fallback.

    GetFolderPath is the correct API and is what a redirected or roaming profile honours,
    but it returns an EMPTY STRING rather than throwing when it cannot resolve one - and an
    empty string flows straight into Join-Path, which fails with a message about parameter
    binding that says nothing about profiles. Caught here instead, with a sentence that
    names what is actually wrong.
#>
function Get-ProfileFolder([string]$specialFolder, [string]$environmentVariable) {
    $path = [Environment]::GetFolderPath($specialFolder)
    if (-not $path) { $path = [Environment]::GetEnvironmentVariable($environmentVariable) }
    if (-not $path) {
        Stop-WithError "Windows did not report a $environmentVariable folder for this account, so there is nowhere to install to."
    }

    return $path
}

# The release map lives in one file, shared by the build, the installer and the API check.
# Dot-sourced rather than duplicated, because three slightly different copies of "which
# Navisworks is this" is how a bundle ends up describing a release it does not contain.
$versionMap = Join-Path $root "NavisworksVersions.ps1"
$haveVersionMap = Test-Path -LiteralPath $versionMap
if ($haveVersionMap) { . $versionMap }

<#
    Every Navisworks install, as objects when the release map is present and as bare paths
    otherwise. The fallback matters: this script has to keep working if somebody copies it
    out of the package on its own.
#>
function Get-NavisworksInstallPaths {
    if ($haveVersionMap) {
        return @(Get-NavisworksInstalls | ForEach-Object { $_.Path })
    }

    $found = @()
    foreach ($base in @($env:ProgramFiles, ${env:ProgramFiles(x86)})) {
        if (-not $base) { continue }
        $autodesk = Join-Path $base "Autodesk"
        if (-not (Test-Path -LiteralPath $autodesk)) { continue }

        Get-ChildItem -LiteralPath $autodesk -Directory -Filter "Navisworks*" -ErrorAction SilentlyContinue |
            ForEach-Object {
                if (Test-Path -LiteralPath (Join-Path $_.FullName "Roamer.exe")) { $found += $_.FullName }
            }
    }

    return $found
}

function Wait-ForNavisworksToClose {
    while ($true) {
        $running = @(Get-Process -Name "Roamer" -ErrorAction SilentlyContinue)
        if ($running.Count -eq 0) { return }

        Write-Warn "Navisworks is open, and it holds the plugin file while it runs."

        if ($Quiet) {
            Stop-WithError "Close Navisworks and run the installer again."
        }

        Write-Warn "Please close Navisworks completely, then press Enter to continue."
        Read-Host "  (or type S and press Enter to stop)" | Where-Object { $_ -match '^[Ss]' } | ForEach-Object {
            Stop-WithError "Stopped at your request. Nothing was changed."
        }
    }
}

# ----------------------------------------------------------------------------------------
# 0. Unblock. Files that arrived by email or download carry a mark that blocks scripts.
# ----------------------------------------------------------------------------------------

try {
    Get-ChildItem -LiteralPath $root -Filter "*.ps1" -ErrorAction SilentlyContinue |
        Unblock-File -ErrorAction SilentlyContinue
}
catch {
    # Older PowerShell without Unblock-File, or a file we do not own. Not fatal: the .cmd
    # launcher already bypasses the execution policy for this session.
}

Write-Host ""
Write-Host "  ==================================================" -ForegroundColor Cyan
Write-Host "   Codex First Person View - installer" -ForegroundColor Cyan
Write-Host "   WASD navigation and quick sections for Navisworks" -ForegroundColor Cyan
Write-Host "  ==================================================" -ForegroundColor Cyan

# ----------------------------------------------------------------------------------------
# 1. Navisworks must not be running.
# ----------------------------------------------------------------------------------------

Write-Head "1. Checking Navisworks is closed"
Wait-ForNavisworksToClose
Write-Good "Navisworks is not running."

$installs = @(Get-NavisworksInstallPaths)
if ($installs.Count -eq 0) {
    Write-Warn "No Navisworks installation was found under Program Files."
    Write-Warn "Installing anyway - Navisworks may be installed elsewhere on this machine."
}
else {
    foreach ($install in $installs) { Write-Step "Found: $install" }
}

# ----------------------------------------------------------------------------------------
# 2. Find the plugin to install - built from source when sources are here, otherwise the
#    prebuilt bundle sitting beside this script.
# ----------------------------------------------------------------------------------------

Write-Head "2. Locating the plugin"

# Order matters, and the source tree comes FIRST when it is present.
#
# The tempting order - use a prebuilt bundle if there is one, build only as a fallback - is
# a trap in a developer's tree, where dist\ still holds the bundle from the last build. It
# would quietly install yesterday's DLL over today's edits, and the resulting "my fix did
# nothing" is the single most expensive failure this project has had. So: sources present
# means build, unless explicitly told not to.
$project = Join-Path $root "FirstPersonNavisworks.csproj"
$hasSources = Test-Path -LiteralPath $project

$sourceBundle = $null
if (-not $hasSources -or $SkipBuild) {
    foreach ($candidate in @(
        (Join-Path $root $bundleName),
        (Join-Path $root "dist\$bundleName"))) {
        if (Test-Path -LiteralPath $candidate) { $sourceBundle = $candidate; break }
    }
}

if (-not $sourceBundle) {
    if (-not $hasSources) {
        # Much the most likely cause, and invisible if it is not named: Windows lets you
        # browse INSIDE a zip and double-click a file there. Doing that copies only that one
        # file to a temporary folder, so the plugin it needs is nowhere to be seen.
        Stop-WithError ("$bundleName was not found next to this script." + [Environment]::NewLine +
            "  If you opened this straight from the ZIP file: right-click the ZIP, choose" + [Environment]::NewLine +
            "  'Extract All...', open the folder that appears, and run Install.cmd from there.")
    }

    Write-Step "Sources are present - building the plugin so this installs what you just changed."

    if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
        Stop-WithError "Building needs the .NET SDK, which is not installed. Get the prebuilt package instead - it needs nothing."
    }

    # Hashtable, never an array: array splatting binds POSITIONALLY, so a "-Name" string
    # in it becomes the previous parameter's value rather than naming the next one. See
    # the note in Publish-Setup.ps1 for the 136-error build that came out of exactly this.
    $buildArgs = @{}
    if ($NavisworksDir -ne "") { $buildArgs["NavisworksDir"] = $NavisworksDir }

    & (Join-Path $root "build.ps1") @buildArgs
    if ($LASTEXITCODE -ne 0) { Stop-WithError "The build failed. Nothing has been installed." }

    $sourceBundle = Join-Path $root "dist\$bundleName"
    if (-not (Test-Path -LiteralPath $sourceBundle)) {
        Stop-WithError "The build finished but produced no bundle at $sourceBundle."
    }
}

$sourceDll = Join-Path $sourceBundle "Contents\v21\Codex.Navisworks.FirstPerson.dll"
if (-not (Test-Path -LiteralPath $sourceDll)) {
    Stop-WithError "The plugin folder is incomplete - $sourceDll is missing. Re-download the package."
}

$sourceIcons = @(Get-ChildItem -Path (Join-Path $sourceBundle "Contents\v21\Resources") -Filter "*.ico" -ErrorAction SilentlyContinue)
if ($sourceIcons.Count -lt 10) {
    Write-Warn "Only $($sourceIcons.Count) of 10 ribbon icons are present. The buttons will show a default glyph."
}

$incomingStamp = Get-BuildStamp $sourceDll
Write-Good "Ready to install: $sourceBundle"
if ($incomingStamp) { Write-Step "This package is $incomingStamp" }

# WHICH RELEASES THIS BUNDLE COVERS, and - the part that matters - whether the Navisworks on
# THIS machine is one of them. A bundle installs happily whatever it contains; Navisworks
# then simply never loads a plugin for a release the bundle has no build for, and the user
# is left with a plugin that installed "successfully" and does not appear. Saying it here
# turns a silent nothing into one sentence.
$covered = @()
$contentsRoot = Join-Path $sourceBundle "Contents"
foreach ($dir in (Get-ChildItem -LiteralPath $contentsRoot -Directory -ErrorAction SilentlyContinue)) {
    if ($dir.Name -notmatch '^v(\d+)$') { continue }
    if (-not (Test-Path -LiteralPath (Join-Path $dir.FullName "Codex.Navisworks.FirstPerson.dll"))) { continue }
    $covered += [int]$Matches[1]
}

$covered = @($covered | Sort-Object)
if ($covered.Count -gt 0) {
    Write-Step ("Builds for Navisworks: " + (($covered | ForEach-Object { $_ + 2003 }) -join ", "))
}

$uncovered = @()
foreach ($install in $installs) {
    if ($install -notmatch '(\d{4})\s*$') { continue }
    $year = [int]$Matches[1]
    if ($covered -notcontains ($year - 2003)) { $uncovered += $year }
}

if ($uncovered.Count -gt 0) {
    Write-Warn ("This package has NO build for Navisworks " + (($uncovered | Sort-Object -Unique) -join ", ") + ".")
    Write-Warn "It will install, but that release will not show the plugin - there is nothing"
    Write-Warn "in the package for it to load. A release can only be built on a machine where"
    Write-Warn "it is installed; ask for a package built there."
}

# ----------------------------------------------------------------------------------------
# 3. Back up whatever is installed now.
# ----------------------------------------------------------------------------------------

Write-Head "3. Backing up the current version"

if ($AllUsers) {
    $pluginsRoot = Join-Path (Get-ProfileFolder "CommonApplicationData" "ProgramData") "Autodesk\ApplicationPlugins"
}
else {
    $pluginsRoot = Join-Path (Get-ProfileFolder "ApplicationData" "APPDATA") "Autodesk\ApplicationPlugins"
}

$targetBundle = Join-Path $pluginsRoot $bundleName

# Backups go to the user profile, never beside this script: the installer often runs from a
# network share, a read-only folder, or a zip somebody opened in place.
$backupRoot = Join-Path (Get-ProfileFolder "LocalApplicationData" "LOCALAPPDATA") "Codex\FirstPersonView\backups"

if (Test-Path -LiteralPath $targetBundle) {
    $existingStamp = Get-BuildStamp (Join-Path $targetBundle "Contents\v21\Codex.Navisworks.FirstPerson.dll")
    if ($existingStamp) { Write-Step "Currently installed: $existingStamp" }

    $backupPath = Join-Path $backupRoot ($bundleName + "-" + (Get-Date -Format "yyyyMMdd-HHmmss"))
    New-Item -ItemType Directory -Force -Path $backupPath | Out-Null
    Copy-Item -Path (Join-Path $targetBundle "*") -Destination $backupPath -Recurse -Force
    Write-Good "Backed up to $backupPath"
}
else {
    Write-Step "Nothing installed yet - this is a fresh install."
}

# ----------------------------------------------------------------------------------------
# 4. Install.
# ----------------------------------------------------------------------------------------

Write-Head "4. Installing"

try {
    New-Item -ItemType Directory -Force -Path $pluginsRoot | Out-Null

    if (Test-Path -LiteralPath $targetBundle) {
        Remove-Item -LiteralPath $targetBundle -Recurse -Force
    }

    Copy-Item -LiteralPath $sourceBundle -Destination $targetBundle -Recurse -Force
}
catch {
    if ($AllUsers) {
        Stop-WithError "Could not write to $pluginsRoot. An all-users install needs administrator rights - right-click Install.cmd and choose Run as administrator, or install just for yourself by running Install.cmd normally."
    }

    Stop-WithError "Could not write to $pluginsRoot`n  $($_.Exception.Message)"
}

Write-Good "Installed to $targetBundle"

# ----------------------------------------------------------------------------------------
# 5. Prove it. Read the file back rather than trusting the copy.
# ----------------------------------------------------------------------------------------

Write-Head "5. Verifying what actually landed"

$installedDll = Join-Path $targetBundle "Contents\v21\Codex.Navisworks.FirstPerson.dll"
$installedStamp = Get-BuildStamp $installedDll

if (-not (Test-Path -LiteralPath $installedDll)) {
    Stop-WithError "The plugin DLL is not at $installedDll after the copy."
}

if ($installedStamp) {
    Write-Good "Installed build: $installedStamp"
    Write-Step "The panel shows this same line - if it ever disagrees, Navisworks is running an older copy."
}
else {
    Write-Warn "Installed, but the build stamp could not be read from the DLL."
}

if ($incomingStamp -and $installedStamp -and ($incomingStamp -ne $installedStamp)) {
    Stop-WithError "The installed build ($installedStamp) is not the one in this package ($incomingStamp)."
}

# ----------------------------------------------------------------------------------------
# 6. Keyboard conflicts. Part of installing, not an afterthought.
# ----------------------------------------------------------------------------------------

if (-not $SkipConflictReport) {
    $conflictScript = Join-Path $root "Check-KeyConflicts.ps1"
    if (Test-Path -LiteralPath $conflictScript) {
        Write-Head "6. Keyboard conflicts with Navisworks"
        try {
            & $conflictScript
        }
        catch {
            Write-Warn "The conflict report could not run: $($_.Exception.Message)"
        }

        Write-Step "You can run this again at any time - double-click 'Check key conflicts.cmd'."
        Write-Step "To change a key, open the panel in Navisworks and press 'Keys & conflicts',"
        Write-Step "then either reassign one yourself or press Auto assign."
    }
}

# ----------------------------------------------------------------------------------------
# 7. What to do next.
# ----------------------------------------------------------------------------------------

Write-Head "Done. Here is how to start:"
Write-Host ""
Write-Host "   1. Open Navisworks and load a model." -ForegroundColor White
Write-Host "   2. Go to the View tab and open First Person View," -ForegroundColor White
Write-Host "      or press Ctrl+Shift+P." -ForegroundColor White
Write-Host "   3. Press W, A, S or D in the model to start walking." -ForegroundColor White
Write-Host "      Move the mouse to look around." -ForegroundColor White
Write-Host "   4. Press Esc to stop." -ForegroundColor White
Write-Host ""
Write-Host "   Press P while walking for the full list of keys." -ForegroundColor White
Write-Host ""

if (-not $Quiet) {
    Read-Host "  Press Enter to close" | Out-Null
}
