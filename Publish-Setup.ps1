#Requires -Version 5.1
<#
.SYNOPSIS
    Builds the plugin and packs a redistributable installer folder and ZIP.

.DESCRIPTION
    This is the developer's step, run once per release. It produces TWO things to hand over:

      dist\Codex-FirstPersonView-<version>-Setup.exe
          One file. They double-click it. Nothing to extract, no script policy to get past,
          no plugin folder that has to be sitting next to it - the exe carries the plugin
          inside itself. This is what to send.

      dist\Codex-FirstPersonView-<version>-Setup.zip
          The same install as a folder of scripts, for the case the exe cannot be sent -
          plenty of mail systems strip .exe attachments outright.

    The ZIP contains:

        dist\Codex-FirstPersonView-<version>-Setup\
            Install.cmd                  <- they double-click this
            Uninstall.cmd
            Check key conflicts.cmd
            READ ME FIRST.txt
            Setup.ps1
            Uninstall.ps1
            Check-KeyConflicts.ps1
            Codex.FirstPersonView.bundle\

    and the same folder zipped beside it.

    NOTHING IN THAT PACKAGE NEEDS THE .NET SDK, Visual Studio, or a source tree. The plugin
    is already compiled; the installer only copies it into place. That is the whole point -
    the person receiving it may have nothing on their machine but Navisworks.

    The version comes from src\PluginSettings.cs, which is the single place a version is
    written by hand. PackageContents.xml is rewritten to match, because those two drifting
    apart is silent: Navisworks reads the XML, the panel shows the constant, and a package
    claiming to be 2.7.0 while shipping 2.9.0 tells the user the wrong thing at exactly the
    moment they are trying to work out which build they have.
