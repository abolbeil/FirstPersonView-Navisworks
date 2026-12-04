<#
.SYNOPSIS
    Compiles the plugin once for every installed Navisworks release and packs them into one
    bundle.

.DESCRIPTION
    ONE BUNDLE, SEVERAL BUILDS. Navisworks stamps the API assembly's version into every
    reference in the compiled IL, and ships no binding redirects for its own API, so a DLL
    built against 2024 (21.0.0.0) will not load in 2026 (23.0.0.0). The bundle format exists
    for exactly this: Contents\v21, Contents\v22 and Contents\v23 each hold a separate build,
    and PackageContents.xml tells Navisworks which one belongs to it. See
    NavisworksVersions.ps1 for the full year/assembly/folder/series mapping.

    WHAT THIS MACHINE CAN BUILD. Only the years installed on it - a compiler cannot reference
    assemblies that are not there. Builds for other years, produced on other machines, are
    KEPT rather than deleted (-Fresh removes them), so a bundle can be assembled across
    machines: build 2024 here, hand the bundle to somebody with 2026, run it there, and the
    result covers both.

.PARAMETER NavisworksDir
    Build for this one install only, instead of every installed release.

.PARAMETER Fresh
    Delete the whole bundle first, discarding builds for years this machine cannot rebuild.

.EXAMPLE
    .\build.ps1

.EXAMPLE
    .\build.ps1 -NavisworksDir "C:\Program Files\Autodesk\Navisworks Manage 2026"
