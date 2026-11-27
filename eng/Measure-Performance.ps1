<#
.SYNOPSIS
  Measures Watchtower's CPU and memory in tray, HUD and draft mode, on the published Release exe.
.DESCRIPTION
  Runs the exe in an isolated portable folder (its own settings, port 47999, no GSI config written into
  Dota, hotkeys off, muted), so it never interferes with a real Watchtower or Dota. For HUD and draft mode
  it starts a fake "Dota 2" window (tools/Watchtower.Tools.FakeDota) so the overlays really draw, and feeds
  synthetic game data with GsiReplay. Draft mode shows a draft screenshot in the fake window, so capture,
  recognition and scoring run for real. Prints CPU (% of one core and of the whole machine) and private
  memory, and compares them with the targets in docs/PLAN.md.
.EXAMPLE
  .\eng\Measure-Performance.ps1 -Mode Tray
  .\eng\Measure-Performance.ps1 -Mode Draft -MetaDir <meta cache with heroes.json, icons, data> -Screenshot draft.png
#>
[CmdletBinding()]
param(
    [ValidateSet('Tray', 'Hud', 'Draft')][string]$Mode = 'Tray',
    [int]$Seconds = 60,
    # .NET recompiles methods that ran 30 times with full optimisation; for code that runs once a second
    # (the HUD) that happens 30-50 s after start and shows up as a one-off CPU bump (measured 0.62 % in a
    # 30 s window starting at 20 s, against 0.16-0.29 % in 60 s windows). Measure the steady state after it.
    [int]$WarmupSeconds = 45,
    [string]$Exe = (Join-Path $PSScriptRoot '..\artifacts\publish\win-x64\Watchtower.exe'),
    [string]$MetaDir,
    [string]$Screenshot,
    [int]$Port = 47999,
    # Run HUD/draft logic without the fake Dota window (overlays stay hidden): isolates the drawing cost.
    [switch]$NoFakeWindow,
    # Saves a picture of the fake Dota window with the overlays (they are made visible to capture for this run only).
    [string]$Snapshot
)
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$Exe = Resolve-Path $Exe
$work = Join-Path ([IO.Path]::GetTempPath()) ("watchtower-perf-" + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Force (Join-Path $work 'data\config') | Out-Null
Copy-Item $Exe $work
New-Item -ItemType File (Join-Path $work 'portable.txt') | Out-Null
$token = -join ((1..32) | ForEach-Object { '{0:x}' -f (Get-Random -Maximum 16) })
@"
{
  "schemaVersion": 1,
  "gsi": { "port": $Port, "authToken": "$token", "autoInstallConfig": false, "dotaPathOverride": "C:\\nonexistent-dota" },
  "hotkeys": { "roshanKilled": null, "tormentorKilled": null, "undo": null, "mute": null, "draftRescan": null, "interactiveMode": null },
  "audio": { "masterVolume": 0, "muted": true },
  "overlay": { "onlyWhenDotaFocused": false, "hideFromScreenCapture": $(if ($Snapshot) { 'false' } else { 'true' }) },
  "draft": { "bracket": "All" }
}
"@ | Set-Content -Encoding utf8 (Join-Path $work 'data\config\settings.json')
if ($MetaDir) {
    Copy-Item $MetaDir (Join-Path $work 'data\cache\meta') -Recurse
}

$fake = $null
$replay = $null
$app = $null
try {
    if ($Mode -ne 'Tray' -and -not $NoFakeWindow) {
        $fakeExe = Join-Path $root 'tools\Watchtower.Tools.FakeDota\bin\Release\net10.0-windows\FakeDota.exe'
        if (-not (Test-Path $fakeExe)) { throw "Build tools\Watchtower.Tools.FakeDota in Release first." }
        $fakeArgs = @('--seconds', ($WarmupSeconds + $Seconds + 30))
        if ($Screenshot) { $fakeArgs += @('--image', (Resolve-Path $Screenshot)) }
        $fake = Start-Process $fakeExe -ArgumentList $fakeArgs -PassThru
        Start-Sleep -Seconds 2
    }

    $app = Start-Process (Join-Path $work 'Watchtower.exe') -PassThru
    Start-Sleep -Seconds 3
    if ($Mode -ne 'Tray') {
        $replayExe = Join-Path $root 'tools\Watchtower.Tools.GsiReplay\bin\Release\net10.0-windows\GsiReplay.exe'
        if (-not (Test-Path $replayExe)) { throw "Build tools\Watchtower.Tools.GsiReplay in Release first." }
        $replayArgs = @('synthetic', '--port', $Port, '--token', $token, '--speed', '1')
        if ($Mode -eq 'Draft') { $replayArgs += @('--draft-seconds', ($WarmupSeconds + $Seconds + 20)) }
        else { $replayArgs += @('--draft-seconds', '2', '--minutes', '30') }
        $replay = Start-Process $replayExe -ArgumentList $replayArgs -PassThru -WindowStyle Hidden
    }

    Start-Sleep -Seconds $WarmupSeconds
    if ($Snapshot -and $fake) {
        Add-Type -AssemblyName System.Drawing
        $shot = New-Object System.Drawing.Bitmap 1920, 1080
        $g = [System.Drawing.Graphics]::FromImage($shot)
        $g.CopyFromScreen(0, 0, 0, 0, $shot.Size)
        $g.Dispose()
        $shot.Save($Snapshot, [System.Drawing.Imaging.ImageFormat]::Png)
        $shot.Dispose()
    }
    $app.Refresh()
    $cpuStart = $app.TotalProcessorTime
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $peakPrivate = 0L
    $samples = New-Object System.Collections.Generic.List[double]
    while ($clock.Elapsed.TotalSeconds -lt $Seconds) {
        Start-Sleep -Milliseconds 500
        $app.Refresh()
        $samples.Add($app.PrivateMemorySize64 / 1MB)
        $peakPrivate = [Math]::Max($peakPrivate, $app.PrivateMemorySize64)
    }

    $app.Refresh()
    $cpu = ($app.TotalProcessorTime - $cpuStart).TotalMilliseconds / $clock.Elapsed.TotalMilliseconds * 100
    $cores = [Environment]::ProcessorCount
    $private = ($samples | Measure-Object -Average).Average
    $targets = @{ Tray = @(0.2, 60); Hud = @(0.5, 90); Draft = @(3, 150) }
    $cpuTarget, $memTarget = $targets[$Mode]
    $ok = ($cpu -lt $cpuTarget) -and ($peakPrivate / 1MB -lt $memTarget)
    "{0,-5}  CPU {1,6:N2} % of one core ({2:N3} % of {3} logical CPUs)   private memory avg {4,6:N1} MB, peak {5,6:N1} MB, working set {6,6:N1} MB   target < {7} % / < {8} MB   {9}" -f `
        $Mode, $cpu, ($cpu / $cores), $cores, $private, ($peakPrivate / 1MB), ($app.WorkingSet64 / 1MB), $cpuTarget, $memTarget, $(if ($ok) { 'PASS' } else { 'FAIL' })
    $log = Get-ChildItem (Join-Path $work 'data\logs') -Filter *.log -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($log) {
        Get-Content $log.FullName | Where-Object { $_ -match 'Draft capture|Draft scoring ready|portraits ready|Overlay mode|\[ERR\]|\[CRT\]' } | Select-Object -Last 8 | ForEach-Object { "  log: $_" }
    }
}
finally {
    foreach ($p in @($replay, $app, $fake)) {
        if ($p -and -not $p.HasExited) { $p | Stop-Process -Force -Confirm:$false }
    }

    Start-Sleep -Milliseconds 500
    Remove-Item $work -Recurse -Force -Confirm:$false -ErrorAction SilentlyContinue
}