#>
[CmdletBinding()]
param(
    [string]$Configuration = "Release",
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

# Get-NavisworksYear, for turning the SeriesMin tags in the built manifest back into
# years when reporting what the package covers.
. (Join-Path $root "NavisworksVersions.ps1")

# --- version -----------------------------------------------------------------------
$versionLine = Select-String -Path (Join-Path $root "src\PluginSettings.cs") -Pattern 'Version = "([^"]+)"' | Select-Object -First 1
if (-not $versionLine) { throw "Could not read the version from src\PluginSettings.cs." }
$version = $versionLine.Matches[0].Groups[1].Value

# BOTH compression assemblies, loaded once, here.
#
# The types are split across two of them and the split is not where you would guess:
#
#   System.IO.Compression.FileSystem   ZipFile, ZipFileExtensions
#   System.IO.Compression              ZipArchive, ZipArchiveMode, CompressionLevel
#
# Loading only FileSystem gets as far as [System.IO.Compression.ZipFile] and then fails with
# "Unable to find type [System.IO.Compression.ZipArchiveMode]" - which reads like a typo
# rather than a missing assembly.
#
# Windows PowerShell 5.1 needs both. PowerShell 7 has them loaded already, which is exactly
# why this was not caught before it reached a real machine: a script tested only in pwsh 7 has
# not been tested for the shell most people run it in. Same lesson as CreateFromDirectory
# writing backslashes on .NET Framework and not on .NET Core.
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

Write-Host ""
Write-Host "Packing Codex First Person View $version" -ForegroundColor Cyan

# --- build -------------------------------------------------------------------------
#
# A HASHTABLE, not an array, and the difference is not cosmetic.
#
# Splatting an ARRAY passes its elements POSITIONALLY - the string "-Configuration" is not
# read as a parameter name, it is read as the first parameter's VALUE. So
# @("-Configuration", "Release") arrived at build.ps1 as Configuration="-Configuration" and
# NavisworksDir="Release", which became -p:NavisworksDir=Release, which made the Navisworks
# HintPath a relative folder that does not exist, which dropped all three references, which
# produced 136 CS0246 errors about the type 'Autodesk' not existing. Not one of which
# mentioned a path.
#
# Hashtable splatting binds by name and cannot do that.
# ----------------------------------------------------------------------------------------
# THE SUITES RUN BEFORE ANYTHING IS PACKAGED.
#
# They used to be something you remembered to run. That held only while somebody was
# running them: changes have gone out to real users on real models more than once in this
# project without a suite ever being run against them, and every time the cost landed on
# the person using the plugin rather than on the person who wrote it.
#
# A failing suite now stops the package being built at all. There is deliberately no switch
# to skip it - a skip would be used exactly when it matters most.
# ----------------------------------------------------------------------------------------
function Invoke-Suite {
    param(
        [Parameter(Mandatory)][string]$Name,
        [Parameter(Mandatory)][scriptblock]$Run)

    Write-Host ""
    Write-Host ("Checking " + $Name + " ...") -ForegroundColor Cyan

    # A native program writing to stderr is NOT a PowerShell error - but this script sets
    # $ErrorActionPreference = "Stop" at the top, and under that, "2>&1" turns every stderr
    # line from a native command into a terminating NativeCommandError.
    #
    # That is exactly what happened the first time this gate ran: dotnet wrote one ordinary
    # line to stderr and the build died with "NativeCommandError" at this line, having run
    # no tests at all. The exit code is the thing that says whether a suite passed, so stderr
    # is collected as plain text and only the code is believed.
    $previous = $ErrorActionPreference
    $ErrorActionPreference = "Continue"
    try {
        $output = & $Run 2>&1
        $code = $LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = $previous
    }

    if ($null -eq $code) {
        throw ($Name + " could not be run at all - is the .NET SDK installed and on PATH?")
    }

    if ($code -ne 0) {
        Write-Host ""
        foreach ($line in @($output | Select-Object -Last 30)) {
            Write-Host ("  " + $line) -ForegroundColor Red
        }

        Write-Host ""
        throw ($Name + " did not pass, so nothing has been packaged. Fix that first.")
    }

    $summary = @($output | Where-Object { $_ -match "PASSED" } | Select-Object -Last 1)
    if ($summary.Count -gt 0) {
        Write-Host ("  " + $summary[0]) -ForegroundColor Green
    }
    else {
        Write-Host "  passed" -ForegroundColor Green
    }
}

Invoke-Suite "the plugin's logic" {
    Push-Location (Join-Path $root "verify")
    try { & dotnet run } finally { Pop-Location }
}

Invoke-Suite "the installer's logic" {
    Push-Location (Join-Path $root "installer\test")
    try { & dotnet run } finally { Pop-Location }
}

Invoke-Suite "the build and packaging scripts" {
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root "verify\Test-Scripts.ps1")
}

$buildArgs = @{ Configuration = $Configuration }
if ($NavisworksDir -ne "") { $buildArgs["NavisworksDir"] = $NavisworksDir }

& (Join-Path $root "build.ps1") @buildArgs
if ($LASTEXITCODE -ne 0) { throw "Build failed." }

$builtBundle = Join-Path $root "dist\$bundleName"
if (-not (Test-Path -LiteralPath $builtBundle)) { throw "No bundle at $builtBundle." }

# --- assemble --------------------------------------------------------------------
$packageName = "Codex-FirstPersonView-$version-Setup"
$packageRoot = Join-Path $root "dist\$packageName"

if (Test-Path -LiteralPath $packageRoot) { Remove-Item -LiteralPath $packageRoot -Recurse -Force }
New-Item -ItemType Directory -Force -Path $packageRoot | Out-Null

Copy-Item -LiteralPath $builtBundle -Destination (Join-Path $packageRoot $bundleName) -Recurse -Force

foreach ($file in @(
    "Install.cmd",
    "Uninstall.cmd",
    "Check key conflicts.cmd",
    "CheckKeys.cmd",
    "Check API compatibility.cmd",
    "CheckApi.cmd",
    "Setup.ps1",
    "Uninstall.ps1",
    "Check-KeyConflicts.ps1",
    "Check-ApiCompatibility.ps1",
    "NavisworksVersions.ps1",
    "api-manifest.txt",

    # Shipped inside the package on purpose. When somebody runs the installer and is told
    # their Navisworks version is not covered, the thing that fixes it is already in the
    # folder they are looking at - they run it and send back what it makes. Without this
    # the answer is "ask us for a different file", which is where a version gets dropped.
    "Collect API assemblies.cmd",
    "CollectApi.cmd",
    "Collect-ApiAssemblies.ps1")) {

    $source = Join-Path $root $file
    if (-not (Test-Path -LiteralPath $source)) { throw "Missing $file - the package would be incomplete." }
    Copy-Item -LiteralPath $source -Destination (Join-Path $packageRoot $file) -Force
}

