# Changelog

## 0.2.0 — Draft assistant (2026-11-27)

Adds the ranked draft counter-pick assistant to the Timer HUD, and the release audit.

**Download:** `Watchtower-0.2.0-win-x64.zip` (built with `.\publish.ps1`). It holds one `Watchtower.exe` (no .NET or other install needed), `README.txt`, and `AUDIT.md`, the release audit of that exact exe.

### Packaging, performance and fair-play audit (Issue 13)

- **Lighter and quieter:**
  - Idle memory is down from 71 to 45 MB: overlays are drawn on the CPU (software rendering), so Direct3D is never loaded.
  - HUD CPU is down from 0.88 % to 0.16–0.31 % of one core: dynamic PGO is off, and the HUD redraws once per game-clock second.
- **Measured on the published exe** (Windows 11, 4K at 125 %):

  | Mode | CPU (one core) | Private memory | Target |
  |---|---|---|---|
  | Tray | 0.00–0.15 % | 45 MB | ~0 %, < 60 MB |
  | HUD | 0.16–0.31 % | 75–77 MB | < 0.5 %, < 90 MB |
  | Draft | 0.57–1.0 % | 98 MB (peak 104) | < 3 %, < 150 MB |
- **Release audit on every publish** (`tools/Watchtower.Tools.Audit`; a failure stops the publish). It reads the shipped exe without running it:
  - **Watchtower's own code:** native calls are allowlisted; HTTP only in the data library; sockets only in the GSI listener; no API that can open another process.
  - **Microsoft's native runtime code:** every import is listed, and each one on Watchtower's denylist must be explained.
  - **Nothing to install:** .NET is inside the exe, and every DLL it loads is part of Windows.
- **WPF's pen/touch component is gone.** `PenImc_cor3.dll` was the only part of the runtime that can set a window hook. It is no longer shipped, and stylus support is switched off.
- **Uninstall:**
  - Tray → *Uninstall…*, or `Watchtower.exe --uninstall [--purge] [--quiet]`.
  - It removes the GSI file from Dota 2 and never touches other tools' files.
  - `--purge` also deletes Watchtower's settings and data, plus old copies of the runtime DLLs in `%TEMP%\.net\Watchtower`.
- **Release check scripts:**
  - `Measure-Performance.ps1`: runs the exe against a fake Dota window that shows a draft image.
  - `Test-Uninstall.ps1`.
  - `Test-CleanMachine.ps1`: hides every installed .NET; `-Sandbox` uses Windows Sandbox.
  - `Test-DotaHandles.ps1`: needs Microsoft's Sysinternals Handle, which you download.
- **Denylist:** `DuplicateHandle` and `NtDuplicateObject` added.
- **Tests:** 615 automated tests (one optional) and 10 negative build probes pass.
- **Left to you:**
  - The live handle check while Dota runs.
  - A run in Windows Sandbox.
  - Real draft screenshots, to confirm slot positions, hover look and panel placement.
  - A STRATZ token test.

### Draft panel (Issue 12)

- **The draft assistant is complete.** During hero selection, the panel shows:
  - your allies (with their likely positions) and the enemies, as portraits;
  - for each position, the top 3–5 heroes with a reason badge;
  - for taken positions, who took them.
  - Badges are green for advantages, amber for warnings and grey for information.
- **Fast:** scans every second, plus a confirmation scan right after a first match. In the end-to-end test, picks reached the panel in 0.5–1.1 s (target ≤ 1.5 s).
- **Your way:**
  - 3–5 suggestions per position, and a compact view (open positions, or only the pinned positions you play).
  - Favorite heroes per position: prioritised (small bonus) or only highlighted. A favorite outside the top rows still gets its own row.
- **Interactive mode** (`Ctrl+Shift+F7`) makes the panel's Compact and pin buttons clickable during the draft. It never takes focus and turns itself off when hero selection ends.
- **Placement check:** the calibration window can draw the real panel on a draft screenshot, so you can see what it covers at your resolution.
- **Under the hood:** `DraftPipeline` connects capture → recognition → scoring. The assistant builds its scoring model in the background on the first scan of a draft, and rebuilds it when the bracket or data changes.
- **Tests:** 610 automated tests pass (one optional), including a full end-to-end draft at the real scan interval and real overlay windows (content, interactive mode without focus, placement clear of the top bar at 1080p, 1440p, 4K and 21:9), plus 10 negative build probes.
- **Known limits:**
  - The panel's placement relative to the hero grid and Pick button, the slot positions and the hover look all still need checking on real draft screenshots.
  - With OpenDota data only, counters are weak; the panel says so.

### Portrait matcher (Issue 11)

