# Fair play & VAC safety

Watchtower is an **external** helper. It never touches the Dota 2 process. This document lists the rules and how the build enforces each one.

> **Honest limit.** Valve says it does not "support or condone the use of any third-party modifications" in matchmaking, and only Valve can guarantee anything. Watchtower avoids every technique Valve has enforced against: memory reading (2023 honeypot), enemy-player profiling and auto-pick (Overwolf/Overplus), and modified game files (2022). It only offers what Valve's own Dota Plus offers: hero suggestions based on the visible draft. Disable it for tournaments or leagues that ban all overlays.

## Rules

| # | Rule | Design |
|---|---|---|
| 1 | No reading or writing process memory | Never opens `dota2.exe`. Dota is found by its GSI heartbeat and window title, never through a process handle. No `Process.MainModule` or `.Modules` |
| 2 | No injection, hooks or drivers | No DLL injection or remote threads. No `SetWindowsHookEx` or `SetWinEventHook` (foreground changes are polled). Window capture only, never OBS-style "game capture" hooking. WPF's pen/touch component (`PenImc_cor3.dll`), the one part of the .NET runtime that can install a window hook, is left out of the exe and stylus support is switched off |
| 3 | No game file changes | Writes exactly one file into Dota's folder, `game/dota/cfg/gamestate_integration/gamestate_integration_watchtower.cfg`. Uninstall (tray → *Uninstall…*, or `Watchtower.exe --uninstall [--purge]`) removes it and leaves every other tool's cfg alone (checked by `eng/Test-Uninstall.ps1`). Never touches VPKs, `gameinfo.gi`, `autoexec`, `video.txt` (read-only) or Steam's `localconfig.vdf` |
| 4 | No packet sniffing | No raw sockets, pcap or WinDivert. The GSI listener binds to `127.0.0.1` only |
| 5 | No input automation | Never clicks, types, picks or bans. Hotkeys use `RegisterHotKey`, which only receives key presses |
| 6 | No player snooping | No Steam IDs, profiles, match histories or hero pools. Never reads `server_log.txt` or console logs. GSI identity fields are dropped at parse time and redacted from recordings. Downloads are aggregate hero statistics only: the network policy refuses every player, match, live-game or account endpoint and GraphQL field |
| 7 | Capture only during hero selection | A capture lease exists only while GSI reports `DOTA_GAMERULES_STATE_HERO_SELECTION`. It is revoked on any state change and expires after 5 s without a fresh payload. The capture service checks it again right before every copy and stops as soon as the mode changes. It also copies only while Dota is the active window, and only the top-bar strip (about 1864×152 px at 4K). Frames stay in memory, never on disk |
| 8 | External overlay only | Separate click-through, non-activating top-level windows. Nothing is drawn inside the game |
| 9 | No network traffic during a match | Meta data updates only when you press the button, and the button is disabled in-match. Every single request first checks the GSI mode, so an update that is running when a draft or match starts stops before its next request and changes nothing |
| 10 | No admin rights | The manifest says `asInvoker`. Watchtower never requests elevation |

## What Watchtower touches

