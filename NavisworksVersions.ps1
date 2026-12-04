<#
.SYNOPSIS
    The Navisworks release map, in one place. Dot-source it; it defines functions only.

.DESCRIPTION
    Every script that has to reason about Navisworks releases reads this file, so the mapping
    exists once rather than three times slightly differently.

    THE MAPPING. Autodesk version a Navisworks release three ways at once, and an add-in has
    to get all three right:

      Year   API assembly   Bundle folder   RuntimeRequirements series
      ----   ------------   -------------   --------------------------
      2019   16.0.0.0       Contents\v16    Nw16
      2020   17.0.0.0       Contents\v17    Nw17
      2021   18.0.0.0       Contents\v18    Nw18
      2022   19.0.0.0       Contents\v19    Nw19
      2023   20.0.0.0       Contents\v20    Nw20
      2024   21.0.0.0       Contents\v21    Nw21
      2025   22.0.0.0       Contents\v22    Nw22
      2026   23.0.0.0       Contents\v23    Nw23

    The rule is simply year - 2003, and it was confirmed rather than assumed for 2024: the
    assembly metadata of Autodesk.Navisworks.Api.dll in Navisworks Manage 2024 reads
    21.0.0.0.

    WHY ONE BUILD CANNOT SERVE ALL THREE. The API assembly's version is part of every
    reference in the compiled IL. A DLL compiled against 21.0.0.0 asks the CLR for 21.0.0.0,
    Navisworks 2026 offers 23.0.0.0, and nothing bridges the two - Navisworks ships no
    binding redirects for its own API. So each supported year needs its own compilation
    against its own assemblies, which is exactly what Contents\v21, v22, v23 are for. The
    bundle is a container for several builds, not one build claiming to cover several years.

    WHAT IS THE SAME ACROSS ALL THREE. The target framework. Navisworks 2026 remains on
    .NET Framework 4.8 - Autodesk say so directly, in the support article "Clarification on
    .NET 10 Support and Object Enabler Compatibility for Navisworks 2026", while naming
    Inventor, Vault, AutoCAD, Plant 3D and Revit as the products moving to .NET 10. So net48
    is correct for 2024, 2025 and 2026 alike, and no multi-targeting is needed.
#>

function Get-NavisworksSeries {
    <#
        .SYNOPSIS
            Year -> series number. 2024 -> 21.
    #>
    param([Parameter(Mandatory)][int]$Year)
    return $Year - 2003
}

function Get-NavisworksYear {
    param([Parameter(Mandatory)][int]$Series)
    return $Series + 2003
}

<#
    Every Navisworks install on this machine that can be built against.

    Returns one object per install: Year, Series, ContentsFolder ("v21"), Series tag
    ("Nw21"), Product ("Manage"/"Simulate"/"Freedom"), and Path.

    FREEDOM IS EXCLUDED. Navisworks Freedom is the free viewer: it ships the API assemblies
    but does not load add-ins, so building against it would produce a binary nobody can run
    and, worse, would let a Freedom-only machine claim to support a year it cannot.
#>
function Get-NavisworksInstalls {
    $required = @(
        "Autodesk.Navisworks.Api.dll",
        "Autodesk.Navisworks.ComApi.dll",
        "Autodesk.Navisworks.Interop.ComApi.dll")

    $found = @()

    foreach ($base in @($env:ProgramFiles, ${env:ProgramFiles(x86)})) {
        if (-not $base) { continue }
        $autodesk = Join-Path $base "Autodesk"
        if (-not (Test-Path -LiteralPath $autodesk)) { continue }

        foreach ($dir in (Get-ChildItem -LiteralPath $autodesk -Directory -Filter "Navisworks*" -ErrorAction SilentlyContinue)) {
            $complete = $true
            foreach ($assembly in $required) {
                if (-not (Test-Path -LiteralPath (Join-Path $dir.FullName $assembly))) { $complete = $false; break }
            }

            if (-not $complete) { continue }

            if ($dir.Name -notmatch 'Navisworks\s+(Manage|Simulate|Freedom)\s+(\d{4})') { continue }

            $product = $Matches[1]
            $year = [int]$Matches[2]

            if ($product -eq "Freedom") { continue }

            $found += [pscustomobject]@{
                Year           = $year
                Series         = Get-NavisworksSeries -Year $year
                ContentsFolder = "v" + (Get-NavisworksSeries -Year $year)
                SeriesTag      = "Nw" + (Get-NavisworksSeries -Year $year)
                Product        = $product
                Path           = $dir.FullName
            }
        }
    }

    # Newest first, and only one install per year: Manage and Simulate share the API, so
    # building both would produce two identical DLLs competing for one Contents folder.
    return $found | Sort-Object -Property Year -Descending | Group-Object Year | ForEach-Object { $_.Group[0] }
}

