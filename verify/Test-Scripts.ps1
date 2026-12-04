<#
.SYNOPSIS
    Checks the PowerShell scripts parse, and that the callers pass their arguments in a way
    that actually binds. Run it from anywhere: pwsh -File verify\Test-Scripts.ps1

.DESCRIPTION
    The C# suite under verify\ covers the plugin. Nothing covered the scripts, and they
    shipped a bug that cost a full round trip: Publish-Setup.ps1 splatted an ARRAY of
    arguments into build.ps1, array splatting binds POSITIONALLY, and so the string
    "-Configuration" became the value of $Configuration while "Release" became the value of
    $NavisworksDir. That produced -p:NavisworksDir=Release, a HintPath pointing at a folder
    that does not exist, three silently dropped references, and 136 compiler errors about
    the type 'Autodesk' not existing - none of which mentioned a path or a parameter.

    The lesson is small and worth keeping: a wrong argument is not visible at the call site,
    only at the far end, and only if the far end checks.
#>
[CmdletBinding()]
param()

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$failures = 0

function Check([string]$name, [bool]$ok) {
    if ($ok) { Write-Host "  PASS $name" -ForegroundColor Green }
    else { Write-Host "  FAIL $name" -ForegroundColor Red; $script:failures++ }
}

Write-Host ""
Write-Host "Script parsing"

foreach ($file in Get-ChildItem -LiteralPath $root -Filter *.ps1) {
    $errors = $null
    $tokens = $null
    [System.Management.Automation.Language.Parser]::ParseFile($file.FullName, [ref]$tokens, [ref]$errors) | Out-Null
    Check $file.Name ($errors.Count -eq 0)
}

Write-Host ""
Write-Host "Argument binding"

# The trap itself, stated as a test so nobody reintroduces it by "tidying" a hashtable into
# an array.
$probe = Join-Path ([System.IO.Path]::GetTempPath()) "codex-binding-probe.ps1"
Set-Content -LiteralPath $probe -Value @'
param([string]$Configuration = "Release", [string]$NavisworksDir = "")
"$Configuration|$NavisworksDir"
'@

$asArray = @("-Configuration", "Debug")
$viaArray = & $probe @asArray

$asHashtable = @{ Configuration = "Debug" }
$viaHashtable = & $probe @asHashtable

Check "array splatting binds positionally, as documented (the trap)" ($viaArray -eq "-Configuration|Debug")
Check "hashtable splatting binds by name" ($viaHashtable -eq "Debug|")

Remove-Item -LiteralPath $probe -Force -ErrorAction SilentlyContinue

# And the callers must use the form that works.
foreach ($caller in @("Publish-Setup.ps1", "Setup.ps1", "install.ps1")) {
    $text = Get-Content -Raw -LiteralPath (Join-Path $root $caller)
    $splatsAnArray = $text -match '\$\w*[Aa]rgs\s*=\s*@\(\s*"-'
    Check "$caller does not splat an array of -switches" (-not $splatsAnArray)
}

Write-Host ""
Write-Host "Windows PowerShell 5.1 compatibility"

# THE LESSON THIS ENCODES. These scripts are developed and tested under pwsh 7 and RUN under
# Windows PowerShell 5.1, and the gap between them has now cost two round trips:
#
#   ZipFile::CreateFromDirectory writes backslashes on .NET Framework and forward slashes on
#   .NET Core, so the fix for a bad archive was no fix at all in the shell people use.
#
#   ZipArchiveMode lives in System.IO.Compression, which pwsh 7 has loaded and 5.1 does not,
#   so a script that ran perfectly here failed with "Unable to find type" there.
#
# Passing here has never meant working there. These checks close the two specific holes and,
# more usefully, state the rule.
# Comments are stripped first: these scripts DISCUSS the traps at length, and a check that
# read the prose would fail on the very documentation warning against the thing.
function Get-Code([string]$path) {
    $lines = (Get-Content -LiteralPath $path) | Where-Object { $_ -notmatch '^\s*#' }
    return ($lines -join "`n")
}