# --- the note that greets them ------------------------------------------------------
$readme = @"
CODEX FIRST PERSON VIEW $version
WASD navigation and quick section planes for Navisworks


TO INSTALL

  If you were sent  Codex-FirstPersonView-$version-Setup.exe , use that instead of
  this folder: close Navisworks and double-click it. A setup window opens, you
  tick the Navisworks versions you want, and press Install. Nothing to extract.

  From this folder:

  1. Close Navisworks completely.
  2. Double-click  Install.cmd
  3. Follow what it says. It takes a few seconds.

  If you are reading this inside the ZIP file, extract the whole folder first:
  right-click the ZIP, choose "Extract All...", then open the folder that appears.
  Running Install.cmd from inside a ZIP will not work - Windows copies out only the
  one file, and the installer needs the plugin sitting next to it.

  Nothing else needs to be installed. No Visual Studio, no .NET SDK, no admin
  rights - it installs for you alone, into your own Windows profile.


TO USE IT

  1. Open Navisworks and load a model.
  2. View tab -> First Person View, or press Ctrl+Shift+P.
  3. Press W, A, S or D in the model to start walking. Move the mouse to look.
  4. Press Esc to stop.

  Press P while walking for the full list of keys.


WHAT YOU NEED BEFORE INSTALLING

  Nothing. There is no runtime to download, no prerequisite to install first and
  no administrator rights needed.

  The plugin needs two things and both are already on any computer that runs
  Navisworks:

    .NET Framework 4.8   Included in Windows 10 version 1903 and later, and in
                         every version of Windows 11. Navisworks itself is built
                         on it, so if Navisworks runs, this is present.
    Navisworks           2024, 2025 or 2026.

  The installer checks both and prints what it finds, so if anything ever is
  missing you get one clear line saying so - not a plugin that silently never
  appears.


CHOOSING YOUR NAVISWORKS VERSION

  The .exe installer shows a tick list of the versions it can set up:

     [x] 1. Navisworks 2024   (installed on this computer)
     [ ] 2. Navisworks 2025   (not found on this computer)

  The versions actually on your computer are ticked already, so pressing Enter
  does the right thing. Type a number to tick or untick it, A for all.

  The list is shown even when there is only one thing to decide, because it is
  also the way to overrule the installer: if your Navisworks is in a folder it
  did not think to look in, tick that version by hand.


WHICH NAVISWORKS VERSIONS THIS WORKS WITH

  The installer copies one bundle containing a separate build for each supported
  release, and Navisworks picks the one that matches itself. Which releases are
  in this package is printed by the installer as it runs.

  A Navisworks release can only be built on a machine where that release is
  installed - the compiler needs that release's own API assemblies - so a package
  may cover fewer releases than you expect. If yours is not covered, the installer
  says so plainly rather than installing something that cannot load.

  Double-click  Check API compatibility.cmd  to test whether the plugin's API
  requirements are met by the Navisworks releases on this machine. It reads the
  installed assemblies and changes nothing.


IF YOUR VERSION IS NOT COVERED

  You can fix it from this folder, without installing anything:

  1. Double-click  Collect API assemblies.cmd
  2. It copies three Autodesk reference files out of your Navisworks folder onto
     your Desktop and zips them. It installs nothing, changes nothing in
     Navisworks, and needs no admin rights.
  3. Send that ZIP back to whoever sent you this package.

  They drop it into their build and the next installer covers your version. The
  three files are only needed to COMPILE against your release; the build itself
  happens on their machine, not yours.