- **Pick recognition:** each slot of the draft top bar is compared with the hero portraits downloaded with the meta data.
  - A shortlist comes from a coarse comparison, then normalised cross-correlation on brightness and colour runs with a ±3 px search.
  - A pick needs a clear winner whose brightness and colour match the portrait, and two matching scans in a row. Once locked, a pick stays for the draft.
  - Dimmed or greyed portraits (hovers) and empty slots are never counted. Unchanged slots reuse their last result.
- **Your own hero comes from GSI.** Picks are split into allies and enemies by your team.
- **The draft panel shows the recognised allies and enemies**, and a slot-box health warning: portraits missing, boxes off by N px (with the direction), or nothing recognised.
- **Managed PNG reader/writer**, so recognition needs no imaging package.
- **`PortraitBench` developer tool** (`tools\Watchtower.Tools.PortraitBench`):
  - `synthetic` scores the matcher on slots rendered from all downloaded portraits.
  - `extract` cuts the ten slots out of a draft screenshot.
  - `eval` scores a labelled folder of real slots.
- **Measured** on all 127 real portraits rendered at 1080p, 1440p and 4K slot sizes:
  - With offsets up to ±3 px: 100 % locked within 2 scans.
  - **Zero** wrong matches. No hovered or empty slot was ever accepted.
  - About 1.5 ms per slot.
- **Tests:** 596 tests pass (one optional real-portrait test runs when `WATCHTOWER_META_DIR` is set), plus 10 negative build probes.
- **Known limit:** real draft portraits may differ from the CDN portraits (crop, effects, how hovers look). The thresholds are tuned on synthetic slots until real labelled screenshots are evaluated.

### Draft capture (Issue 10)

- **Top-bar capture during hero selection:** about once every 1.2 s, Watchtower copies the strip with the ten hero portraits from the desktop, like a screenshot tool, and cuts out each slot (for the portrait matcher in Issue 11).
  - It runs only under the GSI capture lease, checked again right before every copy.
  - It runs only while Dota 2 is the active window.
  - It stops in under 1 s when hero selection ends. Frames stay in memory.
  - It uses GDI from the screen DC instead of Windows.Graphics.Capture: no extra packages, and no yellow capture border around Dota.
- **Slot layout:** five numbers in 1080p reference pixels plus a sideways shift, centred and scaled by screen height, so 21:9 and 32:9 work too.
- **Calibration window** (tray → *Calibrate draft slots…*, or Settings → Draft data). Load a draft screenshot or the last live scan, line the boxes up with zoom, arrow keys and per-slot previews, then save for that resolution (`roi-profiles.json`; same-aspect resolutions reuse it).
- **Draft rescan hotkey** (`Ctrl+Shift+F8`) scans at once. The draft panel shows what the capture is doing, or why it is paused (another window active, Dota minimised, exclusive fullscreen).
- **Fair-play guards:**
  - `GetDC` is only ever called for the screen. `PrintWindow`, `GetWindowDC` and `GetDCEx` are on the hard denylist.
  - A real-screen test proves Watchtower's overlays never appear in a copy.
- **Measured (4K, Windows 11):** one copy of the 1864×152 px strip takes 8 ms and 0.8 ms of CPU. A full scan, including cutting and hashing the slots, takes about 7 ms of CPU, or 0.6 % of one core at one scan per 1.2 s (the budget is 3 %).
- **Known limit:** the default slot positions are provisional until checked on real draft screenshots.

### Scoring engine (Issue 9)

- **Counter-pick scoring** (`Watchtower.Draft.Scoring`) gives the top 5 heroes for each of the five positions from the heroes on the draft screen. The score combines position win rate, advantage against revealed enemies, synergy with allies, favorites and a blind-pick risk, all in log-odds and shrunk for small samples.
- **Matchups are measured against each hero's own average** in the matchup sample, leaving out the pair itself. That makes OpenDota's separate matchup sample usable; it is still weighted down and flagged low-confidence.
- **Ally positions** are worked out from position shares, so suggestions show which positions are still open.
- **Blind mode** when no enemy is known: "Safe blind pick" favors heroes that the still-available enemy heroes counter least.
- **Badges** such as `+3.4% vs Axe, Huskar` and `Safe blind pick · 53.2% WR`, with the same number format on every Windows locale.
- **Picked and banned heroes are never suggested**, checked over 500 random drafts. Messy input (duplicates, unknown heroes, more than five per team) is cleaned up.
- **`DraftCli` developer tool** (`tools\Watchtower.Tools.DraftCli`) scores a typed draft against the downloaded data; `--explain` shows every term and `bench` times random drafts.
- **Better OpenDota positions** (Issue 8 data): median GPM from OpenDota benchmarks now tells supports from cores (Elder Titan was treated as a carry), and small lane samples are shrunk (Visage showed 65 % mid from 59 games). Lane and GPM profiles are cached per patch, so only the first OpenDota update of a patch takes about 11 minutes; later ones take about 3.
- **Measured (live OpenDota data, Divine – Immortal):** model build ≈6 ms; scoring all five positions 0.22 ms median, 0.33 ms at the 99th percentile over 2,000 random drafts (target < 5 ms). A first OpenDota update of the patch took 511 requests in 11 minutes; a repeat took 130 requests in 2.7 minutes. 513 automated tests and 10 negative build probes pass.

