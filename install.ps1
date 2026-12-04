#Requires -Version 5.1
<#
.SYNOPSIS
    Builds and installs the add-in. Kept as the name that was in every earlier instruction;
    the work now happens in Setup.ps1.

.DESCRIPTION
    There used to be two installers, and two installers is one too many: they drifted, and
    only one of them knew to read the DLL back afterwards to prove which build had landed.
    This forwards to Setup.ps1, which is also what Install.cmd runs, so a developer and a
    colleague who was sent the ZIP are exercising the same code path.

    Setup.ps1 builds automatically when it finds sources next to it, which is what this
    script always did.

.PARAMETER SkipBuild
    Install the bundle already in dist\ rather than rebuilding it.

.EXAMPLE
    .\install.ps1

.EXAMPLE
    .\install.ps1 -NavisworksDir "C:\Program Files\Autodesk\Navisworks Manage 2026"
#>
[CmdletBinding()]
param(
    [string]$Configuration = "Release",
    [string]$NavisworksDir = "",
    [switch]$SkipBuild,
    [switch]$AllUsers,
    [switch]$Quiet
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

$forwarded = @{}
if ($NavisworksDir -ne "") { $forwarded["NavisworksDir"] = $NavisworksDir }
if ($SkipBuild) { $forwarded["SkipBuild"] = $true }
if ($AllUsers) { $forwarded["AllUsers"] = $true }
if ($Quiet) { $forwarded["Quiet"] = $true }

& (Join-Path $root "Setup.ps1") @forwarded
exit $LASTEXITCODE