<#
    Releases that are NOT installed here, but whose API assemblies somebody has sent over.

    WHY THIS EXISTS. A Navisworks add-in has to be compiled against the API assemblies of
    the release it will run in - 2024 stamps 21.0.0.0 into every reference, 2026 stamps
    23.0.0.0, and neither will load in the other. So a package covering 2024, 2025 and 2026
    needs three builds, and no single machine has all three installed. Waiting to borrow
    three machines is how a release does not ship.

    The way out is that COMPILING needs only the three reference assemblies, not a licensed
    install. Anyone with the missing release runs "Collect API assemblies.cmd" and sends
    back a folder of three DLLs; drop it under refs\ and this picks it up as if it were
    installed. What that produces is exactly what the same source built on their machine
    would produce, because the compiler saw the same assemblies.

    Only complete folders count. A folder holding one of the three would otherwise build
    into a DLL with an unresolved reference that fails at load time, inside Navisworks,
    with a message nobody can act on.
#>
function Get-NavisworksApiFolders {
    param([Parameter(Mandatory)][string]$Path)

    $required = @(
        "Autodesk.Navisworks.Api.dll",
        "Autodesk.Navisworks.ComApi.dll",
        "Autodesk.Navisworks.Interop.ComApi.dll")

    $found = @()
    if (-not (Test-Path -LiteralPath $Path)) { return $found }

    foreach ($dir in (Get-ChildItem -LiteralPath $Path -Directory -ErrorAction SilentlyContinue)) {
        $complete = $true
        foreach ($assembly in $required) {
            if (-not (Test-Path -LiteralPath (Join-Path $dir.FullName $assembly))) { $complete = $false; break }
        }

        if (-not $complete) { continue }

        # The ASSEMBLY decides the year, not the folder name. These folders arrive named
        # whatever the sender called them - "nw2026", "from Dave", "New folder (2)" - and
        # the version stamped in the DLL is the thing that governs where the build loads.
        $year = 0
        $apiVersion = Get-NavisworksApiVersion -Path $dir.FullName
        if ($apiVersion) {
            $series = [int]$apiVersion.Split('.')[0]
            if ($series -ge 16 -and $series -le 40) { $year = Get-NavisworksYear -Series $series }
        }

        if ($year -eq 0 -and $dir.Name -match '(\d{4})\s*$') { $year = [int]$Matches[1] }
        if ($year -eq 0) { continue }

        $found += [pscustomobject]@{
            Year           = $year
            Series         = Get-NavisworksSeries -Year $year
            ContentsFolder = "v" + (Get-NavisworksSeries -Year $year)
            SeriesTag      = "Nw" + (Get-NavisworksSeries -Year $year)
            Product        = "reference"
            Path           = $dir.FullName
        }
    }

    return $found | Sort-Object -Property Year -Descending | Group-Object Year | ForEach-Object { $_.Group[0] }
}

<#
    The version of the API assembly in a given install, read from the file rather than
    inferred from the folder name.

    Worth reading rather than trusting: the folder is named by the installer and the number
    that actually governs whether a compiled add-in loads is the assembly's. If a machine
    ever presents "Navisworks Manage 2025" holding 21.0.0.0, this is what says so.
#>
function Get-NavisworksApiVersion {
    param([Parameter(Mandatory)][string]$Path)
    try {
        $dll = Join-Path $Path "Autodesk.Navisworks.Api.dll"
        return [System.Reflection.AssemblyName]::GetAssemblyName($dll).Version.ToString()
    }
    catch {
        return $null
    }
}

