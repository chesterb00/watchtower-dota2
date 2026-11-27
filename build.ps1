<#
.SYNOPSIS
  Restores, builds and tests Watchtower, then runs the fair-play guardrail probes.
.EXAMPLE
  .\build.ps1
  .\build.ps1 -Configuration Release -SkipProbes
#>
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug',
    [switch]$SkipTests,
    [switch]$SkipProbes
)
$ErrorActionPreference = 'Stop'
$solution = Join-Path $PSScriptRoot 'Watchtower.slnx'

function Invoke-Step([string]$Title, [scriptblock]$Action) {
    Write-Host "==> $Title" -ForegroundColor Cyan
    & $Action
    if ($LASTEXITCODE -ne 0) { throw "$Title failed (exit $LASTEXITCODE)" }
}

Invoke-Step 'Restore' { dotnet restore $solution --nologo }
Invoke-Step "Build ($Configuration)" { dotnet build $solution -c $Configuration --no-restore --nologo }
if (-not $SkipTests) {
    Invoke-Step 'Test' { dotnet test --solution $solution -c $Configuration --no-build }
}
if (-not $SkipProbes) {
    Invoke-Step 'Fair-play guardrail probes' { & (Join-Path $PSScriptRoot 'eng\Test-Guardrails.ps1') -Configuration $Configuration }
}
Write-Host '==> Done' -ForegroundColor Green
