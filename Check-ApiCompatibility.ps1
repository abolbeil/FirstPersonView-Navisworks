<#
.SYNOPSIS
    Checks every Navisworks API the plugin uses against the Navisworks releases installed on
    this machine. Double-click "Check API compatibility.cmd" instead of running this directly.

.DESCRIPTION
    THE QUESTION THIS ANSWERS. "Will the plugin work on Navisworks 2025 / 2026?" cannot be
    answered by reading release notes, and it cannot be answered by compiling on a machine
    that does not have those releases. But it CAN be answered in a second on a machine that
    does: the plugin's API requirements are written down in api-manifest.txt - 34 types and
    83 members - and this reads the release's own assemblies and checks every one of them is
    still there.

    A clean report means the plugin's API surface exists in that release. It does not
    promise the behaviour behind the API is unchanged; nothing short of running it can. It
    does rule out the failure that actually kills add-ins across versions, which is a type or
    member that has moved out of the API entirely.

    MATCHED ON SIMPLE TYPE NAME, deliberately. Autodesk move types between namespaces far
    more readily than they remove them, and a namespace move is not a breaking change for
    source that reaches the type through a using directive - it would be a false alarm here.

    HOW THE ASSEMBLIES ARE READ. Reflection, loaded IN PLACE from the install folder, with an
    AssemblyResolve handler that probes that same folder.

    The obvious alternative - copy the three assemblies to a temp folder and load them there
    - was tried and is wrong. Autodesk.Navisworks.Api references other assemblies in its own
    folder, and in a temp folder those cannot be found, so a large fraction of its types fail
    to load and get reported as MISSING when they are present and fine. A checker whose
    false alarms outnumber its findings is worse than no checker.

    GetTypes() is still expected to throw ReflectionTypeLoadException, because some types
    reference native and COM components that only exist inside a running Navisworks. The
    exception carries the types that DID load, and those are used. That is normal here, not
    a failure - which is why a type only counts as missing when nothing anywhere in the three
    assemblies has that name.

    Loading takes a read lock on the files for the life of this process, which ends in a
    second or two. It does not stop Navisworks starting, and nothing is written.
#>
[CmdletBinding()]
param(
    [string]$NavisworksDir = "",
    [switch]$Quiet
)

$ErrorActionPreference = "Stop"

$root = $PSScriptRoot
if (-not $root -and $MyInvocation.MyCommand.Path) { $root = Split-Path -Parent $MyInvocation.MyCommand.Path }
if (-not $root) { $root = (Get-Location).Path }

. (Join-Path $root "NavisworksVersions.ps1")

$manifestPath = Join-Path $root "api-manifest.txt"
if (-not (Test-Path -LiteralPath $manifestPath)) {
    throw "api-manifest.txt is not next to this script. It lists what the plugin needs; without it there is nothing to check."
}

# --- read the manifest ---------------------------------------------------------------
$wantTypes = New-Object System.Collections.Generic.List[string]
$wantMembers = New-Object System.Collections.Generic.List[string]

foreach ($line in Get-Content -LiteralPath $manifestPath) {
    $text = $line.Trim()
    if ($text.Length -eq 0 -or $text.StartsWith("#")) { continue }
    $parts = $text.Split(" ", 2)
    if ($parts.Count -lt 2) { continue }
    if ($parts[0] -eq "T") { $wantTypes.Add($parts[1]) }
    elseif ($parts[0] -eq "M") { $wantMembers.Add($parts[1]) }
}

Write-Host ""
Write-Host "  Codex First Person View - Navisworks API compatibility" -ForegroundColor Cyan
Write-Host ("  {0} types and {1} members required" -f $wantTypes.Count, $wantMembers.Count)

# --- which releases to check ---------------------------------------------------------
if ($NavisworksDir -ne "") {
    $year = 0
    if ($NavisworksDir -match '(\d{4})\s*$') { $year = [int]$Matches[1] }
    $targets = @([pscustomobject]@{
        Year = $year; Series = (Get-NavisworksSeries -Year $year)
        ContentsFolder = "v" + (Get-NavisworksSeries -Year $year)
        SeriesTag = "Nw" + (Get-NavisworksSeries -Year $year)
        Product = "given"; Path = $NavisworksDir })
}
else {
    $targets = @(Get-NavisworksInstalls)
}

if ($targets.Count -eq 0) {
    Write-Host ""
    Write-Host "  No Navisworks installation found on this machine, so there is nothing to check against." -ForegroundColor Yellow
    Write-Host "  Run this on a machine that has the release you are asking about." -ForegroundColor Yellow
    Write-Host ""
    if (-not $Quiet) { Read-Host "  Press Enter to close" | Out-Null }
    exit 0
}

$overall = 0

