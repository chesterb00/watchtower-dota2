<#
.SYNOPSIS
  Live check that the running Watchtower holds no handle to dota2.exe, using Microsoft Sysinternals Handle.
.DESCRIPTION
  The release audit (tools/Watchtower.Tools.Audit) proves this from the code: Watchtower has no way to open
  another process. This script checks the running app as well:

    1. Download Handle from https://learn.microsoft.com/sysinternals/downloads/handle (Microsoft) yourself.
    2. Start Dota 2 and Watchtower, and get to the draft or a match. A bot lobby or Demo Hero is enough
       and keeps the check away from matchmaking.
    3. Run this script from an administrator PowerShell (Handle needs administrator rights).

  It asks Handle for Watchtower's handles only (-p <Watchtower's process id>), so Handle reads Watchtower's
  handle table and nothing of Dota's. It fails if any handle refers to dota2.exe.
.EXAMPLE
  .\eng\Test-DotaHandles.ps1 -HandleExe C:\Tools\handle64.exe
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$HandleExe,
    [int]$WatchtowerProcessId
)
$ErrorActionPreference = 'Stop'
$HandleExe = (Resolve-Path $HandleExe).Path
$targets = if ($WatchtowerProcessId) { @(Get-Process -Id $WatchtowerProcessId) } else { @(Get-Process Watchtower -ErrorAction SilentlyContinue) }
if ($targets.Count -eq 0) { throw 'Watchtower is not running.' }
if (-not (Get-Process dota2 -ErrorAction SilentlyContinue)) {
    Write-Warning 'Dota 2 is not running; the check means most while it is (draft or match).'
}

$failed = $false
foreach ($target in $targets) {
    $lines = & $HandleExe -nobanner -a -p $target.Id 2>&1 | ForEach-Object { "$_" }
    if ($LASTEXITCODE -ne 0 -and -not ($lines -match ':\s')) {
        throw "Handle failed (run it from an administrator PowerShell and accept its licence once): $($lines -join ' ')"
    }

    $processHandles = @($lines | Where-Object { $_ -match '^\s*[0-9A-F]+:\s+Process\s' })
    $threadHandles = @($lines | Where-Object { $_ -match '^\s*[0-9A-F]+:\s+Thread\s' })
    $dota = @($lines | Where-Object { $_ -match 'dota2\.exe' })
    $others = @($processHandles + $threadHandles | Where-Object { $_ -notmatch [regex]::Escape("$($target.ProcessName).exe($($target.Id))") })
    "Watchtower (process {0}): {1} handles; process handles {2}, thread handles {3}" -f $target.Id, @($lines | Where-Object { $_ -match '^\s*[0-9A-F]+:' }).Count, $processHandles.Count, $threadHandles.Count
    foreach ($line in $others) { "  to another process: $($line.Trim())" }
    if ($dota.Count -eq 0) {
        'PASS: no handle refers to dota2.exe'
    }
    else {
        $failed = $true
        'FAIL: handles to dota2.exe:'
        $dota | ForEach-Object { "  $($_.Trim())" }
    }
}

if ($failed) { exit 1 }