### Draft data (Issue 8)

- **Hero statistics download:** "Update patch & meta data" in the tray and in Settings → Draft data.
  - **OpenDota** (no account): win rates per medal, hero-vs-hero matchups and lane roles. One update covers every bracket, takes about 6½ minutes, and positions are estimated from lanes. Matchups come from OpenDota's smaller, higher-level parsed-match sample, not your bracket.
  - Stays under OpenDota's free limit (48 requests a minute) and waits a full minute if the allowance runs low or a request is refused.
  - **STRATZ** (your own free token): position win rates and vs/with numbers per bracket. Falls back to OpenDota with the reason if STRATZ fails.
  - Hero portraits from Valve's CDN (templates for the portrait matcher).
- **Offline cache** in `cache\meta\<patch>\<bracket>.json`: atomic writes, the previous copy is kept ("Use the previous data"), damaged files fall back automatically, and the newest three patches are kept. A full dataset loads in well under 200 ms.
- **Never during a match:** every request checks the GSI mode first; an update stops, changing nothing, if a draft or match starts.
- **Network fair-play policy:** HTTPS to three hosts only, allowlisted hero-statistics paths, STRATZ queries checked field by field (no player, match or account data), token sent only to STRATZ, no redirects or cookies. A binary scan proves HTTP exists only in the data library.
- **STRATZ token** stored with Windows DPAPI (current user); never logged or exported.
- **Patch hint:** when Dota reports a new client version over GSI, a notice (after the match) suggests updating.
- **Settings → Draft data:** bracket, data status and age, load time, update / cancel / roll back, and the token (save, test, remove).
- **`MetaSync` developer tool** (`tools\Watchtower.Tools.MetaSync`) to run and inspect an update in a separate folder.
- **Measured (live, OpenDota, Settings → Update):** 384 requests in 6½ minutes with one rate-limit pause; five bracket files of ~190 KB and 127 portraits (8.5 MB); a dataset loads in 6–8 ms (49 ms on the first, cold load). 474 automated tests and 10 negative build probes pass.

## 0.1.0 — Timer HUD (2026-11-27)

The first usable release: a click-through timer HUD with sound alerts for Dota 2, fed only by Valve's Game State Integration.

**Download:** `Watchtower-0.1.0-win-x64.zip` (built with `.\publish.ps1`). It contains a single `Watchtower.exe`, so no .NET install is needed. Unzip it anywhere and run it. Add an empty `portable.txt` next to the exe to keep all settings in that folder.

### Features
- **Automatic modes from GSI:**
  - Draft panel during hero selection (placeholder until the draft assistant ships).
  - Timer HUD from strategy time to the end of the match.
  - Hidden in menus.
- **Timer HUD:**
  - Bounty, Water, Power, Wisdom, Lotus, Stack and Pull, using patch 7.42 defaults.
  - Tormentor and Roshan rows with side/pit by day/night.
  - Interpolated clock: pause-aware, follows Turbo.
- **Roshan / Tormentor tracking (hotkeys):**
  - Roshan's shrinking 7.42 respawn window and Aegis timer.
  - Tormentor respawn, plus undo.
  - Roshan kills are also picked up from game data when Dota reports them.
- **Sound alerts:**
  - Chime plus spoken cue, 60/30/10 s before each spawn. Simultaneous spawns are merged ("Power and Lotus in 30 seconds").
  - Offline Windows voice; custom .wav/.mp3/.ogg sounds.
  - Selectable output device with automatic fallback when unplugged; mute.
- **Settings:** status, timer editor, overlay size/opacity, hotkey recorder, audio, export/import/reset.
- **Fair play by construction:**
  - The build fails on process-memory, hook, injection, input-automation, packet-capture or unlisted Windows calls.
  - Window changes are refused for any window Watchtower does not own.
  - See `docs/FAIR_PLAY.md`.

### Measured (this release, Windows 11, 4K at 125 %)
- **Disk:** `Watchtower.exe` 150.6 MB (uncompressed on purpose; zip 61.9 MB).
- **Idle in the tray:** 0.08 % CPU, 71 MB private memory. The plan targets < 60 MB; that's for the performance pass in Issue 13.
- **Tests:** 362 automated tests and 10 negative build probes pass.

### Known limits
- The draft assistant is not in this release; it arrives in Issues 8–12.
- Roshan-pit / Tormentor-side mapping (day = top / Radiant) and the Turbo Roshan values are unconfirmed defaults; adjust them in `timers.jsonc` if a game shows otherwise.
- Dota 2 must run in **Borderless Window** for overlays to show, with `-gamestateintegration` in its launch options.