| Location | Access | Why |
|---|---|---|
| Registry `HKCU\Software\Valve\Steam` → `SteamPath`, `HKLM\...\Valve\Steam` → `InstallPath` | read | Find Steam |
| `<Steam>\steamapps\libraryfolders.vdf`, `<library>\steamapps\appmanifest_570.acf` | read | Find the Dota 2 folder |
| `<Steam>\userdata\*\570\local\cfg\video.txt` (newest), else `<Dota>\game\dota\cfg\video.txt` | read | Display-mode hint only. The account folder name is never logged or stored |
| `<Dota>\game\dota\cfg\gamestate_integration\gamestate_integration_watchtower.cfg` | **write (the only file)** | GSI config. Other tools' `gamestate_integration_*.cfg` files are never touched |
| `%APPDATA%\Watchtower`, `%LOCALAPPDATA%\Watchtower` | read/write | Settings, logs, cache, optional redacted GSI recordings. `--purge` (or "also delete data" in tray → Uninstall) deletes exactly these two folders, or the `data` folder of a portable install |
| `%TEMP%\.net\Watchtower\<build>` | written by the .NET host | The single-file exe unpacks WPF's four native DLLs here (about 8 MB per version). `--purge` deletes the copies no running Watchtower uses |
| `127.0.0.1:47570` (TCP, configurable) | listen | Receives GSI. Loopback only, exclusive bind, auth token required |
| The desktop, top-bar strip only | read (copy), hero selection only | `GetDC(0)` (the **screen** DC, never a window's), `CreateCompatibleDC`, `CreateDIBSection`, `BitBlt`, then release. This is the same as a screenshot tool, and Dota's process and window are never touched. `PrintWindow`, `GetWindowDC` and `GetDCEx` are denylisted. Watchtower's own overlays are excluded from the copy (`WDA_EXCLUDEFROMCAPTURE`, verified by a test) |
| `%APPDATA%\Watchtower\roi-profiles.json` | read/write | Draft slot calibration per resolution |
| `https://api.opendota.com` | GET, on request, outside matches | Hero list, patch list, hero win rates per medal, hero-vs-hero matchups, lane roles. Paths are allowlisted (`MetaHttpPolicy`); `/players`, `/matches`, `/live`, `/search` and every other path are refused |
| `https://api.stratz.com/graphql` | POST, on request, outside matches, only with your token | GraphQL queries whose only root fields are `heroStats` / `constants`; any `player`, `match`, `steamAccount`, `live`, `guild`, `league` (and similar) field anywhere in a query is refused, as are mutations and introspection. Sends `User-Agent: STRATZ_API`, which STRATZ requires |
| `https://cdn.cloudflare.steamstatic.com` | GET, on request | Hero portraits (`/apps/dota2/images/dota_react/heroes/<hero>.png`) only |
| `%LOCALAPPDATA%\Watchtower\cache\meta` | read/write | Hero list, portraits, and one statistics file per patch and bracket (atomic writes, previous copy kept) |
| STRATZ token | stored encrypted | Windows DPAPI for the current user, in `settings.json`. Sent only to `api.stratz.com` (the policy refuses an `Authorization` header to any other host), never logged, never exported |
| Native calls, read-only | `FindWindowW`, `GetForegroundWindow`, `IsWindow`, `IsIconic`, `GetClientRect`, `ClientToScreen`, `GetWindowRect`, `GetWindowThreadProcessId`, `GetWindowLongPtrW`, `GetWindowDisplayAffinity` | Where Dota's game area is, whether it is active or minimised, and whether a window is Watchtower's own. Never opens the Dota process |
| Global hotkeys | `RegisterHotKey`, `UnregisterHotKey` | Registered to Watchtower's own hidden message-only window (ownership-checked). No keyboard hooks, no input sent. Windows delivers `WM_HOTKEY` for the exact combination only; every other key reaches Dota untouched. The default `Ctrl+Shift+F7…F12` combinations are not Dota binds. Plain keys (and Shift-only combinations) are refused so a hotkey can never swallow a Dota or chat key |
| Native calls, changes | `SetWindowLongPtrW`, `SetWindowPos`, `SetWindowDisplayAffinity` | **Watchtower's own overlay windows only.** `OverlayWindowInterop` checks ownership (`GetWindowThreadProcessId` == own PID) and throws for any other window, covered by `WindowOwnershipGuardTests`. `SetWindowPos` always uses `SWP_NOACTIVATE` |

Audio is Watchtower's own output only: it plays through Windows' audio engine (WASAPI, shared mode) and never touches Dota's audio. Spoken cues use voices built into Windows (System.Speech) and are rendered on this PC with no network access.

Never read: Dota's console logs, `server_log.txt`, or `cfg\latest_conduct_*.txt` (these contain account IDs).

GSI's `player` block includes your Steam ID and name. The parser never extracts them, and the optional recorder deletes them (plus the auth token) before writing to disk.

## How it is enforced

| Layer | What it checks | Where |
|---|---|---|
| **WT analyzer** (compile time, error) | `WT0001`: native call not on `eng/PInvokeAllowlist.txt`. `WT0002`: native call outside `Watchtower.Interop`. `WT0003`: entry point on the hard denylist (memory, injection, hooks, input, process enumeration, handle duplication, dynamic loading, drivers, packet capture, window capture), whatever the allowlist says. `WT0004`: allowlist missing, so everything fails closed. Covers `[DllImport]`, `[LibraryImport]`, extern local functions and generated code | `eng/analyzers/Watchtower.FairPlay.Analyzers` |
| **BannedApiAnalyzers** (compile time, `RS0030` error) | `Process.MainModule/Modules/Handle`, `Process.GetProcesses*`/`GetProcessById`, `SendKeys`, `NativeLibrary`, `Marshal.GetDelegateForFunctionPointer`, `SocketType.Raw`, `Socket.IOControl` | `eng/BannedSymbols.txt` |
| **Fail-closed build** | `CS8032` (analyzer failed to load) and `AD0001` (analyzer crashed) are errors, so the guardrails can't silently switch off | `Directory.Build.props` |
| **Binary metadata scan** (tests) | Re-checks every native import in every compiled `Watchtower*.dll`, without loading them, against the same rules | `tests/Watchtower.Guardrails.Tests` |
| **Package policy** (tests) | Direct packages must be on `eng/PackageAllowlist.txt` with central versions. The restored graph must contain no injection, hooking, memory, packet-capture or input-automation libraries | `tests/Watchtower.Guardrails.Tests` |
| **Negative builds** | Probes that use ReadProcessMemory, SendInput, SetWindowsHookEx, an unlisted P/Invoke, MainModule, GetProcessesByName, raw sockets, SendKeys or NativeLibrary must each **fail** the build with the expected ID, and the control must succeed | `eng/Test-Guardrails.ps1`, `tests/Guardrail.Probes` |
| **Runtime gates** | Window-changing calls refuse any window not owned by Watchtower (Issue 3). The draft capture lease (`ModeController`) exists only during `HERO_SELECTION`: it is revoked on any mode change and expires 5 s after the last hero-selection payload. It is used by `DraftCaptureService`, whose tests drive real GSI states: nothing is captured outside hero selection or for spectators; capture stops in under 1 s when hero selection ends; no copy is made after the lease ends, even mid-scan; and capture pauses while another window is active | `Watchtower.Interop`, `Watchtower.Gsi.Modes`, `Watchtower.Draft.Vision` |
| **Screen capture guard** (tests) | Every `GetDC` call passes 0 (the screen). Only `ScreenCapture.cs` uses the GDI copy. Window-DC and `PrintWindow` capture are denylisted. A real-screen test proves an overlay hidden from capture never appears in a copy | `ScreenCaptureGuardTests`, `ScreenCaptureTests` |
| **Overlay behaviour** (tests) | Real windows are created off-screen and checked: click-through, `NOACTIVATE`, tool window (no Alt+Tab), topmost, excluded from capture, and showing or moving them never changes the foreground window | `tests/Watchtower.App.Tests` |
| **Network policy** (runtime + tests) | Every HTTP request passes `FairPlayHttpHandler`: the GSI-mode gate (nothing during a draft or match), then `MetaHttpPolicy` (HTTPS:443, three hosts, allowlisted paths, GraphQL field check, token only to STRATZ). Redirects and cookies are off, so a response can't lead anywhere else. Requests are paced under each API's public rate limits. A metadata scan proves outbound HTTP types appear only in `Watchtower.Draft.Data`, sockets only in `Watchtower.Gsi`, and `HttpClient` is constructed in exactly one place | `src/Watchtower.Draft.Data/Http`, `NetworkPolicyTests`, `MetaHttpPolicyTests` |
| **Release audit** (every publish, fails it) | Reads the shipped single-file `Watchtower.exe` without running it and checks every embedded file. **Watchtower's own assemblies:** every native call is allowlisted, declared in `Watchtower.Interop` and not denylisted; outbound HTTP only in `Watchtower.Draft.Data`, sockets only in `Watchtower.Gsi`; `System.Diagnostics.Process` used only for its own process and for opening links. So no code path can open a handle to `dota2.exe`. **Microsoft's native code** (runtime host, WPF): every import is listed, each denylisted import must be explained (the runtime pausing its own threads for garbage collection, loading its own DLLs), and `PenImc` must be absent. **Clean machine:** .NET and WPF are inside the exe, and every DLL it loads is part of Windows. The report ships in the zip as `AUDIT.md` | `tools/Watchtower.Tools.Audit`, `publish.ps1` |
| **Release checks** (scripts) | `Test-Uninstall.ps1`: the cfg is installed, uninstall removes it, another tool's cfg stays, `--purge` deletes the data and the exe stays. `Test-CleanMachine.ps1`: the exe starts with every installed .NET hidden and loads no module from an installed .NET or a Visual C++ redistributable; `-Sandbox` opens it in Windows Sandbox (a fresh Windows 11). `Test-DotaHandles.ps1`: with Microsoft's Sysinternals Handle (you download it), lists the running Watchtower's handles while Dota runs and fails on any to `dota2.exe`. `Measure-Performance.ps1`: CPU and memory against the targets | `eng/` |

## Adding a native call

1. Declare it **only** in `src/Watchtower.Interop`, using `[LibraryImport]` where possible.
2. Add `module!EntryPoint  # reason` to `eng/PInvokeAllowlist.txt`. The reason must say which windows or objects it touches; only Watchtower's own windows, or read-only system or display queries, are acceptable.
3. Check it against the rules above. Denylisted APIs can't be added, because the analyzer ignores the allowlist for them.
4. `build.ps1` must pass, including the probes.

## Running the checks

```powershell
.\build.ps1                    # build + tests + guardrail probes
.\eng\Test-Guardrails.ps1      # probes only
.\publish.ps1                  # all of the above, then the exe, the release audit and the zip
.\eng\Test-Uninstall.ps1       # on the published exe, in a fake Dota folder
.\eng\Test-CleanMachine.ps1    # nothing installed needed (-Sandbox: Windows Sandbox)
.\eng\Test-DotaHandles.ps1 -HandleExe <path to handle64.exe>   # admin PowerShell, Dota and Watchtower running
```