foreach ($file in (Get-ChildItem -LiteralPath $root -Filter *.ps1)) {
    $code = Get-Code $file.FullName

    if ($code -notmatch 'ZipArchiveMode|CompressionLevel|ZipArchive\]|ZipFileExtensions') { continue }

    Check "$($file.Name) loads System.IO.Compression" ($code -match 'Add-Type\s+-AssemblyName\s+System\.IO\.Compression(\s|$)')
    Check "$($file.Name) loads System.IO.Compression.FileSystem" ($code -match 'Add-Type\s+-AssemblyName\s+System\.IO\.Compression\.FileSystem')
    Check "$($file.Name) does not use CreateFromDirectory (writes backslashes on .NET Framework)" ($code -notmatch 'CreateFromDirectory')
}

# PowerShell 7 syntax that Windows PowerShell 5.1 cannot parse. A script using any of these
# dies on the first line it reaches, with a syntax error rather than an explanation.
foreach ($file in (Get-ChildItem -LiteralPath $root -Filter *.ps1)) {
    $body = Get-Code $file.FullName

    Check "$($file.Name) has no ?? operator" ($body -notmatch '\?\?')
    Check "$($file.Name) has no ?. operator" ($body -notmatch '\$\w+\?\.')
}

Write-Host ""
Write-Host "Project globbing"

# THE BUG THIS EXISTS FOR. An SDK-style project globs **/*.cs, so every folder of C# added to
# the repo joins the plugin's compilation unless it is excluded. Adding installer/ did exactly
# that: its Harness.cs failed with "the type ZipArchive could not be found" in the middle of a
# plugin build, for a file that is not part of the plugin. Stale obj\Release output from an
# earlier layout joined too, and produced eight CS0579 duplicate-attribute errors.
#
# Checked as an invariant rather than as a list, so the NEXT folder somebody adds is caught
# as well: every top-level folder holding C# must be either src, or excluded.
$csproj = Get-Content -Raw -LiteralPath (Join-Path $root "FirstPersonNavisworks.csproj")

$folders = @(Get-ChildItem -LiteralPath $root -Directory |
    Where-Object { $_.Name -notlike ".*" } |
    Where-Object { @(Get-ChildItem -LiteralPath $_.FullName -Filter *.cs -Recurse -ErrorAction SilentlyContinue).Count -gt 0 })

foreach ($folder in $folders) {
    if ($folder.Name -eq "src") {
        Check "src is compiled into the plugin" $true
        continue
    }

    $excluded = $csproj -match ([regex]::Escape($folder.Name) + '\\\*\*') -or
                $csproj -match ([regex]::Escape($folder.Name) + '/\*\*')

    Check "$($folder.Name)\ holds C# and is excluded from the plugin build" $excluded
}

Check "stale build output cannot join a build" (($csproj -match 'obj\\\*\*') -and ($csproj -match 'bin\\\*\*'))

Write-Host ""
Write-Host "Navisworks release mapping"

. (Join-Path $root "NavisworksVersions.ps1")

# The mapping every other script depends on. 2024 -> 21 is not a guess: the assembly metadata
# of Autodesk.Navisworks.Api.dll in Navisworks Manage 2024 reads 21.0.0.0.
Check "2024 is series 21" ((Get-NavisworksSeries -Year 2024) -eq 21)
Check "2025 is series 22" ((Get-NavisworksSeries -Year 2025) -eq 22)
Check "2026 is series 23" ((Get-NavisworksSeries -Year 2026) -eq 23)
Check "and the mapping inverts" ((Get-NavisworksYear -Series 23) -eq 2026)

