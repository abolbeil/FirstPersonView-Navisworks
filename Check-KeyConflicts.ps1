<#
.SYNOPSIS
    Reports which First Person View keys collide with Navisworks' own shortcuts.

.DESCRIPTION
    Navisworks keeps its shortcut table in a plain XML file rather than the registry, the
    options tree, or any API:

        C:\Program Files\Autodesk\Navisworks <Product> <Year>\Layout\RoamerCommands.xml

    There is no keyboard-customisation dialog in Navisworks the way AutoCAD has a CUI, and
    no API reads or writes these bindings - Autodesk.Navisworks.Api exposes shortcuts only
    for PLUGIN commands, get-only. Editing the file is the only route, it needs
    administrator rights, and Autodesk's engineering team have said they do not support it.

    Two elements matter and only one is a conflict:
      <Shortcut>    a real keyboard shortcut.
      <Accelerator> an Alt-menu mnemonic. Fires only with Alt held or a menu open, so it is
                    NOT a conflict for a plain keypress. This script ignores them, and a
                    tool that did not would invent a page of conflicts that do not exist.

    ONE CONFLICT IS NOT IN THE FILE. The steering wheel answers to W (and Shift+W) and its
    binding appears nowhere - not in this XML, not in any option path, not in any string in
    the install. It is a press-and-hold hotkey inside AutoCam.dll. It cannot be discovered,
    remapped or disabled, so it is hardcoded below.

.EXAMPLE
    .\Check-KeyConflicts.ps1

.EXAMPLE
    .\Check-KeyConflicts.ps1 -Path "C:\Program Files\Autodesk\Navisworks Manage 2024\Layout\RoamerCommands.xml"
#>
[CmdletBinding()]
param(
    [string]$Path
)

$ErrorActionPreference = "Stop"

# What the plugin uses each key for.
$pluginKeys = [ordered]@{
    'W'        = 'walk forward, and start first person'
    'A'        = 'strafe left'
    'S'        = 'walk back'
    'D'        = 'strafe right'
    'Q'        = 'fly down'
    'E'        = 'fly up'
    'C'        = 'fly down'
    'Space'    = 'fly up'
    'Shift'    = 'sprint'
    'PageUp'   = 'move the section plane'
    'PageDown' = 'move the section plane'
    'F'        = 'horizontal cut at eye level'
    'G'        = 'vertical cut along the view'
    'V'        = 'flip which side is kept'
    'X'        = 'clear all cuts'
    'R'        = 'select under the crosshair'
    'T'        = 'copy the element id'
    'B'        = 'save a viewpoint'
    'H'        = 'hide'
    'I'        = 'isolate'
    'U'        = 'restore hidden'
    'P'        = 'toggle the in-view help'
    'Tab'      = 'select the element behind'
    'Esc'      = 'stop first person'
}

# Bindings Navisworks does not declare anywhere machine-readable.
$undeclared = @{
    'W'       = 'Steering Wheel (hardcoded in AutoCam, absent from this file, cannot be remapped)'
    'Shift+W' = "Steering Wheel toggle, per Navisworks' own on-screen tip"
}

function Find-CommandsFile {
    foreach ($root in @($env:ProgramFiles, ${env:ProgramFiles(x86)})) {
        if (-not $root) { continue }
        $autodesk = Join-Path $root 'Autodesk'
        if (-not (Test-Path $autodesk)) { continue }

        Get-ChildItem -Path $autodesk -Directory -Filter 'Navisworks*' -ErrorAction SilentlyContinue |
            ForEach-Object {
                $candidate = Join-Path $_.FullName 'Layout\RoamerCommands.xml'
                if (Test-Path $candidate) { return $candidate }
            } | Select-Object -First 1
    }
}

if (-not $Path) { $Path = Find-CommandsFile }

Write-Host ""
Write-Host "First Person View - Navisworks key conflict report" -ForegroundColor Cyan
Write-Host ""

$navisworks = @{}

if (-not $Path -or -not (Test-Path $Path)) {
    Write-Host "Navisworks shortcut table: NOT FOUND." -ForegroundColor Yellow
    Write-Host "  Looked for Layout\RoamerCommands.xml under the Autodesk install folders."
    Write-Host "  Only the hardcoded conflicts can be reported."
} else {
    Write-Host "Navisworks shortcut table: $Path"

    # Command elements nest under Category, and self-closing ones have no Shortcut child.
    ([xml](Get-Content -Raw -LiteralPath $Path)).CommandDefinition.Category.Command |
        Where-Object { $_.Shortcut } |
        ForEach-Object {
            $key = [string]$_.Shortcut
            if (-not $navisworks.ContainsKey($key)) { $navisworks[$key] = [string]$_.ID }
        }

    Write-Host ("  {0} shortcuts declared." -f $navisworks.Count)
}

Write-Host ""
Write-Host "CONFLICTS" -ForegroundColor Cyan

$found = 0
foreach ($key in $pluginKeys.Keys) {
    $owner = $null
    if ($undeclared.ContainsKey($key))      { $owner = $undeclared[$key] }
    elseif ($navisworks.ContainsKey($key))  { $owner = $navisworks[$key] -replace '^RoamerGUI_', '' -replace '_', ' ' }

    if ($owner) {
        $found++
        Write-Host ("  {0,-10}{1,-38}Navisworks: {2}" -f $key, $pluginKeys[$key], $owner) -ForegroundColor Yellow
    }
}

if ($found -eq 0) { Write-Host "  None." -ForegroundColor Green }

Write-Host ""
Write-Host "WHAT A CONFLICT ACTUALLY COSTS" -ForegroundColor Cyan
Write-Host "  While first person is running the plugin swallows these keys, so Navisworks"
Write-Host "  never sees them and the conflict is invisible."
Write-Host ""
Write-Host "  The exception is the FIRST key press, the one that starts first person: the"
Write-Host "  keyboard hook does not exist yet, so that press reaches Navisworks as well."
Write-Host "  That is the one case where a conflict shows."
Write-Host ""
Write-Host "REMAPPING" -ForegroundColor Cyan
Write-Host "  Navisworks has no keyboard customisation dialog. The only route is to edit"
Write-Host "  RoamerCommands.xml, which needs administrator rights and which Autodesk have"
Write-Host "  said they do not support. Changing an existing shortcut works; adding one to a"
Write-Host "  command that shipped without one does not."
Write-Host ""
Write-Host "  The steering wheel cannot be remapped at all. If it interrupts you, turn the"
Write-Host "  Navigation Bar's steering wheel off from the View ribbon instead."
Write-Host ""