#>
param(
    [string]$Configuration = "Release",
    [string]$NavisworksDir = "",
    [switch]$Fresh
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

. (Join-Path $root "NavisworksVersions.ps1")

$userAppData = [Environment]::GetFolderPath("ApplicationData")
$bundleRoot = Join-Path $root "dist\Codex.FirstPersonView.bundle"
$dotnetHome = Join-Path $root ".dotnet-home"
$nugetPackages = Join-Path $root ".nuget\packages"
$nugetConfig = Join-Path $root "NuGet.Config"
$appData = Join-Path $root ".appdata"

New-Item -ItemType Directory -Force -Path $dotnetHome, $nugetPackages, $appData | Out-Null
$env:APPDATA = $appData
$env:DOTNET_CLI_HOME = $dotnetHome
$env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = "1"
$env:NUGET_PACKAGES = $nugetPackages

# Both parameters are validated before anything uses them, because the way they arrive is
# not as safe as it looks: splatting an ARRAY into this script binds POSITIONALLY, so a
# caller passing @("-Configuration", "Release") lands Configuration="-Configuration" and
# NavisworksDir="Release". That exact mistake produced a build with -p:NavisworksDir=Release,
# a HintPath pointing at a folder that does not exist, three dropped references and 136
# CS0246 errors that never mentioned a path. Cheap to check, and it fails in the first line
# of output rather than the hundred and thirty-sixth.
if ($Configuration -ne "Release" -and $Configuration -ne "Debug") {
    throw "Configuration must be Release or Debug, not '$Configuration'. " +
          "A caller splatting an ARRAY of arguments into this script binds them positionally - use a hashtable."
}

# ----------------------------------------------------------------------------------------
# 1. Which releases are we building for?
# ----------------------------------------------------------------------------------------

$version = $null
$versionLine = Select-String -Path (Join-Path $root "src\PluginSettings.cs") -Pattern 'Version = "([^"]+)"' | Select-Object -First 1
if (-not $versionLine) { throw "Could not read the version from src\PluginSettings.cs." }
$version = $versionLine.Matches[0].Groups[1].Value

Write-Host ""
Write-Host "Codex First Person View $version" -ForegroundColor Cyan

if ($NavisworksDir -ne "") {
    if (-not (Test-Path -LiteralPath (Join-Path $NavisworksDir "Autodesk.Navisworks.Api.dll"))) {
        throw "-NavisworksDir was given as '$NavisworksDir' but Autodesk.Navisworks.Api.dll is not there."
    }

    # Which release is this? Ask the ASSEMBLY, not the folder name.
    #
    # This matters for the case that actually comes up: somebody has Navisworks 2026 and you
    # do not, so they copy the three API assemblies out of their install and send them. That
    # folder is called whatever they called it - "nw2026", "from Dave", "New folder (2)" - and
    # requiring a year in the name turns a two-minute favour into a support conversation.
    #
    # Autodesk.Navisworks.Api.dll carries its own version, and the major number IS the series:
    # 21 is 2024, 22 is 2025, 23 is 2026. The folder name is only a fallback for the case where
    # the assembly cannot be read at all.
    $year = 0
    $apiVersion = Get-NavisworksApiVersion -Path $NavisworksDir
    if ($apiVersion) {
        $series = [int]$apiVersion.Split('.')[0]
        if ($series -ge 16 -and $series -le 40) { $year = Get-NavisworksYear -Series $series }
    }

    if ($year -eq 0 -and $NavisworksDir -match '(\d{4})\s*$') { $year = [int]$Matches[1] }

    if ($year -eq 0) {
        throw ("Could not tell which Navisworks release '$NavisworksDir' is." + [Environment]::NewLine +
               "  Autodesk.Navisworks.Api.dll could not be read there, and the folder name does" + [Environment]::NewLine +
               "  not end in a year. Rename the folder to end in the year - 'Navisworks 2026' -" + [Environment]::NewLine +
               "  or point at the real install folder.")
    }

    Write-Host ("Building for Navisworks {0}, from the assemblies in {1}" -f $year, $NavisworksDir) -ForegroundColor Cyan

    $targets = @([pscustomobject]@{
        Year           = $year
        Series         = Get-NavisworksSeries -Year $year
        ContentsFolder = "v" + (Get-NavisworksSeries -Year $year)
        SeriesTag      = "Nw" + (Get-NavisworksSeries -Year $year)
        Product        = "given"
        Path           = $NavisworksDir
    })
}
else {
    $targets = @(Get-NavisworksInstalls)

    # Releases nobody here has installed, built from reference assemblies somebody sent.
    # An installed release always wins for a given year - it is the real thing, and a
    # stale refs folder should never quietly replace it.
    $installedYears = @($targets | ForEach-Object { $_.Year })
    foreach ($reference in (Get-NavisworksApiFolders -Path (Join-Path $root "refs"))) {
        if ($installedYears -contains $reference.Year) { continue }
        $targets += $reference
    }

    $targets = @($targets | Sort-Object -Property Year -Descending)
}

if ($targets.Count -eq 0) {
    throw ("No Navisworks installation was found on this machine." + [Environment]::NewLine +
           "  Looked under Program Files\Autodesk\Navisworks* for Autodesk.Navisworks.Api.dll," + [Environment]::NewLine +
           "  Autodesk.Navisworks.ComApi.dll and Autodesk.Navisworks.Interop.ComApi.dll." + [Environment]::NewLine +
           "  Navisworks Freedom is skipped on purpose: it ships the API but does not load add-ins." + [Environment]::NewLine +
           "  If Navisworks is installed elsewhere, pass the folder:" + [Environment]::NewLine +
           "    .\build.ps1 -NavisworksDir ""D:\Autodesk\Navisworks Manage 2026""")
}

Write-Host ""
Write-Host "Navisworks releases on this machine:" -ForegroundColor Cyan
foreach ($target in $targets) {
    $apiVersion = Get-NavisworksApiVersion -Path $target.Path
    $apiText = if ($apiVersion) { $apiVersion } else { "unreadable" }
    Write-Host ("  {0} {1}  ->  Contents\{2}  (API {3})" -f
        $target.Product, $target.Year, $target.ContentsFolder, $apiText)
    Write-Host ("      " + $target.Path) -ForegroundColor DarkGray

    # The folder says one year and the assembly says another only if something is wrong with
    # the install - but if it ever happens, the assembly is the one that decides whether the
    # add-in loads, so it is worth saying out loud rather than silently trusting the name.
    if ($apiVersion -and ([int]$apiVersion.Split('.')[0]) -ne $target.Series) {
        Write-Host ("      WARNING: folder says {0} (series {1}) but the API assembly is {2}." -f
            $target.Year, $target.Series, $apiVersion) -ForegroundColor Yellow
    }
}

# ----------------------------------------------------------------------------------------
# 2. Build each one.
# ----------------------------------------------------------------------------------------

if ($Fresh -and (Test-Path -LiteralPath $bundleRoot)) {
    Remove-Item -LiteralPath $bundleRoot -Recurse -Force
    Write-Host ""
    Write-Host "Removed the previous bundle (-Fresh)." -ForegroundColor Yellow
}

$iconSource = Join-Path $root "Resources"
$built = @()
$log = New-Object System.Collections.Generic.List[string]
$log.Add("Codex First Person View $version - build log")
$log.Add((Get-Date -Format "yyyy-MM-dd HH:mm:ss"))
$log.Add("dotnet SDK: " + (& dotnet --version))
$log.Add("")

foreach ($target in $targets) {
    Write-Host ""
    Write-Host ("Building for Navisworks {0} ..." -f $target.Year) -ForegroundColor Cyan

    $objDir = Join-Path $root ("obj\" + $target.ContentsFolder)
    $binDir = Join-Path $root ("bin\" + $target.ContentsFolder + "\" + $Configuration)

    # Separate obj and bin per release. Sharing them would let one release's compilation
    # artefacts satisfy the next one's up-to-date check, and ship 2024's DLL as 2026's.
    $common = @(
        (Join-Path $root "FirstPersonNavisworks.csproj"),
        "-c", $Configuration,
        "-p:NavisworksDir=$($target.Path)",
        "-p:BaseIntermediateOutputPath=$objDir\",
        "-p:BaseOutputPath=$binDir\")

    & dotnet restore (Join-Path $root "FirstPersonNavisworks.csproj") --configfile $nugetConfig `
        "-p:BaseIntermediateOutputPath=$objDir\" | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "dotnet restore failed for Navisworks $($target.Year)." }

    $output = & dotnet build @common --no-restore -v:normal 2>&1
    $exit = $LASTEXITCODE

    $log.Add("=== Navisworks $($target.Year) ($($target.Path)) - exit $exit ===")
    $output | ForEach-Object { $log.Add($_.ToString()) }
    $log.Add("")

    if ($exit -ne 0) {
        $output | Where-Object { $_ -match 'error|MSB3245|MSB3243' } | Select-Object -First 20 |
            ForEach-Object { Write-Host ("  " + $_.ToString().Trim()) -ForegroundColor Red }

        $referenceProblems = @($output | Select-String -Pattern "MSB3245|MSB3243|MSB3106|Could not resolve")
        if ($referenceProblems.Count -gt 0) {
            Write-Host ""
            Write-Host "  REFERENCES DID NOT RESOLVE - this is the cause of the CS0246 errors above." -ForegroundColor Red
        }

        throw "Build failed for Navisworks $($target.Year)."
    }

    $dll = Join-Path $binDir "$Configuration\net48\Codex.Navisworks.FirstPerson.dll"
    if (-not (Test-Path -LiteralPath $dll)) {
        $dll = Join-Path $binDir "net48\Codex.Navisworks.FirstPerson.dll"
    }

    if (-not (Test-Path -LiteralPath $dll)) {
        throw "The build for Navisworks $($target.Year) produced no DLL under $binDir."
    }

    $contents = Join-Path $bundleRoot ("Contents\" + $target.ContentsFolder)
    $icons = Join-Path $contents "Resources"
    New-Item -ItemType Directory -Force -Path $icons | Out-Null

    Copy-Item -Force -LiteralPath $dll -Destination $contents

    # Ribbon icons must sit next to the DLL, in EVERY Contents folder: Navisworks resolves
    # AddInPlugin's Icon/LargeIcon paths relative to the assembly's own folder, not the
    # bundle root. Copied from source rather than from bin so a stale obj cache cannot ship
    # old art.
    Copy-Item -Force (Join-Path $iconSource "*.ico") $icons

    $iconCount = @(Get-ChildItem -Path $icons -Filter *.ico).Count
    if ($iconCount -lt 10) {
        throw "Expected 10 ribbon icons in $icons but found $iconCount. Run Resources\make_icons.py."
    }

    Write-Host ("  -> Contents\{0}  ({1} icons)" -f $target.ContentsFolder, $iconCount) -ForegroundColor Green
    $built += $target
}

# ----------------------------------------------------------------------------------------
# 3. PackageContents.xml, describing exactly what is in the bundle.
# ----------------------------------------------------------------------------------------

$package = New-PackageContentsXml -BundleRoot $bundleRoot -Version $version
$present = $package.Releases

Set-Content -LiteralPath (Join-Path $bundleRoot "PackageContents.xml") -Value $package.Xml -Encoding UTF8

# NO copy is kept in the repo. PackageContents.xml is generated output now - it describes
# whichever builds are in the bundle - and a generated file committed to source control is
# precisely what let the version drift to 2.7.0 while the plugin said 2.9.0.

# ----------------------------------------------------------------------------------------
# 4. Say what happened.
# ----------------------------------------------------------------------------------------

$logPath = Join-Path $root "dist\build-log.txt"
try {
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $logPath) | Out-Null
    Set-Content -LiteralPath $logPath -Value $log -Encoding UTF8
}
catch {
    # A log we cannot write is not a reason to fail a build that otherwise worked.
}

Write-Host ""
Write-Host "Bundle: $bundleRoot" -ForegroundColor Green
foreach ($entry in $present) {
    $wasBuiltNow = @($built | Where-Object { $_.ContentsFolder -eq $entry.ContentsFolder }).Count -gt 0
    $note = if ($wasBuiltNow) { "built now" } else { "kept from an earlier build on another machine" }
    Write-Host ("  Navisworks {0}  Contents\{1}  ({2})" -f $entry.Year, $entry.ContentsFolder, $note)
}

$missing = @(2024, 2025, 2026) | Where-Object { $y = $_; -not ($present | Where-Object { $_.Year -eq $y }) }
if ($missing.Count -gt 0) {
    Write-Host ""
    Write-Host ("Not covered: " + ($missing -join ", ")) -ForegroundColor Yellow
    Write-Host "  A build needs that release's own API assemblies - the version is stamped into" -ForegroundColor Yellow
    Write-Host "  the compiled DLL, so a 2024 build will not load in 2026. Two ways to add one," -ForegroundColor Yellow
    Write-Host "  and the bundle keeps whatever is already in it either way:" -ForegroundColor Yellow
    Write-Host ""
    Write-Host "    Someone who HAS that release runs 'Collect API assemblies.cmd' and sends back" -ForegroundColor Yellow
    Write-Host "    the folder it makes. Put it under  refs\  here and build again. No licence," -ForegroundColor Yellow
    Write-Host "    no install, no Navisworks needed on this machine." -ForegroundColor Yellow
    Write-Host ""
    Write-Host "    Or run this build on their machine - the bundle gains that folder." -ForegroundColor Yellow
}

Write-Host ""
Write-Host "Build $version - the panel shows this stamp, so you can confirm what is loaded."
Write-Host "Full build log: $logPath"
Write-Host "Install by copying Codex.FirstPersonView.bundle to:"
Write-Host "  $userAppData\Autodesk\ApplicationPlugins"