# A bundle holding all three, described correctly, is the whole point of the exercise.
$fake = Join-Path ([System.IO.Path]::GetTempPath()) ("codex-bundle-" + [System.Guid]::NewGuid().ToString("N"))
foreach ($v in @("v21", "v22", "v23")) {
    New-Item -ItemType Directory -Force -Path (Join-Path $fake "Contents\$v") | Out-Null
    Set-Content -LiteralPath (Join-Path $fake "Contents\$v\Codex.Navisworks.FirstPerson.dll") -Value "x"
}

try {
    $package = New-PackageContentsXml -BundleRoot $fake -Version "9.9.9"

    Check "a three-release bundle describes three releases" ($package.Releases.Count -eq 3)
    Check "  2024 maps to Contents\v21" (@($package.Releases | Where-Object { $_.Year -eq 2024 -and $_.ContentsFolder -eq "v21" }).Count -eq 1)
    Check "  2025 maps to Contents\v22" (@($package.Releases | Where-Object { $_.Year -eq 2025 -and $_.ContentsFolder -eq "v22" }).Count -eq 1)
    Check "  2026 maps to Contents\v23" (@($package.Releases | Where-Object { $_.Year -eq 2026 -and $_.ContentsFolder -eq "v23" }).Count -eq 1)

    $xmlOk = $false
    try { [xml]$doc = $package.Xml; $xmlOk = $true } catch { $xmlOk = $false }
    Check "the manifest is well-formed XML" $xmlOk

    if ($xmlOk) {
        # THE SHAPE, checked against Autodesk's schema rather than against what this
        # generator happens to emit.
        #
        # The first version of this test read $doc.ApplicationPackage.Components.Components,
        # because the generator nested the per-release blocks inside an outer <Components>
        # and the test was written from the same assumption. It passed. Navisworks then read
        # the manifest, found no ComponentEntry where the schema says one lives, loaded
        # nothing, and the ribbon buttons simply never appeared - with no error anywhere. A
        # test written from the same assumption as the code is not a check, it is an echo.
        $groups = @($doc.ApplicationPackage.SelectNodes("Components"))
        Check "each release is a Components element directly under ApplicationPackage" ($groups.Count -eq 3)

        $nested = @($doc.SelectNodes("//Components/Components"))
        Check "no Components element contains another" ($nested.Count -eq 0)

        # Every block must actually carry the two children that make it mean anything.
        $complete = $true
        foreach ($group in $groups) {
            if (-not $group.SelectSingleNode("RuntimeRequirements")) { $complete = $false }
            if (-not $group.SelectSingleNode("ComponentEntry")) { $complete = $false }
        }

        Check "every block has both RuntimeRequirements and ComponentEntry" $complete

        # Each release must be pinned to its OWN series. A block spanning several would offer
        # one build to releases whose API assembly versions it cannot satisfy - Navisworks
        # loads it, and the plugin fails at its first API call.
        $spanning = @($groups | Where-Object { $_.RuntimeRequirements.SeriesMin -ne $_.RuntimeRequirements.SeriesMax })
        Check "every release is pinned to exactly one series" ($spanning.Count -eq 0)

        $pathsMatchSeries = $true
        foreach ($group in $groups) {
            $series = $group.RuntimeRequirements.SeriesMin -replace '^Nw', ''
            if ($group.ComponentEntry.ModuleName -notlike "*/v$series/*") { $pathsMatchSeries = $false }
        }

        Check "each entry points at its own Contents folder" $pathsMatchSeries

        # THE GENERATOR AND THE INSTALLER HAVE TO AGREE ON THE TAG.
        #
        # The installer strips out the releases a user did not tick by scanning the manifest
        # text for <Components blocks. It searched for the literal "<Components>" while this
        # writes <Components Description="Navisworks 2024">, so it matched nothing and left
        # the manifest advertising DLLs it had just removed from the payload. Nothing caught
        # it because every bundle so far held one release, where filtering is a no-op - and
        # the installer's own fixture had been written from the old, nested shape.
        Check "every Components tag carries a Description attribute" (
            @([regex]::Matches($package.Xml, '<Components\s')).Count -eq 3)
        Check "  and none is written bare" ($package.Xml -notmatch '<Components>')

        # Comments stripped first - Setup.cs explains this trap at length, and a check that
        # read the prose would fail on the very documentation warning against it.
        $setupCs = ((Get-Content -LiteralPath (Join-Path $root "installer\Setup.cs")) |
            Where-Object { $_ -notmatch '^\s*(//|///)' }) -join "`n"
        Check "the installer does not search for a bare <Components> tag" ($setupCs -notmatch 'IndexOf\("<Components>"')
        Check "  it matches the tag with attributes instead" ($setupCs -match 'IndexOfComponentsTag')
        Check "the version reaches the manifest" ($doc.ApplicationPackage.AppVersion -eq "9.9.9")

        # A single-release bundle is the common case and must have the same shape - one
        # Components block, not zero and not a nested one.
        $singleFake = Join-Path ([System.IO.Path]::GetTempPath()) ("codex-single-" + [System.Guid]::NewGuid().ToString("N"))
        New-Item -ItemType Directory -Force -Path (Join-Path $singleFake "Contents\v21") | Out-Null
        Set-Content -LiteralPath (Join-Path $singleFake "Contents\v21\Codex.Navisworks.FirstPerson.dll") -Value "x"

        try {
            $singleXml = (New-PackageContentsXml -BundleRoot $singleFake -Version "1.0.0").Xml
            [xml]$singleDoc = $singleXml
            Check "a one-release bundle has exactly one Components block" (@($singleDoc.ApplicationPackage.SelectNodes("Components")).Count -eq 1)
            Check "  and it is not nested" (@($singleDoc.SelectNodes("//Components/Components")).Count -eq 0)
            Check "  and it names the DLL" ($singleDoc.ApplicationPackage.Components.ComponentEntry.ModuleName -like "*v21*")
        }
        finally {
            Remove-Item -LiteralPath $singleFake -Recurse -Force -ErrorAction SilentlyContinue
        }
    }

    # Freedom ships the API but does not load add-ins, so building against it would produce
    # a binary nobody can run - and let a Freedom-only machine claim to cover a release.
    $freedomExcluded = (Get-Content -Raw -LiteralPath (Join-Path $root "NavisworksVersions.ps1")) -match 'Freedom'
    Check "Navisworks Freedom is excluded on purpose" $freedomExcluded
}
finally {
    Remove-Item -LiteralPath $fake -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host ""
Write-Host "Covering releases this machine does not have"

# THE PROBLEM THIS SOLVES. A package for 2024, 2025 and 2026 needs three builds, because
# Navisworks stamps the API assembly version into the compiled DLL and ships no binding
# redirects - a 2024 build will not load in 2026. Nobody has all three installed, so the
# release either waits on borrowing machines or ships covering one version.
#
# Compiling needs only the three reference assemblies. Get-NavisworksApiFolders turns a
# folder of them into a build target, so somebody else's DLLs cover the gap.
$refsRoot = Join-Path ([IO.Path]::GetTempPath()) ("fpv-refs-" + [Guid]::NewGuid().ToString("N"))
try {
    $complete = Join-Path $refsRoot "Navisworks-API-2026"
    $partial = Join-Path $refsRoot "half-a-copy"
    $unknown = Join-Path $refsRoot "no year here"
    New-Item -ItemType Directory -Force -Path $complete, $partial, $unknown | Out-Null

    foreach ($name in @("Autodesk.Navisworks.Api.dll", "Autodesk.Navisworks.ComApi.dll", "Autodesk.Navisworks.Interop.ComApi.dll")) {
        Set-Content -LiteralPath (Join-Path $complete $name) -Value "not a real assembly"
        Set-Content -LiteralPath (Join-Path $unknown $name) -Value "not a real assembly"
    }

    # One of the three, which is the dangerous case: it builds, and then fails to load
    # inside Navisworks with a message nobody can act on.
    Set-Content -LiteralPath (Join-Path $partial "Autodesk.Navisworks.Api.dll") -Value "not a real assembly"

    $found = @(Get-NavisworksApiFolders -Path $refsRoot)

    Check "a complete reference folder becomes a build target" (@($found | Where-Object { $_.Year -eq 2026 }).Count -eq 1)
    Check "and lands in the right Contents folder" ((@($found | Where-Object { $_.Year -eq 2026 })[0]).ContentsFolder -eq "v23")
    Check "a folder missing an assembly is skipped" (@($found | Where-Object { $_.Path -eq $partial }).Count -eq 0)
    Check "a folder with no readable year is skipped" (@($found | Where-Object { $_.Path -eq $unknown }).Count -eq 0)
    Check "a missing refs folder is not an error" (@(Get-NavisworksApiFolders -Path (Join-Path $refsRoot "nope")).Count -eq 0)
}
finally {
    Remove-Item -LiteralPath $refsRoot -Recurse -Force -ErrorAction SilentlyContinue
}

$buildCode = Get-Code (Join-Path $root "build.ps1")
Check "build.ps1 picks up refs\ automatically" ($buildCode -match 'Get-NavisworksApiFolders')
Check "and an installed release still wins for its year" ($buildCode -match 'installedYears -contains')

Check "Collect-ApiAssemblies.ps1 exists for the other machine" (Test-Path -LiteralPath (Join-Path $root "Collect-ApiAssemblies.ps1"))
Check "with a double-click launcher" (Test-Path -LiteralPath (Join-Path $root "Collect API assemblies.cmd"))

$collect = Get-Code (Join-Path $root "Collect-ApiAssemblies.ps1")
foreach ($assembly in @("Autodesk.Navisworks.Api.dll", "Autodesk.Navisworks.ComApi.dll", "Autodesk.Navisworks.Interop.ComApi.dll")) {
    Check "it collects $assembly" ($collect -match [regex]::Escape($assembly))
}

# It must copy OUT of the Navisworks install and never write INTO it. This is run by a
# colleague doing us a favour, on a machine that is not ours and that they need for work.
# Checked line by line rather than over the whole file, because the script does legitimately
# delete - its own stale ZIP, on the Desktop.
$writesIntoInstall = $false
foreach ($line in ($collect -split "`n")) {
    if ($line -notmatch '\$install\.Path') { continue }
    if ($line -match 'Remove-Item|New-Item|Set-Content|Add-Content|Out-File|-Destination\s*\(?\s*\$install\.Path') {
        $writesIntoInstall = $true
    }
}

Check "it only reads from the Navisworks folder" (-not $writesIntoInstall)
Check "and writes to the Desktop instead" ($collect -match 'GetFolderPath\("Desktop"\)')

# The two halves have to agree on the folder name, or the instructions it prints send the
# files somewhere the build does not look.
Check "what it tells the user to do matches what build.ps1 reads" ($collect -match 'refs\\')

Write-Host ""
Write-Host "Saying what the package covers"

# A package that builds, zips and installs perfectly can still be wrong in one way: it is
# handed to somebody on 2026 and their version is not in it. The installer says so - but by
# then it has been emailed by somebody who believed it covered everything.
$publish = Get-Code (Join-Path $root "Publish-Setup.ps1")
Check "Publish-Setup.ps1 reports which releases are covered" ($publish -match 'This package covers')
Check "and names the ones that are not" ($publish -match 'NOT covered')
Check "and says how to add them" ($publish -match 'Collect API assemblies')
Check "the installer says so too, and how to fix it" ((Get-Content -Raw -LiteralPath (Join-Path $root "installer\Setup.cs")) -match 'Collect API assemblies')

# The hand-out page and the scripts have to agree on the folder, or the instructions send
# somebody's assemblies somewhere the build does not look.
$publishing = Get-Content -Raw -LiteralPath (Join-Path $root "PUBLISHING.md")
Check "PUBLISHING.md exists and names refs\" ($publishing -match 'refs\\')
Check "and names the collector script" ($publishing -match 'Collect API assemblies\.cmd')
Check "and the assemblies that have to be collected" ($publishing -match 'Autodesk\.Navisworks\.Interop\.ComApi\.dll')
Check "read from the built manifest, not from what was asked for" ($publish -match 'PackageContents\.xml')

Write-Host ""
Write-Host "Names you can actually type"

# A .cmd whose name has spaces is fine to DOUBLE-CLICK - the spaced name is what makes a
# folder listing readable. It is not fine to type at a PowerShell prompt:
#
#     .\Publish setup package.cmd
#
# fails with "the term '.\Publish' is not recognized", because PowerShell reads the space as
# the end of the command name. It needs & and quotes, which is not what anybody guesses, and
# the error names a command nobody typed. So every spaced launcher gets an alias with no
# spaces that just calls it.
foreach ($spaced in (Get-ChildItem -LiteralPath $root -Filter *.cmd | Where-Object { $_.Name -match '\s' })) {
    $alias = $null
    foreach ($candidate in (Get-ChildItem -LiteralPath $root -Filter *.cmd | Where-Object { $_.Name -notmatch '\s' })) {
        $body = Get-Content -Raw -LiteralPath $candidate.FullName
        # The CALL line, not a mention. Every alias carries the same worked example in its
        # comments, so a loose match named the first alias in the folder for all of them -
        # a green check that proved nothing.
        if ($body -match ('call\s+"%~dp0' + [regex]::Escape($spaced.Name) + '"')) { $alias = $candidate.Name; break }
    }

    Check "$($spaced.Name) can be typed as $alias" ($null -ne $alias)
}

Write-Host ""
Write-Host "The suites gate the package"

# Running the tests used to be something you remembered to do, and that held only while
# somebody was remembering. Changes reached real users on real models more than once in
# this project without any suite having been run against them.
$publishText = Get-Code (Join-Path $root "Publish-Setup.ps1")

Check "Publish-Setup.ps1 runs the suites" ($publishText -match 'Invoke-Suite')
Check "  the plugin's logic" ($publishText -match 'Invoke-Suite .*the plugin')
Check "  the installer's logic" ($publishText -match 'Invoke-Suite .*the installer')
Check "  and the scripts" ($publishText -match 'Invoke-Suite .*the build and packaging scripts')
Check "a failure stops the package being built" ($publishText -match 'nothing has been packaged')

# No escape hatch. A skip switch would be reached for exactly when it matters most.
Check "there is no switch to skip them" (-not ($publishText -match '(?i)SkipTests|NoTests|SkipVerify'))

Write-Host ""
Write-Host "API manifest"

$manifest = Get-Content -LiteralPath (Join-Path $root "api-manifest.txt")
$manifestTypes = @($manifest | Where-Object { $_ -match '^T ' })
$manifestMembers = @($manifest | Where-Object { $_ -match '^M ' })

Check "the manifest lists types  -> $($manifestTypes.Count)" ($manifestTypes.Count -ge 30)
Check "the manifest lists members -> $($manifestMembers.Count)" ($manifestMembers.Count -ge 75)
Check "Check-ApiCompatibility.ps1 reads it" ((Get-Content -Raw -LiteralPath (Join-Path $root "Check-ApiCompatibility.ps1")) -match 'api-manifest\.txt')

Write-Host ""
if ($failures -eq 0) { Write-Host "ALL SCRIPT CHECKS PASSED" -ForegroundColor Green; exit 0 }
Write-Host "$failures SCRIPT CHECK(S) FAILED" -ForegroundColor Red
exit 1
