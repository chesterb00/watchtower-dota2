<#
.SYNOPSIS
  Proves the fair-play guardrails actually block forbidden code: each probe must FAIL to build with the
  expected diagnostic, and the empty control build must succeed.
#>
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug'
)
$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot '..\tests\Guardrail.Probes\Guardrail.Probes.csproj'

$probes = [ordered]@{
    'Control'            = $null      # no probe source: must build cleanly
    'ReadProcessMemory'  = 'WT0003'
    'SendInput'          = 'WT0003'
    'SetWindowsHookEx'   = 'WT0003'
    'UnlistedPInvoke'    = 'WT0001'
    'ProcessMainModule'  = 'RS0030'
    'GetProcessesByName' = 'RS0030'
    'RawSocket'          = 'RS0030'
    'SendKeys'           = 'RS0030'
    'NativeLibraryLoad'  = 'RS0030'
}

& dotnet restore $project --nologo -v q | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'Restore of Guardrail.Probes failed' }

$failures = @()
foreach ($name in $probes.Keys) {
    $expected = $probes[$name]
    $output = & dotnet build $project -c $Configuration --no-restore --no-incremental --nologo "-p:Probe=$name" 2>&1 | Out-String
    $exit = $LASTEXITCODE
    if ($null -eq $expected) {
        $ok = $exit -eq 0
        $detail = if ($ok) { 'builds' } else { "control build FAILED`n$output" }
    } else {
        $ok = ($exit -ne 0) -and ($output -match "error $expected")
        $detail = if ($ok) { "blocked by $expected" } else { "NOT blocked by $expected (exit $exit)`n$output" }
    }
    $status = if ($ok) { 'PASS' } else { 'FAIL' }
    Write-Host ("  [{0}] {1,-20} {2}" -f $status, $name, ($detail -split "`n")[0])
    if (-not $ok) { $failures += "$name`: $detail" }
}

if ($failures.Count -gt 0) {
    Write-Host ''
    $failures | ForEach-Object { Write-Host $_ }
    exit 1
}
Write-Host "  All $($probes.Count) guardrail probes behaved as expected."
exit 0