THE KEYS THAT NAVISWORKS ALSO USES

  Some of the plugin's keys are keys Navisworks has its own use for - W is the
  steering wheel, for instance. While first person is running the plugin takes
  those keys, so you will not notice; the one exception is the very first key
  press, which starts first person and reaches Navisworks as well.

  Double-click  Check key conflicts.cmd  for the full list on this machine.

  To change one: open the panel in Navisworks, press "Keys & conflicts", and
  either reassign a key yourself or press Auto assign and let it choose.


TO REMOVE IT

  Close Navisworks, then double-click  Uninstall.cmd
  Your settings and key bindings are kept in case you reinstall.


WHICH BUILD AM I RUNNING?

  The panel shows a build stamp, and so does the installer when it finishes. If
  those two ever disagree, Navisworks is still running an older copy - close it
  completely and install again.


IF WINDOWS GETS IN THE WAY

  "Windows protected your PC" (a blue SmartScreen box)
      Click "More info", then "Run anyway". It appears because this file was
      downloaded and is not signed by a company Microsoft recognises, not
      because anything is wrong with it.

  "...is not digitally signed. You cannot run this script on the current
  system."
      You ran the .ps1 directly. Double-click Install.cmd instead - it starts
      PowerShell in a way your machine's policy allows.

  Nothing happens, or a black window flashes and vanishes
      You are probably running it from inside the ZIP. Extract the folder
      first, then run Install.cmd from the extracted folder.

  It says it cannot write to the plugins folder
      Something is holding it open - usually Navisworks. Close Navisworks
      completely (check Task Manager for Roamer.exe) and try again.
"@

Set-Content -LiteralPath (Join-Path $packageRoot "READ ME FIRST.txt") -Value $readme -Encoding UTF8

# ORDER MATTERS HERE. The .exe is what people are actually given, and it used to be built
# LAST - behind the archive step, which threw, so a perfectly good installer was never
# produced at all. Whatever is most important is built first; the fallback comes after it.

# --- the single-file installer ---------------------------------------------------
#
# The exe is the answer to every installation problem this project has had, and all of them
# were problems with running a SCRIPT on somebody else's machine rather than with installing:
# an AllSigned execution policy refusing an unsigned .ps1, the mark of the web on a file that
# arrived by email, a Group Policy that ignores -ExecutionPolicy Bypass, and Windows happily
# letting people double-click Install.cmd from INSIDE the zip - which copies out that one file
# and leaves the plugin behind. An executable has none of those. It also cannot be separated
# from the plugin, because the plugin is inside it.
$installerDir = Join-Path $root "installer"
$exeName = "$packageName.exe"
$exePath = Join-Path $root "dist\$exeName"

