<#
.SYNOPSIS
  Starts the published exe in an isolated portable folder with debug logging and prints the
  "Memory after <stage>" lines it logs during startup (to find what uses memory).
#>
param(
    [string]$Exe = (Join-Path $PSScriptRoot '..\artifacts\publish\win-x64\Watchtower.exe'),
    [int]$Seconds = 17,
    [hashtable]$Environment = @{}
)
$ErrorActionPreference = 'Stop'
$work = Join-Path ([IO.Path]::GetTempPath()) ("watchtower-mem-" + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Force (Join-Path $work 'data\config') | Out-Null
Copy-Item (Resolve-Path $Exe) $work
New-Item -ItemType File (Join-Path $work 'portable.txt') | Out-Null
'{ "gsi": { "port": 47998, "autoInstallConfig": false, "dotaPathOverride": "C:\\nonexistent-dota" }, "hotkeys": { "roshanKilled": null, "tormentorKilled": null, "undo": null, "mute": null, "draftRescan": null, "interactiveMode": null }, "audio": { "masterVolume": 0, "muted": true }, "diagnostics": { "logLevel": "Debug" } }' |
    Set-Content -Encoding utf8 (Join-Path $work 'data\config\settings.json')
foreach ($key in $Environment.Keys) { Set-Item "env:$key" $Environment[$key] }
$app = Start-Process (Join-Path $work 'Watchtower.exe') -PassThru
foreach ($key in $Environment.Keys) { Remove-Item "env:$key" }
try {
    Start-Sleep -Seconds $Seconds
    $log = Get-ChildItem (Join-Path $work 'data\logs') -Filter *.log | Select-Object -First 1
    Get-Content $log.FullName | Select-String 'Memory after' | ForEach-Object { $_.Line -replace '^.*Memory after ', '' }
}
finally {
    $app | Stop-Process -Force -Confirm:$false -ErrorAction SilentlyContinue
    $app.WaitForExit(5000) | Out-Null
    Start-Sleep -Milliseconds 500
    Remove-Item $work -Recurse -Force -Confirm:$false -ErrorAction SilentlyContinue
}
