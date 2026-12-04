#Requires -Version 5.1
<#
.SYNOPSIS
    Copies the three Navisworks API assemblies out of each installed release, so a build
    machine that does not have that release can still compile for it.

.DESCRIPTION
    RUN THIS ON A MACHINE THAT HAS THE NAVISWORKS YOU NEED. It touches nothing, installs
    nothing and needs no licence beyond the one already on that machine. It reads three
    files out of the Navisworks program folder and writes them to your Desktop.

    WHY IT IS NEEDED. An add-in is compiled against the API assemblies of the release it
    will run in. Navisworks stamps that assembly's version into every reference in the
    compiled DLL - 21.0.0.0 for 2024, 22.0.0.0 for 2025, 23.0.0.0 for 2026 - and ships no
    binding redirects for its own API, so a DLL built against one will not load in another.
    Covering three releases therefore means three builds, and almost nobody has all three
    installed on one machine.

    Compiling, though, needs only the reference assemblies. Send the folder this produces
    to whoever builds the package, they drop it under refs\ and build - and the result is
    the same binary their machine would have produced.

    WHAT IT COPIES, and nothing else:

        Autodesk.Navisworks.Api.dll
        Autodesk.Navisworks.ComApi.dll
        Autodesk.Navisworks.Interop.ComApi.dll

    These are Autodesk's files. Sending them to a colleague inside your own organisation to
    build an internal tool is the ordinary use; they are not yours to publish, and this
    writes no licence file, no model and no project data.

.PARAMETER Destination
    Where to write the folders. Defaults to the Desktop.

.EXAMPLE
    .\Collect-ApiAssemblies.ps1
#>
[CmdletBinding()]
param(
    [string]$Destination = ""
)

$ErrorActionPreference = "Stop"

# Where this script lives, resolved three ways because it is run three ways: as a file, as
# an in-memory script block from the .cmd launcher when the execution policy refuses files,
# and from whatever folder the user happened to be in.
$root = $PSScriptRoot
if (-not $root -and $MyInvocation.MyCommand.Path) { $root = Split-Path -Parent $MyInvocation.MyCommand.Path }
if (-not $root) { $root = (Get-Location).Path }

. (Join-Path $root "NavisworksVersions.ps1")

if ($Destination -eq "") {
    $Destination = [Environment]::GetFolderPath("Desktop")
    if (-not $Destination) { $Destination = (Get-Location).Path }
}

$required = @(
    "Autodesk.Navisworks.Api.dll",
    "Autodesk.Navisworks.ComApi.dll",
    "Autodesk.Navisworks.Interop.ComApi.dll")

Write-Host ""
Write-Host "Collecting Navisworks API assemblies" -ForegroundColor Cyan
Write-Host ""

$installs = @(Get-NavisworksInstalls)

if ($installs.Count -eq 0) {
    Write-Host "No Navisworks installation was found on this machine." -ForegroundColor Red
    Write-Host ""
    Write-Host "  Looked under Program Files\Autodesk for a Navisworks Manage or Simulate folder"
    Write-Host "  containing the three API assemblies. Navisworks Freedom is skipped on purpose:"
    Write-Host "  it ships the API but does not load add-ins, so a build against it would produce"
    Write-Host "  a binary nobody can run."
    Write-Host ""
    exit 1
}

$made = @()

foreach ($install in $installs) {
    $apiVersion = Get-NavisworksApiVersion -Path $install.Path
    $folderName = "Navisworks-API-" + $install.Year
    $target = Join-Path $Destination $folderName

    New-Item -ItemType Directory -Force -Path $target | Out-Null

    foreach ($assembly in $required) {
        Copy-Item -Force -LiteralPath (Join-Path $install.Path $assembly) -Destination $target
    }

    # A note beside the files, because this folder will be attached to an email and opened
    # by somebody who did not run this script and has no idea what it is.
    $readme = @(
        "Navisworks $($install.Year) API assemblies",
        "",
        "Copied from: $($install.Path)",
        "API version: $(if ($apiVersion) { $apiVersion } else { 'unreadable' })",
        "Collected:   $(Get-Date -Format 'yyyy-MM-dd HH:mm')",
        "On machine:  $env:COMPUTERNAME",
        "",
        "These are reference assemblies, used to COMPILE the Codex First Person View",
        "plugin for Navisworks $($install.Year). They are not the plugin and they do not",
        "install anything.",
        "",
        "To use them: put this whole folder inside the plugin source folder under",
        "",
        "    <plugin source>\refs\$folderName",
        "",
        "then run 'Publish setup package.cmd'. The build picks it up automatically and the",
        "installer it produces will cover Navisworks $($install.Year).")

    Set-Content -LiteralPath (Join-Path $target "READ ME.txt") -Value $readme -Encoding UTF8

    $size = [math]::Round((@(Get-ChildItem -LiteralPath $target -File | Measure-Object Length -Sum).Sum) / 1MB, 1)
    Write-Host ("  Navisworks {0} ({1})  ->  {2}   {3} MB" -f
        $install.Year, $install.Product, $folderName, $size) -ForegroundColor Green
    Write-Host ("      from " + $install.Path) -ForegroundColor DarkGray

    $made += [pscustomobject]@{ Year = $install.Year; Path = $target }
}

# One ZIP per release rather than one big one: these get emailed, and a colleague asked for
# 2026 should not have to send 2024 as well to somebody who already has it.
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

Write-Host ""

foreach ($entry in $made) {
    $zipPath = $entry.Path + ".zip"
    if (Test-Path -LiteralPath $zipPath) { Remove-Item -LiteralPath $zipPath -Force }

    # Entry by entry, with forward slashes. CreateFromDirectory on .NET Framework writes
    # BACKSLASH separators into the archive, which is not what the ZIP format says and which
    # some unzippers render as one file with slashes in its name rather than a folder.
    $archive = [System.IO.Compression.ZipFile]::Open($zipPath, [System.IO.Compression.ZipArchiveMode]::Create)
    try {
        $prefix = (Split-Path -Leaf $entry.Path) + "/"
        foreach ($file in (Get-ChildItem -LiteralPath $entry.Path -File)) {
            [void][System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                $archive, $file.FullName, ($prefix + $file.Name),
                [System.IO.Compression.CompressionLevel]::Optimal)
        }
    }
    finally {
        $archive.Dispose()
    }

    $zipSize = [math]::Round((Get-Item -LiteralPath $zipPath).Length / 1MB, 1)
    Write-Host ("  Zipped: {0}   {1} MB" -f (Split-Path -Leaf $zipPath), $zipSize) -ForegroundColor Green
}

Write-Host ""
Write-Host "Done. Send the ZIP (or the folder) back to whoever builds the plugin." -ForegroundColor Green
Write-Host "Everything is on:  $Destination"
Write-Host ""
