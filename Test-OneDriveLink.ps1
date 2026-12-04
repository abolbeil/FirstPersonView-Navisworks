#Requires -Version 5.1
<#
.SYNOPSIS
    Asks OneDrive for a shared file and says whether a program could fetch it.

.DESCRIPTION
    ONE QUESTION ONLY: can code - not a browser - download a file from a OneDrive
    "Anyone with the link" share on this network? Everything about the auto-update feature
    depends on the answer, and it cannot be settled from anywhere except a machine like
    yours: the sandbox this was written in is blocked from reaching OneDrive at all.

    It downloads to your temp folder, prints the size and the first two bytes, and deletes
    what it downloaded. It changes nothing, uploads nothing and needs no sign-in.

    THE FIRST TWO BYTES ARE THE ANSWER. A Windows program always begins "MZ". A sign-in
    page or an error begins "<!" or similar - the download looks like it worked, the file
    is the right sort of size, and it is a web page. That is the trap this exists to catch.
#>

$ErrorActionPreference = "Stop"

# PowerShell 5.1 still defaults to TLS 1.0, which Microsoft's servers refuse outright. A
# failure here looks like a broken link rather than a protocol nobody supports any more.
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

Write-Host ""
Write-Host "Can a program download from your OneDrive link?" -ForegroundColor Cyan
Write-Host ""
Write-Host "Paste the link to the FILE, not to the folder." -ForegroundColor Yellow
Write-Host "  In OneDrive, right-click the setup .exe itself," -ForegroundColor DarkGray
Write-Host "  choose Share, set it to Anyone with the link, then Copy link." -ForegroundColor DarkGray
Write-Host "  A folder link has /f/ in it and will not work here." -ForegroundColor DarkGray
Write-Host ""

$link = (Read-Host "Link").Trim().Trim('"')

if ($link -eq "") {
    Write-Host "Nothing pasted, so nothing to test." -ForegroundColor Red
    exit 1
}

if ($link -notmatch '^https://') {
    Write-Host "That does not look like a link - it should start with https://" -ForegroundColor Red
    exit 1
}

if ($link -match '1drv\.ms/f/') {
    Write-Host ""
    Write-Host "That is a FOLDER link (it has /f/ in it)." -ForegroundColor Red
    Write-Host "Share the .exe itself and copy that link instead." -ForegroundColor Red
    exit 1
}

function Try-Download {
    param([string]$Url, [string]$Label)

    $target = Join-Path $env:TEMP ("odtest-" + [Guid]::NewGuid().ToString("N") + ".bin")

    Write-Host ""
    Write-Host ($Label + " ...") -ForegroundColor Cyan

    try {
        Invoke-WebRequest $Url -OutFile $target -UseBasicParsing -UserAgent "Mozilla/5.0" -TimeoutSec 60
    }
    catch {
        Write-Host ("  failed: " + $_.Exception.Message) -ForegroundColor Red
        if (Test-Path -LiteralPath $target) { Remove-Item -LiteralPath $target -Force }
        return $false
    }

    if (-not (Test-Path -LiteralPath $target)) {
        Write-Host "  nothing was written" -ForegroundColor Red
        return $false
    }

    $size = (Get-Item -LiteralPath $target).Length
    $bytes = [IO.File]::ReadAllBytes($target)
    $head = ""
    for ($i = 0; $i -lt [Math]::Min(2, $bytes.Length); $i++) {
        $c = [char]$bytes[$i]
        if ([int]$bytes[$i] -ge 32 -and [int]$bytes[$i] -lt 127) { $head += $c } else { $head += "." }
    }

    Remove-Item -LiteralPath $target -Force

    Write-Host ("  downloaded " + $size + " bytes, starts with '" + $head + "'")

    if ($head -eq "MZ") {
        Write-Host "  THIS WORKS - that is a real Windows program." -ForegroundColor Green
        return $true
    }

    if ($head -eq "PK") {
        Write-Host "  THIS WORKS - that is a real zip." -ForegroundColor Green
        return $true
    }

    Write-Host "  Not the file. OneDrive sent a web page or an error instead." -ForegroundColor Yellow
    return $false
}

$plain = Try-Download -Url $link -Label "Trying the link as it is"

$forced = $false
if (-not $plain) {
    $joiner = "?"
    if ($link.Contains("?")) { $joiner = "&" }
    $forced = Try-Download -Url ($link + $joiner + "download=1") -Label "Trying it again with download=1"
}

Write-Host ""
if ($plain) {
    Write-Host "RESULT: the plain link works. Send Claude this line and the link." -ForegroundColor Green
}
elseif ($forced) {
    Write-Host "RESULT: the link works with download=1 on the end. Tell Claude that." -ForegroundColor Green
}
else {
    Write-Host "RESULT: neither worked. Copy everything above and send it to Claude." -ForegroundColor Red
    Write-Host "        The updater will need the OneDrive kit's od_update.py instead." -ForegroundColor Red
}

Write-Host ""
