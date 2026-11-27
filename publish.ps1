<#
.SYNOPSIS
  Builds the portable release: one self-contained Watchtower.exe (no .NET install needed) plus a zip.
.DESCRIPTION
  Output:
    artifacts\publish\win-x64\Watchtower.exe
    artifacts\Watchtower-<version>-win-x64.zip   (Watchtower.exe + README.txt + AUDIT.md)
  Runs the full build and tests first unless -SkipChecks is given. Always runs the release audit
  (tools\Watchtower.Tools.Audit) on the exe it built, and fails if the audit fails.

  The exe is NOT compressed on purpose: a compressed single-file app unpacks its assemblies into RAM
  (measured: 173 MB vs 72 MB private memory at idle). The zip compresses it for download instead.
  -FrameworkDependent builds a ~3 MB exe that needs the .NET 10 Desktop Runtime installed.
.EXAMPLE
  .\publish.ps1
  .\publish.ps1 -FrameworkDependent
#>
[CmdletBinding()]
param(
    [switch]$SkipChecks,
    [switch]$FrameworkDependent
)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$runtime = 'win-x64'
$project = Join-Path $root 'src\Watchtower.App\Watchtower.App.csproj'
$out = Join-Path $root "artifacts\publish\$runtime"

if (-not $SkipChecks) {
    & (Join-Path $root 'build.ps1') -Configuration Release
    if ($LASTEXITCODE -ne 0) { throw 'build.ps1 failed; not publishing.' }
}

$version = ([xml](Get-Content (Join-Path $root 'Directory.Build.props'))).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
$flavour = if ($FrameworkDependent) { 'framework-dependent' } else { 'self-contained' }
$suffix = if ($FrameworkDependent) { '-fd' } else { '' }
if ($FrameworkDependent) { $out = "$out$suffix" }
Write-Host "==> Publishing Watchtower $version ($runtime, single file, $flavour)" -ForegroundColor Cyan
if (Test-Path $out) { Remove-Item $out -Recurse -Force }

dotnet publish $project -c Release -r $runtime --self-contained (-not $FrameworkDependent) --nologo `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=false `
    -p:DebugType=None `
    -p:SatelliteResourceLanguages=en `
    -o $out
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }

$exe = Join-Path $out 'Watchtower.exe'
$readme = Join-Path $out 'README.txt'
@"
Watchtower $version - Dota 2 timer HUD, alerts and draft counter-pick assistant (portable)

1. Run Watchtower.exe. It lives in the system tray (eye icon). Nothing else to install.
2. Add -gamestateintegration to Dota 2's launch options (Steam > Dota 2 > Properties > Launch Options).
3. Set Dota 2 to Borderless Window, then (re)start Dota 2.
4. For the draft assistant: tray > "Update patch && meta data" once (needs internet; works offline after).

Settings: left-click the tray icon. Timers: %APPDATA%\Watchtower\timers.jsonc
For a fully portable install, create an empty file named portable.txt next to Watchtower.exe.
Uninstall: tray > Uninstall... (or Watchtower.exe --uninstall [--purge]) removes the file Watchtower put
in Dota 2's cfg folder (and with --purge its settings and data); then delete Watchtower.exe.

Fair play: Watchtower only uses Valve's Game State Integration and, during the draft, a screenshot of the
hero portraits on your screen. It never opens or touches the Dota 2 process, its files or your inputs,
and never looks up other players. AUDIT.md lists what the release audit checked in this exact exe.
"@ | Set-Content -Path $readme -Encoding utf8

# Release audit of the exe just built (fair-play rules, runtime imports, nothing to install); fails the publish.
$auditProject = Join-Path $root 'tools\Watchtower.Tools.Audit\Watchtower.Tools.Audit.csproj'
dotnet build $auditProject -c Release --nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'Building the audit tool failed' }
$audit = Join-Path $out 'AUDIT.md'
& (Join-Path $root 'tools\Watchtower.Tools.Audit\bin\Release\net10.0\WatchtowerAudit.exe') $exe --report $audit | Select-String -Pattern '^- (PASS|FAIL)|^## Result' | ForEach-Object { "    $($_.Line)" }
if ($LASTEXITCODE -ne 0) { throw "The release audit failed; see $audit" }

$zip = Join-Path $root "artifacts\Watchtower-$version-$runtime$suffix.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path $exe, $readme, $audit -DestinationPath $zip

$exeMb = (Get-Item $exe).Length / 1MB
$zipMb = (Get-Item $zip).Length / 1MB
$hash = (Get-FileHash $exe -Algorithm SHA256).Hash
Write-Host ("==> {0} ({1:N1} MB)" -f $exe, $exeMb) -ForegroundColor Green
Write-Host ("==> {0} ({1:N1} MB)" -f $zip, $zipMb) -ForegroundColor Green
Write-Host "    SHA-256 Watchtower.exe: $hash"