foreach ($target in $targets) {
    Write-Host ""
    Write-Host ("  Navisworks {0} - {1}" -f $target.Year, $target.Path) -ForegroundColor Cyan

    $apiVersion = Get-NavisworksApiVersion -Path $target.Path
    if ($apiVersion) { Write-Host ("    API assembly version {0}   bundle folder Contents\{1}" -f $apiVersion, $target.ContentsFolder) }

    $loadedTypes = @{}

    # Anything the API assemblies reference lives beside them, so that is where to look. Set
    # up before the first load, removed in the finally below - leaving a resolver attached to
    # the AppDomain would change how every later Add-Type in this session behaves.
    $probeFolder = $target.Path
    $resolver = [System.ResolveEventHandler] {
        param($eventSender, $eventArgs)
        $simple = $eventArgs.Name.Split(',')[0]
        foreach ($extension in @(".dll", ".exe")) {
            $candidate = Join-Path $probeFolder ($simple + $extension)
            if (Test-Path -LiteralPath $candidate) {
                try { return [System.Reflection.Assembly]::LoadFrom($candidate) } catch { }
            }
        }
        return $null
    }

    [System.AppDomain]::CurrentDomain.add_AssemblyResolve($resolver)

    try {
        foreach ($assembly in @("Autodesk.Navisworks.Api.dll", "Autodesk.Navisworks.ComApi.dll", "Autodesk.Navisworks.Interop.ComApi.dll")) {
            $source = Join-Path $target.Path $assembly
            if (-not (Test-Path -LiteralPath $source)) {
                Write-Host ("    MISSING ASSEMBLY: " + $assembly) -ForegroundColor Red
                $overall++
                continue
            }

            try {
                $loaded = [System.Reflection.Assembly]::LoadFrom($source)
                $types = $null
                try { $types = $loaded.GetTypes() }
                catch [System.Reflection.ReflectionTypeLoadException] {
                    # Expected: these assemblies reference COM and native pieces that only
                    # exist inside Navisworks. The types that did load are the ones we need.
                    $types = $_.Exception.Types | Where-Object { $_ -ne $null }
                }

                foreach ($type in $types) {
                    if (-not $type.Name) { continue }
                    if (-not $loadedTypes.ContainsKey($type.Name)) { $loadedTypes[$type.Name] = $type }
                }
            }
            catch {
                Write-Host ("    Could not read " + $assembly + ": " + $_.Exception.Message) -ForegroundColor Red
                $overall++
            }
        }

        # --- types ---------------------------------------------------------------------
        $missingTypes = @($wantTypes | Where-Object { -not $loadedTypes.ContainsKey($_) })

        # --- members -------------------------------------------------------------------
        $missingMembers = New-Object System.Collections.Generic.List[string]
        foreach ($entry in $wantMembers) {
            $split = $entry.LastIndexOf('.')
            $typeName = $entry.Substring(0, $split)
            $memberName = $entry.Substring($split + 1)

            if (-not $loadedTypes.ContainsKey($typeName)) { continue }   # already reported

            $type = $loadedTypes[$typeName]
            $found = $false
            try {
                $flags = [System.Reflection.BindingFlags]::Public -bor
                         [System.Reflection.BindingFlags]::Instance -bor
                         [System.Reflection.BindingFlags]::Static -bor
                         [System.Reflection.BindingFlags]::FlattenHierarchy
                if (@($type.GetMember($memberName, $flags)).Count -gt 0) { $found = $true }
            }
            catch { $found = $false }

            if (-not $found) { $missingMembers.Add($entry) }
        }

        if ($missingTypes.Count -eq 0 -and $missingMembers.Count -eq 0) {
            Write-Host ("    OK - all {0} types and {1} members are present." -f $wantTypes.Count, $wantMembers.Count) -ForegroundColor Green
        }
        else {
            $overall += $missingTypes.Count + $missingMembers.Count
            foreach ($t in $missingTypes) { Write-Host ("    MISSING TYPE   " + $t) -ForegroundColor Red }
            foreach ($m in $missingMembers) { Write-Host ("    MISSING MEMBER " + $m) -ForegroundColor Red }
            Write-Host ""
            Write-Host "    The plugin would not work unchanged on this release." -ForegroundColor Yellow
            Write-Host "    Send this list on - each line is one thing to find a replacement for." -ForegroundColor Yellow
        }
    }
    finally {
        [System.AppDomain]::CurrentDomain.remove_AssemblyResolve($resolver)
    }
}

Write-Host ""
if ($overall -eq 0) {
    Write-Host "  Every release checked has the complete API this plugin needs." -ForegroundColor Green
}
else {
    Write-Host ("  {0} problem(s) found - see above." -f $overall) -ForegroundColor Red
}

Write-Host ""
if (-not $Quiet) { Read-Host "  Press Enter to close" | Out-Null }