if (-not (Test-Path -LiteralPath (Join-Path $installerDir "Installer.csproj"))) {
    Write-Host "installer\Installer.csproj is missing - skipping the .exe." -ForegroundColor Yellow
}
else {
    Write-Host ""
    Write-Host "Building the single-file installer..." -ForegroundColor Cyan

    # The payload is the BUNDLE, zipped, with the bundle folder as its root - so the installer
    # writes ...\ApplicationPlugins\Codex.FirstPersonView.bundle\Contents\... by simply
    # rebuilding the paths it finds inside.
    $payload = Join-Path $installerDir "payload.zip"
    if (Test-Path -LiteralPath $payload) { Remove-Item -LiteralPath $payload -Force }

    # Same entry-by-entry writing as the ZIP below, and for the same reason: on .NET
    # Framework, CreateFromDirectory writes backslashes. The installer normalises separators
    # when it reads the payload, so this would work either way - but an archive that is
    # correct only because its one reader is forgiving is a trap set for the next reader.
    $payloadArchive = [System.IO.Compression.ZipFile]::Open($payload, [System.IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($file in (Get-ChildItem -LiteralPath $builtBundle -File -Recurse)) {
            $relative = $file.FullName.Substring($builtBundle.Length).TrimStart('\', '/')
            [void][System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                $payloadArchive, $file.FullName, ($relative -replace '\\', '/'),
                [System.IO.Compression.CompressionLevel]::Optimal)
        }
    }
    finally {
        $payloadArchive.Dispose()
    }

    $installerBin = Join-Path $installerDir "bin\$Configuration\net48"

    $installerOutput = & dotnet build (Join-Path $installerDir "Installer.csproj") -c $Configuration `
        "-p:Version=$version" --nologo 2>&1
    if ($LASTEXITCODE -ne 0) {
        # Show it rather than swallowing it. A build that fails silently behind a one-line
        # summary is the thing that turned a parameter-binding slip into a whole round trip.
        $installerOutput | Where-Object { $_ -match 'error' } | Select-Object -First 15 |
            ForEach-Object { Write-Host ("  " + $_.ToString().Trim()) -ForegroundColor Red }
        throw "The installer executable failed to build."
    }

    $builtExe = Join-Path $installerBin "Codex-FirstPersonView-Setup.exe"
    if (-not (Test-Path -LiteralPath $builtExe)) { throw "The installer built but produced no exe at $builtExe." }

    Copy-Item -LiteralPath $builtExe -Destination $exePath -Force

    # Prove the plugin is actually inside it. An installer that builds but carries nothing
    # would install successfully and deliver an empty bundle - the exact class of silent
    # failure this project keeps having to design against.
    $exeBytes = [System.IO.File]::ReadAllBytes($exePath)
    $exeText = [System.Text.Encoding]::Unicode.GetString($exeBytes)
    $stampInExe = [regex]::Match($exeText, 'build \d+\.\d+\.\d+\s+\d{4}-\d{2}-\d{2}')

    $exeSize = [math]::Round((Get-Item -LiteralPath $exePath).Length / 1KB)
    if ($exeSize -lt 60) {
        throw "The installer is only $exeSize KB - the plugin payload did not get embedded."
    }

    Write-Host ("  $exeName  ($exeSize KB)") -ForegroundColor Green
    if ($stampInExe.Success) {
        Write-Host ("  carries " + $stampInExe.Value) -ForegroundColor Green
    }
}

# --- zip ---------------------------------------------------------------------------
#
# WRITTEN ENTRY BY ENTRY, with the names spelled out. Two shortcuts were tried and both
# produce an archive that is wrong in the same way:
#
#   Compress-Archive                 writes BACKSLASHES as the separator inside the archive.
#   ZipFile::CreateFromDirectory     does too - on .NET FRAMEWORK. It was fixed in .NET Core
#                                    3.0, and Windows PowerShell 5.1 runs on .NET Framework,
#                                    so the fix is not there. This is the trap: the same call
#                                    is conformant in pwsh 7 and not in the shell people
#                                    actually have.
#
# The ZIP specification says forward slashes, and the difference is invisible until the file
# leaves Windows Explorer: 7-Zip, macOS Archive Utility, most webmail previews and every
# Linux tool then see one flat set of files with backslashes in their names instead of a
# folder tree - so the plugin folder the installer needs beside it simply is not there.
#
# CreateEntryFromFile stores the name it is given, verbatim. So the names are built here.
$zipPath = Join-Path $root "dist\$packageName.zip"
if (Test-Path -LiteralPath $zipPath) { Remove-Item -LiteralPath $zipPath -Force }

$archive = [System.IO.Compression.ZipFile]::Open($zipPath, [System.IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($file in (Get-ChildItem -LiteralPath $packageRoot -File -Recurse)) {
        $relative = $file.FullName.Substring($packageRoot.Length).TrimStart('\', '/')
        $entryName = $packageName + "/" + ($relative -replace '\\', '/')
        [void][System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
            $archive, $file.FullName, $entryName, [System.IO.Compression.CompressionLevel]::Optimal)
    }
}
finally {
    $archive.Dispose()
}

# Prove it before it is handed to anyone: read the archive back and check every entry uses
# forward slashes and the tree starts where the instructions say it does. This check has
# already earned its place once, by catching CreateFromDirectory doing the very thing it was
# brought in to avoid.
$zipUsable = $true
$verify = [System.IO.Compression.ZipFile]::OpenRead($zipPath)
try {
    $entries = @($verify.Entries | ForEach-Object { $_.FullName })
    $wrongSeparator = @($entries | Where-Object { $_.Contains("\") })
    if ($wrongSeparator.Count -gt 0) {
        # Not a throw. A bad archive must never be handed out, but it must not withhold the
        # installer either - the exe above is already built and is the thing people use.
        Write-Host ("The archive has " + $wrongSeparator.Count + " entries with backslash separators, so it") -ForegroundColor Red
        Write-Host "would not unpack correctly for anyone using a different unzipper. It has been" -ForegroundColor Red
        Write-Host "deleted rather than handed out. The .exe above is unaffected." -ForegroundColor Red
        $zipUsable = $false
    }

    if (-not ($entries -contains "$packageName/Install.cmd")) {
        Write-Host "The archive does not contain $packageName/Install.cmd where the instructions say." -ForegroundColor Red
        Write-Host "It has been deleted rather than handed out. The .exe above is unaffected." -ForegroundColor Red
        $zipUsable = $false
    }

    if ($zipUsable) {
        Write-Host ("Archive verified: " + $entries.Count + " entries, forward slashes throughout.") -ForegroundColor Green
    }
}
finally {
    $verify.Dispose()
}

if (-not $zipUsable) {
    Remove-Item -LiteralPath $zipPath -Force -ErrorAction SilentlyContinue
    $zipPath = $null
}

$zipSize = if ($zipPath) { [math]::Round((Get-Item -LiteralPath $zipPath).Length / 1KB) } else { 0 }

# WHICH RELEASES THIS PACKAGE ACTUALLY COVERS, said last and said plainly.
#
# This is the one thing that can be wrong about a package that otherwise builds, zips and
# installs perfectly: it is handed to somebody on Navisworks 2026, the installer runs, and
# their version simply is not in it. The installer does say so - but by then it has been
# emailed, and the person who sent it believed it covered everything.
$covered = @()
$bundleXml = Join-Path $builtBundle "PackageContents.xml"
if (Test-Path -LiteralPath $bundleXml) {
    try {
        $doc = [xml](Get-Content -LiteralPath $bundleXml -Raw)
        foreach ($block in @($doc.ApplicationPackage.Components)) {
            $tag = $block.RuntimeRequirements.SeriesMin
            if ($tag -match '^Nw(\d+)$') { $covered += (Get-NavisworksYear -Series ([int]$Matches[1])) }
        }
    }
    catch {
        # An unreadable manifest is reported by the checks above; do not fail the summary.
    }
}

$covered = @($covered | Sort-Object -Unique)
$notCovered = @(2024, 2025, 2026) | Where-Object { $covered -notcontains $_ }

Write-Host ""
if ($covered.Count -gt 0) {
    Write-Host ("This package covers Navisworks: " + ($covered -join ", ")) -ForegroundColor Green
}
else {
    Write-Host "This package covers NO Navisworks release - the bundle is empty." -ForegroundColor Red
}

if ($notCovered.Count -gt 0) {
    Write-Host ("NOT covered: " + ($notCovered -join ", ")) -ForegroundColor Yellow
    Write-Host "  Anyone on those versions will be told so by the installer and get nothing." -ForegroundColor Yellow
    Write-Host "  To add one, ask somebody who has it to run 'Collect API assemblies.cmd'," -ForegroundColor Yellow
    Write-Host ("  put the folder they send back under  " + (Join-Path $root "refs") + "  and run") -ForegroundColor Yellow
    Write-Host "  Publish.cmd again." -ForegroundColor Yellow
}

Write-Host ""
Write-Host "Ready to send:" -ForegroundColor Green
if (Test-Path -LiteralPath $exePath) {
    Write-Host "  $exePath" -ForegroundColor Green
    Write-Host "     One file. They double-click it. Nothing to extract."
}

if ($zipPath) {
    Write-Host "  $zipPath  ($zipSize KB)"
    Write-Host "     The same thing as scripts, for when a mail system strips .exe files."
}
else {
    Write-Host "  (the script ZIP was not produced - see the message above)" -ForegroundColor Yellow
}
Write-Host ""
