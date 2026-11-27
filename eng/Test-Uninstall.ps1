<#
.SYNOPSIS
  Checks on the published exe that uninstalling removes Watchtower's GSI config from Dota 2 (and, with
  --purge, its data) and nothing else. Uses a fake Dota folder in %TEMP%; never touches a real install.
#>
param([string]$Exe = (Join-Path $PSScriptRoot '..\artifacts\publish\win-x64\Watchtower.exe'))
$ErrorActionPreference = 'Stop'
$work = Join-Path ([IO.Path]::GetTempPath()) ("watchtower-uninstall-" + [Guid]::NewGuid().ToString('N').Substring(0, 8))
$dota = Join-Path $work 'dota 2 beta'
$gsiDir = Join-Path $dota 'game\dota\cfg\gamestate_integration'
$app = Join-Path $work 'app'
New-Item -ItemType Directory -Force $gsiDir, (Join-Path $app 'data\config') | Out-Null
Set-Content (Join-Path $gsiDir 'gamestate_integration_othertool.cfg') '"other tool" { }'
Copy-Item (Resolve-Path $Exe) $app
New-Item -ItemType File (Join-Path $app 'portable.txt') | Out-Null
@"
{ "gsi": { "port": 47997, "autoInstallConfig": true, "dotaPathOverride": "$($dota.Replace('\', '\\'))" },
  "hotkeys": { "roshanKilled": null, "tormentorKilled": null, "undo": null, "mute": null, "draftRescan": null, "interactiveMode": null },
  "audio": { "masterVolume": 0, "muted": true } }
"@ | Set-Content -Encoding utf8 (Join-Path $app 'data\config\settings.json')

$ours = Join-Path $gsiDir 'gamestate_integration_watchtower.cfg'
# A stale copy of the runtime DLLs, as an older Watchtower version leaves in %TEMP%\.net\Watchtower.
$staleRuntime = Join-Path ([IO.Path]::GetTempPath()) (".net\Watchtower\uninstall-test-" + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Force $staleRuntime | Out-Null
Set-Content (Join-Path $staleRuntime 'wpfgfx_cor3.dll') 'stale'
$results = [ordered]@{}
try {
    $p = Start-Process (Join-Path $app 'Watchtower.exe') -PassThru
    $deadline = (Get-Date).AddSeconds(15)
    while (-not (Test-Path $ours) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 250 }
    $results['config installed on start'] = Test-Path $ours
    $p | Stop-Process -Force -Confirm:$false
    $p.WaitForExit(5000) | Out-Null
    Start-Sleep -Milliseconds 500

    $u = Start-Process (Join-Path $app 'Watchtower.exe') -ArgumentList '--uninstall', '--purge', '--quiet' -PassThru -Wait
    $results['uninstall exit code 0'] = $u.ExitCode -eq 0
    $results['our config removed'] = -not (Test-Path $ours)
    $results['other tool config kept'] = Test-Path (Join-Path $gsiDir 'gamestate_integration_othertool.cfg')
    $results['data folder deleted'] = -not (Test-Path (Join-Path $app 'data'))
    $results['exe and portable.txt kept'] = (Test-Path (Join-Path $app 'Watchtower.exe')) -and (Test-Path (Join-Path $app 'portable.txt'))
    $results['stale runtime copy deleted'] = -not (Test-Path $staleRuntime)
}
finally {
    Remove-Item $staleRuntime -Recurse -Force -Confirm:$false -ErrorAction SilentlyContinue
    Get-Process Watchtower -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$app*" } | Stop-Process -Force -Confirm:$false
    Start-Sleep -Milliseconds 500
    Remove-Item $work -Recurse -Force -Confirm:$false -ErrorAction SilentlyContinue
}

$results.GetEnumerator() | ForEach-Object { "{0,-28} {1}" -f $_.Key, $(if ($_.Value) { 'PASS' } else { 'FAIL' }) }
if ($results.Values -contains $false) { exit 1 }
