<#
.SYNOPSIS
  Checks that the published Watchtower.exe needs nothing installed (no .NET, no Visual C++ redistributable).
.DESCRIPTION
  1. Starts the exe in an isolated portable folder (port 47998, no GSI config written into Dota, hotkeys off,
     muted) with every installed .NET hidden from it: PATH holds only Windows' own folders and DOTNET_ROOT
     points to an empty folder. It must start, log its start line, stay running, and load no module from an
     installed .NET or a Visual C++ redistributable.
  2. With -Sandbox, it also writes a Windows Sandbox configuration that opens the exe in a brand-new,
     clean Windows 11 (the published folder is mapped read-only) and starts it, if Windows Sandbox is
     enabled. Enabling it is a Windows feature you turn on yourself (Windows 11 Pro: "Turn Windows features
     on or off" > Windows Sandbox, then restart).
.EXAMPLE
  .\eng\Test-CleanMachine.ps1
  .\eng\Test-CleanMachine.ps1 -Sandbox
#>
[CmdletBinding()]
param(
    [string]$Exe = (Join-Path $PSScriptRoot '..\artifacts\publish\win-x64\Watchtower.exe'),
    [int]$Port = 47998,
    [switch]$Sandbox
)
$ErrorActionPreference = 'Stop'
$Exe = (Resolve-Path $Exe).Path
$work = Join-Path ([IO.Path]::GetTempPath()) ("watchtower-clean-" + [Guid]::NewGuid().ToString('N').Substring(0, 8))
$emptyDotnet = Join-Path $work 'no-dotnet'
New-Item -ItemType Directory -Force (Join-Path $work 'data\config'), $emptyDotnet | Out-Null
Copy-Item $Exe $work
New-Item -ItemType File (Join-Path $work 'portable.txt') | Out-Null
@"
{ "gsi": { "port": $Port, "autoInstallConfig": false, "dotaPathOverride": "C:\\nonexistent-dota" },
  "hotkeys": { "roshanKilled": null, "tormentorKilled": null, "undo": null, "mute": null, "draftRescan": null, "interactiveMode": null },
  "audio": { "masterVolume": 0, "muted": true } }
"@ | Set-Content -Encoding utf8 (Join-Path $work 'data\config\settings.json')

$saved = @{}
foreach ($name in 'PATH', 'DOTNET_ROOT', 'DOTNET_ROOT(x86)', 'DOTNET_MULTILEVEL_LOOKUP') {
    $saved[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
}
$results = [ordered]@{}
$app = $null
try {
    $windows = $env:SystemRoot
    [Environment]::SetEnvironmentVariable('PATH', "$windows\System32;$windows;$windows\System32\Wbem", 'Process')
    [Environment]::SetEnvironmentVariable('DOTNET_ROOT', $emptyDotnet, 'Process')
    [Environment]::SetEnvironmentVariable('DOTNET_ROOT(x86)', $emptyDotnet, 'Process')
    [Environment]::SetEnvironmentVariable('DOTNET_MULTILEVEL_LOOKUP', '0', 'Process')
    $app = Start-Process (Join-Path $work 'Watchtower.exe') -PassThru
}
finally {
    foreach ($name in $saved.Keys) { [Environment]::SetEnvironmentVariable($name, $saved[$name], 'Process') }
}

try {
    $deadline = (Get-Date).AddSeconds(20)
    $started = $null
    while (-not $started -and -not $app.HasExited -and (Get-Date) -lt $deadline) {
        Start-Sleep -Milliseconds 500
        $log = Get-ChildItem (Join-Path $work 'data\logs') -Filter *.log -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($log) { $started = Get-Content $log.FullName | Where-Object { $_ -match ' started \(\.NET ' } | Select-Object -First 1 }
    }
    Start-Sleep -Seconds 5
    $results['starts and logs its start line'] = [bool]$started
    $results['still running after start-up'] = -not $app.HasExited

    $modules = if ($app.HasExited) { @() } else { (Get-Process -Id $app.Id).Modules | ForEach-Object { $_.FileName } }
    $installed = @($modules | Where-Object { $_ -match '\\dotnet\\(shared|host)\\' })
    $redist = @($modules | Where-Object { [IO.Path]::GetFileName($_) -match '^(msvcp|vcruntime|vcomp|concrt|vccorlib|mfc)\d' -and $_ -notmatch '_cor3\.dll$' })
    $results['no module from an installed .NET'] = $modules.Count -gt 0 -and $installed.Count -eq 0
    $results['no Visual C++ redistributable'] = $modules.Count -gt 0 -and $redist.Count -eq 0
    if ($started) { "  log: $started" }
    "  modules loaded: $($modules.Count); runtime from: $(($modules | Where-Object { $_ -match 'coreclr|wpfgfx' } | ForEach-Object { Split-Path $_ } | Select-Object -Unique) -join ', ')"
    foreach ($m in $installed + $redist) { "  unexpected: $m" }
    $errors = if ($log) { Get-Content $log.FullName | Where-Object { $_ -match '\[(ERR|CRT)\]' } } else { @() }
    $results['no errors in the log'] = @($errors).Count -eq 0
    foreach ($e in $errors) { "  log: $e" }
}
finally {
    if ($app -and -not $app.HasExited) { $app | Stop-Process -Force -Confirm:$false }
    Start-Sleep -Milliseconds 500
    Remove-Item $work -Recurse -Force -Confirm:$false -ErrorAction SilentlyContinue
}

$results.GetEnumerator() | ForEach-Object { "{0,-34} {1}" -f $_.Key, $(if ($_.Value) { 'PASS' } else { 'FAIL' }) }

if ($Sandbox) {
    $folder = Split-Path $Exe
    $wsbDir = Join-Path $PSScriptRoot '..\artifacts\sandbox'
    New-Item -ItemType Directory -Force $wsbDir | Out-Null
    $wsb = Join-Path (Resolve-Path $wsbDir) 'Watchtower-clean-Windows.wsb'
    @"
<Configuration>
  <VGpu>Disable</VGpu>
  <MappedFolders>
    <MappedFolder>
      <HostFolder>$([Security.SecurityElement]::Escape($folder))</HostFolder>
      <SandboxFolder>C:\Users\WDAGUtilityAccount\Desktop\Watchtower</SandboxFolder>
      <ReadOnly>true</ReadOnly>
    </MappedFolder>
  </MappedFolders>
  <LogonCommand>
    <Command>C:\Users\WDAGUtilityAccount\Desktop\Watchtower\Watchtower.exe</Command>
  </LogonCommand>
</Configuration>
"@ | Set-Content -Encoding utf8 $wsb
    "Windows Sandbox configuration: $wsb"
    if (Test-Path (Join-Path $env:SystemRoot 'System32\WindowsSandbox.exe')) {
        Start-Process $wsb
        'Windows Sandbox is starting; Watchtower opens in its tray (no Dota there, so it waits for the game).'
    }
    else {
        'Windows Sandbox is not enabled. To use it: "Turn Windows features on or off" > Windows Sandbox, restart, then open the .wsb file.'
    }
}

if ($results.Values -contains $false) { exit 1 }