<#
    Builds PackageContents.xml describing every build present in a bundle.

    Generated from what is ON DISK, never hand-written and never from what this run happened
    to compile: a Contents\v22 folder built on somebody else's machine has to be described
    too, or installing the bundle would quietly drop support for a release it contains.

    ONE ComponentEntry PER RELEASE, each with its own RuntimeRequirements pinned to a single
    series. A single entry spanning SeriesMin..SeriesMax would offer one DLL to every release
    in the range, and the assembly references compiled into that DLL only satisfy one of them
    - Navisworks would load 2024's build into 2026 and fail at the first API call, which
    presents to the user as the plugin appearing and then doing nothing.

    THE <Components> BLOCKS ARE SIBLINGS, NOT NESTED, and getting that wrong cost a release.

    Autodesk's bundle schema puts every <Components> block directly under <ApplicationPackage>.
    When this generator was written it wrapped the per-release blocks inside an OUTER
    <Components>, because the hand-written single-version file it replaced had one <Components>
    element and nesting inside it looked like the natural way to add more. It is not. The
    resulting file is well-formed XML that Navisworks reads, finds no ComponentEntry where it
    expects one, and silently loads nothing - so the ribbon buttons simply never appear, with
    no error anywhere.

    Worse, the test written alongside it asserted
    $doc.ApplicationPackage.Components.Components, so it encoded the same misunderstanding as
    the code and confirmed the bug instead of catching it. A test written from the same
    assumption as the thing it tests is not a check, it is an echo. The tests now assert the
    SHAPE against the schema - Components are children of ApplicationPackage, and no
    Components element may contain another.
#>
function New-PackageContentsXml {
    param(
        [Parameter(Mandatory)][string]$BundleRoot,
        [Parameter(Mandatory)][string]$Version
    )

    $present = @()
    foreach ($dir in (Get-ChildItem -LiteralPath (Join-Path $BundleRoot "Contents") -Directory -ErrorAction SilentlyContinue)) {
        if ($dir.Name -notmatch '^v(\d+)$') { continue }
        if (-not (Test-Path -LiteralPath (Join-Path $dir.FullName "Codex.Navisworks.FirstPerson.dll"))) { continue }

        $series = [int]$Matches[1]
        $present += [pscustomobject]@{
            Series         = $series
            Year           = Get-NavisworksYear -Series $series
            ContentsFolder = $dir.Name
            SeriesTag      = "Nw$series"
        }
    }

    $present = @($present | Sort-Object Series)
    if ($present.Count -eq 0) { throw "The bundle has no Contents\v** folder holding a plugin DLL." }

    $xml = New-Object System.Text.StringBuilder
    [void]$xml.AppendLine('<?xml version="1.0" encoding="utf-8"?>')
    [void]$xml.AppendLine('<ApplicationPackage')
    [void]$xml.AppendLine('  SchemaVersion="1.0"')
    [void]$xml.AppendLine('  AutodeskProduct="Navisworks"')
    [void]$xml.AppendLine('  ProductType="Application"')
    [void]$xml.AppendLine('  Name="Codex First Person View"')
    [void]$xml.AppendLine('  Description="WASD first-person navigation and camera-relative section planes."')
    [void]$xml.AppendLine("  AppVersion=""$Version""")
    [void]$xml.AppendLine("  FriendlyVersion=""$Version""")
    [void]$xml.AppendLine('  ProductCode="{A98B93C0-C4C1-49AC-B893-D1B87D116379}"')
    [void]$xml.AppendLine('  UpgradeCode="{5B98F2D5-BB37-4F4F-BCE9-42EA94A1B5C5}">')
    [void]$xml.AppendLine('  <CompanyDetails Name="Codex" />')

    foreach ($entry in $present) {
        # A SIBLING of the others, directly under ApplicationPackage. Nesting these inside an
        # outer <Components> produces a file Navisworks reads without complaint and loads
        # nothing from.
        [void]$xml.AppendLine("  <Components Description=""Navisworks $($entry.Year)"">")
        [void]$xml.AppendLine("    <RuntimeRequirements OS=""Win64"" Platform=""NAVMAN|NAVSIM"" SeriesMin=""$($entry.SeriesTag)"" SeriesMax=""$($entry.SeriesTag)"" />")
        [void]$xml.AppendLine('    <ComponentEntry')
        [void]$xml.AppendLine('      AppName="Codex First Person View"')
        [void]$xml.AppendLine('      AppType="ManagedPlugin"')
        [void]$xml.AppendLine("      Version=""$Version""")
        [void]$xml.AppendLine("      ModuleName=""./Contents/$($entry.ContentsFolder)/Codex.Navisworks.FirstPerson.dll""")
        [void]$xml.AppendLine('      AppDescription="WASD first-person navigation and quick sectioning." />')
        [void]$xml.AppendLine('  </Components>')
    }

    [void]$xml.AppendLine('</ApplicationPackage>')

    return [pscustomobject]@{
        Xml      = $xml.ToString().TrimEnd()
        Releases = $present
    }
}
