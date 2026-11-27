# Watchtower: Architecture & Implementation Plan

A standalone Windows overlay for Dota 2 with two automatic modes, driven by Valve's Game State Integration (GSI):

1. **Ranked draft counter-pick assistant**, active during hero selection.
2. **Objective and rune timer HUD**, active during the match.

Inspired by [Dota-Timekeeper](https://github.com/rajat10cube/Dota-Timekeeper) (AGPL-3.0), but written from scratch. No code is copied from it.

**Workflow rule:** each issue is implemented, summarised, and approved before the next one starts.

## Status

| Issue | Title | Status |
|---|---|---|
| 1 | Scaffold and fair-play guardrails | ✅ Done |
| 2 | GSI integration | ✅ Done (real bot-match recording pending) |
| 3 | Mode controller and overlay framework | ✅ Done |
| 4 | Timer engine, config and HUD | ✅ Done |
| 5 | Roshan/Tormentor tracking and rebindable hotkeys | ✅ Done |
| 6 | Audio manager (incl. output-device selection) | ✅ Done |
| 7 | Settings window → **v0.1 Timer HUD release** | ✅ Done (v0.1.0) |
| 8 | Meta data pipeline | ✅ Done (STRATZ sync awaits your token test) |
| 9 | Counter-pick scoring engine | ✅ Done |
| 10 | Draft capture service and ROI calibration | ✅ Done (slot defaults need your draft screenshots) |
| 11 | Portrait matcher | ✅ Done (thresholds to confirm on your draft screenshots) |
| 12 | Draft overlay UI and end-to-end test | ✅ Done (placement to check on your draft screenshot) |
| 13 | Packaging, performance and fair-play audit → **v0.2.0** | ✅ Done (live handle check and Windows Sandbox run are yours to do) |

---

## 0. What the research says is actually bannable

The research was done on 26 Nov 2026. Full sources are at the end, and rules and enforcement are in [FAIR_PLAY.md](FAIR_PLAY.md).

| Event | What was punished | Consequence for Watchtower |
|---|---|---|
| Feb 2023 honeypot: 40,000+ accounts banned | Software that read the client's internal memory | We never open the Dota process |
| Feb 2023 draft-privacy patch (profiles hidden until the draft ends) | Overwolf/Overplus apps that looked up enemy players | No player lookups; heroes on screen only |
| Overplus (2024): reported bans | Player-data scraping plus auto-pick (input automation) | No input automation |
| Jan 2022 mod lockdown | Modified VPKs and game files | We write only one GSI cfg, in the folder Valve designates |

Valve sells hero-pick suggestions itself (Dota Plus), and GSI is Valve's own channel for third-party tools (SteelSeries etc.).

Valve says it does not "support or condone the use of any third-party modifications" in matchmaking. No one but Valve can give an absolute guarantee. The design avoids every technique Valve has ever enforced against, and each rule is enforced by the build.

## 1. Tech stack

| Concern | Choice |
|---|---|
| Runtime | C# / .NET 10 LTS (SDK pinned in `global.json`) |
| UI | WPF; the tray icon uses the in-box WinForms `NotifyIcon` |
| GSI server | Minimal HTTP/1.1 on a `TcpListener` bound to `127.0.0.1`. No admin rights, no ASP.NET |
| Capture | GDI `BitBlt` of the top-bar strip from the **screen** DC (desktop copy, like a screenshot tool), about every 1.2 s during hero selection. Changed in Issue 10 from Windows.Graphics.Capture: no extra packages or Direct3D, no yellow capture border around Dota, and the strip is tiny (1864×152 px at 4K, 8 ms, under 1 % CPU). Needs Borderless Window, which overlays need anyway |
| Matching | Own SIMD normalized cross-correlation + dHash + HSV histogram; OpenCvSharp4 can be plugged in |
| Audio | NAudio (+ NAudio.Vorbis); WASAPI with a selectable output device |
| Voice cues | Windows offline speech synthesis, rendered locally on first run and cached; procedural chimes |
| Config | System.Text.Json (source-generated), JSON with comments, plus a JSON Schema |
| Secrets | DPAPI (current user) |
| Tests | xUnit v3 on Microsoft.Testing.Platform |
| Packaging | Single-file self-contained exe (portable) or a framework-dependent build; optional installer |

**Performance targets**, measured in Issue 13 on the published exe (CPU as % of one core, private memory):
- Tray: ~0% CPU, < 60 MB. **Measured 0.00–0.15 %, 45 MB.**
- HUD: < 0.5% CPU, < 90 MB. **Measured 0.16–0.31 %, 75–77 MB.**
- Draft: < 3% CPU, < 150 MB. **Measured 0.57–1.0 %, 98 MB (peak 104).**

**Issue 1 measurement** (tray only, Debug build): 0.00% CPU over 10 s, 17.6 MB private memory, 66 MB working set (mostly shared WPF/WinForms framework pages).

## 2. Fair-play checklist

See [FAIR_PLAY.md](FAIR_PLAY.md) for the rules and how each one is enforced.

## 3. Architecture

```
 Dota 2 (never touched)
   │ GSI HTTP POST (official)                 ▲ pixels only, HERO_SELECTION only
   ▼                                          │
 GsiListener(127.0.0.1) → GameStateStore → ModeController ─┬→ TimerEngine → AlertScheduler → AudioManager
                                              │            │       └────────→ HudOverlay
                                              │            └→ DraftSession ← CaptureService(lease) ← RoiModel
                                              │                   │   └ PortraitMatcher
                                              │                   └→ ScoringEngine ← MetaDataset(disk) ← DataSync (manual)
                                              │                         └→ DraftOverlay
 HotkeyManager (RegisterHotKey) → Roshan/Tormentor state · rescan · mute · interactive toggle
 Tray → Settings · Unlock/Reposition · Calibrate · Update Meta Data · Quit
```

**How the game state picks the mode:**

| GSI `map.game_state` | Mode | Capture |
|---|---|---|
| `HERO_SELECTION` | Draft overlay | On (lease) |
| `STRATEGY_TIME`, `TEAM_SHOWCASE`, `WAIT_FOR_MAP_TO_LOAD`, `PRE_GAME`, `GAME_IN_PROGRESS` | Timer HUD | Off, revoked immediately |
| `POST_GAME`, no `map` block, no payload for 2 heartbeats, menus | Hidden | Off |

### Repository layout

```
Watchtower.slnx · Directory.Build.props · Directory.Packages.props · global.json · build.ps1
docs/   PLAN.md · FAIR_PLAY.md
eng/    BannedSymbols.txt · PInvokeAllowlist.txt · PackageAllowlist.txt · Test-Guardrails.ps1
        analyzers/Watchtower.FairPlay.Analyzers   (WT0001-WT0004 compile-time guard)
        tools/New-AppIcon.ps1
src/    Watchtower.App            WPF host: tray, composition root, PerMonitorV2 manifest
        Watchtower.Core           Pure domain: settings, paths, logging, fair-play summary
        Watchtower.Interop        The ONLY project allowed to declare native calls
        Watchtower.Gsi            Steam discovery, cfg writer, loopback server, parser, ModeController
        Watchtower.Timers         Schedules, Roshan/Tormentor state machines, AlertScheduler
        Watchtower.Audio          Device selection, cue queue, chimes, offline voice cues
        Watchtower.Draft.Data     STRATZ / OpenDota sync and dataset cache
        Watchtower.Draft.Scoring  Pure scoring engine
        Watchtower.Draft.Vision   Capture lease, WGC, ROI model, PortraitMatcher
tests/  Watchtower.Core.Tests · Watchtower.Guardrails.Tests · Watchtower.FairPlay.Analyzers.Tests
        Guardrail.Probes (negative builds, outside the solution)
```

### Key mechanisms

- **GSI config:**
  - The auth token is random.
  - Only `provider, map, player, hero, draft, events` are requested.
  - Settings: `throttle 0.1`, `heartbeat 5`, default port `127.0.0.1:47570`.
  - Dota must be restarted once after installing the cfg.
- **Clock:** advanced locally between payloads and re-synced on every payload. It freezes while paused and handles the negative pre-game countdown. The HUD redraws at 1 Hz.
- **Turbo:** GSI has no game-mode field, so Turbo is a tray toggle that switches each timer to its `turbo` values.
- **Roshan in 7.42:** the patch adds an in-game Roshan timer. If GSI exposes `map.roshan_state` or Roshan events to players (checked in Issue 2), tracking is automatic and the hotkey stays as an override.
- **Draft capture and matching:**
  1. Copy the top-bar strip from the desktop about once a second (1.2 s until Issue 12), and cut out the 10 slots (built in Issue 10, `Watchtower.Draft.Vision.DraftCaptureService`).
     - It runs only while a capture lease is valid. The lease is checked again right before every copy, and only while Dota is the active, non-minimised window.
     - It stops as soon as the mode leaves hero selection (tested: under 1 s). A black copy means exclusive fullscreen and is reported.
  2. Skip slots whose 64-bit difference hash hasn't changed: the last result is reused (built in Issue 11, `Watchtower.Draft.Vision.Matching`).
  3. Reduce each slot and every hero portrait to the same 64×36 grid of luma and two colour channels. A flat slot is empty.
  4. Narrow candidates to the top 12 by a 16×9 comparison. (The plan said a histogram; the coarse correlation is cheaper and more selective.)
  5. Run normalised cross-correlation of the 58×30 core with a ±3 px search (±3 px at 1080p, ±6 at 4K). Luma counts 60 % and each colour channel 20 %.
  6. Accept only a score of at least 0.82, at least 0.05 ahead of the runner-up, whose contrast (0.7–1.6×) and colour (≥ 0.6×) match the portrait.
     - A good but dim or grey match is reported as **hovered**, never accepted.
     - A hero locks after 2 consecutive matching scans, stays locked for the rest of the draft, and can hold only one slot.
  7. Your own hero comes from GSI (`hero.id`) and is added to the allies.
  8. **ROI health:**
     - **No portraits:** shown before the meta data has been downloaded.
     - **Shifted:** portraits sit consistently off-centre in their boxes. The message says how far in reference pixels.
     - **Not recognised:** shown after 5 scans with full slots but no hero.
  - **Measured** on synthetic slots made from all 127 real portraits (offsets, noise, blur, brightness, gamma, `tools/Watchtower.Tools.PortraitBench`):
    - With offsets up to ±3 px: 100 % locked within 2 scans at 1080p, 1440p and 4K. At ±5 px it still makes no mistakes; it just recognises less, and the health check reports the shift.
    - Zero wrong matches in every run. Dimmed hovers and empty slots were never accepted.
    - Resampling uses an exact box filter. Sampling the first pixel of each cell had shifted every match by half a working pixel, which would have skewed the health check.
    - About 1.5 ms per slot (Release). Portraits load in about 0.3 s, in the background.
  - **Open:** the thresholds and the hover rule are tuned on synthetic data. `PortraitBench extract` and `eval` re-check them on real, labelled draft screenshots.
- **ROI model** (Issue 10, `SlotLayout`):
  - Five numbers in 1920×1080 reference pixels, measured from the top centre: top, slot width, slot height, spacing, and the gap to the clock. A sideways shift is a sixth.
  - Scale = min(height/1080, width/1920), so 21:9 and 32:9 keep the bar centred, and 16:10 scales by width.
  - Calibrations are saved per resolution in `roi-profiles.json`, and reused for the same aspect ratio.
  - The defaults (top 4, 62×36, spacing 66, gap 74) are **provisional** until checked on real draft screenshots. Tray → *Calibrate draft slots…* loads a screenshot or the last live scan and lines the boxes up.
- **Hotkeys:**
  - `RegisterHotKey` uses no hooks and swallows only its exact combination.
  - **All six actions are rebindable in Settings.** Use the recorder, Clear (disables an action) or Reset to defaults.
  - Conflicts are checked:
    - Duplicates within Watchtower are rejected.
    - Combinations held by another app are shown in red with the reason.
    - Plain keys and Ctrl+Alt (AltGr) get a warning.
  - Changes apply live, without a restart.
  - Defaults:

    | Action | Default | `settings.json` key |
    |---|---|---|
    | Roshan killed | `Ctrl+Shift+F9` | `hotkeys.roshanKilled` |
    | Tormentor killed | `Ctrl+Shift+F10` | `hotkeys.tormentorKilled` |
    | Undo | `Ctrl+Shift+F11` | `hotkeys.undo` |
    | Mute | `Ctrl+Shift+F12` | `hotkeys.mute` |
    | Draft rescan | `Ctrl+Shift+F8` | `hotkeys.draftRescan` |
    | Interactive mode | `Ctrl+Shift+F7` | `hotkeys.interactiveMode` |

- **Overlays:**
  - They show without activating and re-assert topmost by polling (no hooks).
  - They follow Dota's monitor and are per-monitor DPI aware.
  - They are hidden from capture by default (`WDA_EXCLUDEFROMCAPTURE`).
  - Interactive mode removes click-through only while toggled, and the window still never takes focus.
- **Default positions:**
  - HUD: top-right, about 3.5% of screen height down, below Dota's FPS/ping readout.
  - Draft panel: right edge, from 18% of screen height down; with 3 suggestions per position it ends at about 38%.
- **Draft panel** (Issue 12, `DraftAssistant`, `DraftPanel`, `DraftPipeline`):
  - **Content:** the recognised allies (with their assumed positions) and enemies as portraits; each position with its top 3–5 suggestions (portrait, name, badge); taken positions show who took them; a notice line for data or calibration problems.
  - **Badge colours:** green for "+" (counter or synergy), amber for "−", grey for information.
  - **Timing:** scans run every 1.0 s. A slot matching for the first time triggers a confirmation scan 0.25 s later, so a pick reaches the panel within about 1.25 s. Measured end to end: 474–1052 ms.
  - **Model:** built in the background on the first scan of a draft (tens of ms), and rebuilt when the bracket or data changes.
  - **Settings:**
    - Suggestions per position (3–5).
    - Compact view: open positions only, and only the pinned ones while any of them is open.
    - Pinned positions ("positions I play").
    - Favorites per position: typed hero names checked against the hero list. In "Prioritize" mode they get a ≈ +2.5 pp bonus; in "Highlight" mode only a star. A favorite outside the top rows still gets its own dimmed row.
  - **Interactive mode** (`Ctrl+Shift+F7`, during hero selection) makes the panel's Compact and pin buttons clickable. The window keeps `WS_EX_NOACTIVATE`, so it never takes focus. It ends with hero selection.
  - **Placement check:** the calibration window's *Show the draft panel* draws the real panel on a draft screenshot, at its default or saved position and size, so you can confirm it does not cover the hero grid or the Pick button. A test confirms it clears the top bar at 1080p, 1440p, 4K and 21:9.

## 4. Data, configuration and audio

### Meta data
1. Hero constants come from OpenDota and/or STRATZ.
2. Icons come from Valve's CDN and become matcher templates. The matcher can also learn from confirmed captures.
3. **STRATZ** (you enter your own token in Settings): position win rates, plus vs/with matrices per bracket.
   - Per bracket: one `winWeek` query (aliases for positions 1–5, weeks of the current patch) and 7 `matchUp` queries of 16 heroes each (vs and with). About 40 queries in all, paced at 0.3 s.
   - STRATZ refuses schema introspection without a token, so the query shapes are unverified until your token test. Any STRATZ error falls back to OpenDota and the reason is shown.
   - Matchup brackets come in pairs: Herald/Guardian, Crusader/Archon, Legend/Ancient, Divine/Immortal.
4. **OpenDota fallback** (no token): `/heroStats` (picks and wins per medal), `/heroes/{id}/matchups`, and per-hero profiles from `/scenarios/laneRoles?hero_id=` and `/benchmarks?hero_id=` (median GPM). Requests run up to 3 at a time but start 1.25 s apart (48/minute, under the 60/minute free limit), and one update yields all five brackets.
   - Profiles barely change within a patch, so they are cached per patch for a week (`<patch>/opendota-profiles.json`). The first update of a patch makes about 515 requests (≈11 minutes); later ones about 130 (≈3 minutes).
   - OpenDota's minute window is not aligned with the PC clock, and refused requests count too. When fewer than 5 requests are left, or a request is refused, every OpenDota request waits a full minute. (At 1.1 s spacing a live run hit the limit.)
   - **Matchups come from a different sample** than the win rates: OpenDota's parsed matches, a few hundred to ~1,600 games per hero, skewed to higher-level play. Live example: Nature's Prophet wins 41.7 % of public games but 49.6 % in the matchup sample, and Riki goes from 56.2 % to 44.7 %. They are not split by bracket, and there is no synergy. Datasets are flagged, and **Issue 9 must measure OpenDota advantages against the hero's own average in the matchup sample**, not its bracket win rate, and weight them down.
   - Positions are estimated from lanes: mid = 2; the safe lane splits into 1/5 and the off lane into 3/4 by how support-like the hero is. That comes from its median GPM when known (a logistic around 420: Lion 317, Elder Titan 383, Anti-Mage 612), blended 80/20 with its role tags (which miss supports such as Elder Titan).
   - Lane samples are small (100–200 games per hero). Lane shares are blended with a role-based prior (40 pseudo-games, so that 10 real off-lane games do not make Meepo an offlaner), and lane win-rate differences are shrunk by n/(n+400) before they shift position win rates. Before this, Visage showed 65 % mid from 59 games.
   - A plausibility check rejects STRATZ data whose vs numbers look reversed (strong heroes must win most matchups on the same games). It cannot apply to OpenDota (different samples, correlation −0.29 live), whose `wins` field is documented as the hero's own wins.
5. Data is stored in `cache/meta/<patch>/<bracket>.json`. Writes are atomic and the previous version is kept for rollback. It loads in under 200 ms.
6. When GSI's `provider.version` changes, a toast offers a data refresh.

### Scoring (built in Issue 9: `Watchtower.Draft.Scoring`)
```
score(h,p) = Meta(h,p) + Σ_enemy Adv(h,e) + 0.6·Σ_ally Syn(h,a) + Fav(h,p) − BlindRisk(h)
```
Everything is in log-odds. Each term is shrunk toward 0 by n/(n+k) with k = 400, after smoothing rates with one virtual win and one virtual loss.
- **Meta(h,p)** = logit(position win rate).
- **Adv(h,e)** = logit(h's win rate vs e) − (logit(base h) − logit(base e)). A hero's base is its average win rate in the matchup sample, leaving out the pair itself.
  - This cancels OpenDota's different matchup sample. OpenDota matchups are also weighted 0.6 and always flagged low-confidence.
  - A pair missing in one direction is taken from the other.
- **Syn(h,a)** = logit(win rate together) − (logit(base h) + logit(base a)), with bases from the synergy sample (STRATZ only).
- **Fav(h,p)** = +0.04 (≈ +1 percentage point) for a favorite of that position, which is also starred.
- **BlindRisk(h)** = 0.5 × (enemy picks still to come) × Σ q(e)·max(0, −Adv(h,e)), over heroes still available, with q = pick rate. It is how badly h can expect to be countered by what the enemy may still pick.
- **Eligibility:** at least 10 % of the hero's games at the position, and at least 30 games there. Picked and banned heroes are never suggested.
- **Ally positions:** exact assignment maximising the product of position shares (dynamic programming over position sets, same answer as the Hungarian method). The other positions are open.
- **Badges** (invariant number format):
  - With enemies revealed: `+3.4% vs Axe, Huskar` (up to two names plus "+N"), else `+1.2% with Lion`, else `51.0% WR · −2.0% vs Huskar`, else `Even matchups · 50.0% WR`.
  - In blind mode: `Safe blind pick · 53.2% WR` (risk in the lowest 40 % for that position) or `Meta pick · 55.0% WR`.
- **Speed:** a model of dense arrays is built once per dataset (≈6 ms), then scoring all five positions takes ≈0.2–0.3 ms on real data.
- **Tools and tests:** `tools/Watchtower.Tools.DraftCli` scores a typed draft (`--explain` shows each term, `bench` times 2,000 random drafts). Golden snapshots of five drafts live in `tests/Watchtower.Draft.Scoring.Tests/Golden`; after an intended change, run the tests with `WATCHTOWER_UPDATE_GOLDEN=1` and review the diff.

### Files
- `%APPDATA%\Watchtower\settings.json`: general, overlays, **hotkeys**, **audio (incl. output device)**, draft, encrypted STRATZ token.
- `%APPDATA%\Watchtower\timers.jsonc`: all timers (Issue 4). Schema-validated, reloads live, falls back to the last valid version.
- `%APPDATA%\Watchtower\roi-profiles.json`: calibration (Issue 10).
- `%LOCALAPPDATA%\Watchtower\{cache,logs}`.
- **Portable mode:** a `portable.txt` next to the exe keeps everything under `.\data\`.

```jsonc
"audio":   { "outputDeviceId": null, "outputDeviceName": null, "masterVolume": 0.8, "muted": false },  // null = system default
"hotkeys": { "roshanKilled": "Ctrl+Shift+F9", "tormentorKilled": "Ctrl+Shift+F10", "undo": "Ctrl+Shift+F11",
             "mute": "Ctrl+Shift+F12", "draftRescan": "Ctrl+Shift+F8", "interactiveMode": "Ctrl+Shift+F7" }
```

### Default timings (patch 7.42, all editable in `timers.jsonc`)

| Timer | Default | Turbo |
|---|---|---|
| Bounty runes | 0:00, then every 4:00 | |
| Water runes | 2:00 and 4:00 only | |
| Power runes | 6:00, then every 2:00 | |
| Wisdom | 7:00, then every 7:00 | |
| Lotus | 3:00, then every 3:00 | 1:30 |
| Stack | :53 every minute; hide after 15:00 | |
| Pull | :17 / :47; hide after 15:00 | |
| Tormentor | first spawn 15:00, respawn 10:00; side by day/night | 7:30 / 5:00 |
| Roshan | 8:00–11:00 respawn window, base −1:00 per kill, 5:00 minimum; Aegis 5:00; pit by day/night | |

**Verification status:**
- **Confirmed for 7.42:** Tormentor's first spawn at 15:00, and the Roshan per-kill decrement with its 5:00 minimum.
- **To verify in-game (Issue 5):** which Roshan pit and Tormentor side go with day/night.

### Audio
- **Defaults:**
  - Voice plus chime for Wisdom, Power, Lotus, Roshan and Tormentor; the rest are visual only.
  - Lead times are 60, 30 and 10 s.
- **Scheduler and queue:**
  - A cue fires when the interpolated clock crosses its threshold.
  - Stale crossings (more than 2 s old) are suppressed, and nothing fires while paused.
  - Cues are prioritised: Roshan > Tormentor > Wisdom > Power > Lotus > Bounty > Water > Stack > Pull.
  - Cues within the same 1.5 s window merge into one combined line.
- **Volume and files:**
  - Volume is master × per-timer × per-cue, with a mute hotkey.
  - Custom `.wav`, `.mp3` or `.ogg` files can be set per timer and per lead time.
- **Output device:** Settings → Audio has a dropdown of active playback devices, with "System default (follows Windows)" first. It is stored by device ID and switches live, with a Test sound button. If the device is unplugged, alerts fall back to the default and a tray notice appears; they return to the device automatically when it comes back.

## 5. Issues and acceptance criteria

**Issue 1: Scaffold and fair-play guardrails** ✅
- **Built:** the .NET 10 SDK; repo and solution; the `WT0001–WT0004` analyzer and BannedApiAnalyzers, with load failures treated as errors; native-import and package-policy tests; probes; the PerMonitorV2 single-instance tray app; file logging; settings persistence; these docs.
- **Acceptance:**
  - `build.ps1` passes.
  - Forbidden code (ReadProcessMemory, SendInput, hooks, MainModule, process enumeration, raw sockets, SendKeys, NativeLibrary) fails the build.
  - The tray app starts and quits.
  - Idle: ~0% CPU and under 60 MB private memory.

**Issue 2: GSI integration** ✅
- **Built:**
  - Steam/Dota discovery via the registry, `libraryfolders.vdf` and `appmanifest_570.acf`.
  - Cfg installer: one fixed file with a token, the minimal data blocks, and install/refresh/remove.
  - Loopback HTTP listener: keep-alive, chunked bodies, size limits, token check.
  - Tolerant parser that never extracts identity.
  - State store with an 11 s stale timeout.
  - Notices: Dota not found, port taken, restart Dota, add `-gamestateintegration`, exclusive fullscreen.
  - Display-mode check from per-user `video.txt`.
  - "Data seen" observations and a redacted JSONL recorder.
  - `tools/GsiReplay` (synthetic match or recording replay).
  - Live status in Settings.
- **Findings:**
  - Display settings live in `<Steam>\userdata\<account>\570\local\cfg\video.txt`, not the game folder.
  - Other tools' GSI configs coexist in the same folder.
- **Pending:** a real bot-match recording, to answer what Valve sends to players (draft, own hero during picks, Roshan state/events).
- **Original scope:** Steam discovery; cfg generation; loopback server; parser; stale-payload detection; launch-option guide; redacted payload recorder; `GsiReplay` tool.
- **Acceptance:**
  - The cfg is written to the right path.
  - Live bot-match payloads are parsed.
  - Payloads without the token are rejected.
  - Recordings answer whether Valve exposes `draft`, your own `hero` during picks, and Roshan state/events to players.

**Issue 3: Mode controller and overlay framework** ✅
- **Built:**
  - `ModeController`: GSI state → Hidden / Draft / HUD. Spectators never get Draft; a lost connection gives Hidden.
  - Draft capture lease: revoked on any mode change, expires 5 s after the last hero-selection payload.
  - Overlay base window: click-through, no-activate, tool window, topmost, hidden from capture by default.
  - `OverlayManager`:
    - Shows overlays only while Dota (or a Watchtower window) is active and Dota isn't minimised.
    - Follows Dota's game area on any monitor.
    - Scales content by game height / 1080, independent of Windows display scaling.
    - Re-asserts topmost about once a second.
  - Tray **Unlock / reposition** with drag positions saved per resolution, plus **Reset overlay positions**.
  - Settings toggles: "only while Dota is active" and "hide from capture".
  - Ownership-checked interop: window changes are refused for any window not owned by Watchtower.
- **Bugs fixed during verification:**
  - Constructor-order crash (overlays never created).
  - Re-entrant layout on DPI change.
  - Unfrozen shared brushes.
- **Acceptance (original):**
  - Replayed recordings switch Hidden → Draft → HUD → Hidden.
  - The overlay never takes focus or clicks.
  - Placement is correct at 100/125/150% scaling and at 1080p/1440p/4K.

**Issue 4: Timer engine, config and HUD** ✅
- **Built:**
  - `%APPDATA%\Watchtower\timers.jsonc` with comments, written with the 7.42 defaults on first run, plus `timers.schema.json` for editor autocompletion.
  - Validation that reports every problem with its location.
  - Live reload on save; a broken edit keeps the last valid version, and you're told once via the tray and in Settings.
  - Schedule types: `recurring`, `list`, `perMinute`, plus `tormentor` and `roshan`. Per-timer `turbo` overrides, `hideAfter`, `visible: false` (sound only), and `audio` blocks (used in Issue 6).
  - Interpolated game clock: ±0.5 s, freezes when paused, resets on jumps.
- **HUD:**
  - Header with the clock and a TURBO badge.
  - Up to 7 countdowns, soonest first; amber in the last 10 s, "NOW" for 3 s after a spawn.
  - Tormentor and Roshan rows pinned, with side/pit from day/night; Nightstalker's night is ignored by default.
  - During strategy time, timers are previewed as at the pre-game horn.
- **Turbo:** tray "Turbo timers (this match)", which resets automatically at post-game or on a new match ID.
- **Bugs caught by tests:** the clock stuck at +0.999 s after unpausing; countdowns shown for spawns after `hideAfter`.
- **Acceptance (original):**
  - Boundary tests pass for every default timer, in normal and Turbo.
  - The HUD stays within ±0.5 s of a replayed clock.

**Issue 5: Roshan/Tormentor tracking and hotkeys** ✅
- **Built:**
  - `HotkeyManager` (`RegisterHotKey` on an owned message-only window):
    - Live rebind with validation: format, safety rules, duplicates, and "taken by another program".
    - A failed rebind keeps the old binding.
    - Hotkeys are suspended while recording.
  - Settings hotkey recorder: click a box, press a combination, Clear, Reset all.
  - Kill tracking:
    - Roshan: 7.42 shrinking window, plus an Aegis row.
    - Tormentor: respawn timer.
    - Undo; refuses impossible kills (Roshan still dead, Tormentor not up).
    - On-HUD confirmations.
    - Roshan kills taken from GSI `roshan_killed` events when present, with exact times, merged with hotkey presses; `aegis_denied` handled.
    - Per-match reset on a new draft, match ID or clock jump.
  - Mute toggle (hotkey + tray, HUD "MUTED" badge; silences alerts from Issue 6).
  - Tray "Undo last Roshan/Tormentor kill".
  - Turbo kept when set before the draft.
- **Verified live:** the defaults are held system-wide while running and released on exit; a synthetic `roshan_killed` event drives Roshan and Aegis rows.
- **Original scope:** hotkey manager with **live rebinding of all six actions**, conflict checks and clear/reset; Roshan and Tormentor state machines; undo; optional GSI auto-sync.
- **Acceptance:**
  - Respawn windows are correct for kills 1, 2, 4 and 5.
  - Undo restores the exact previous state.
  - Hotkeys work while Dota has focus.
  - A rebound hotkey works immediately; conflicts are rejected with a reason; a cleared action registers nothing.
  - Pit and side defaults are checked in a real game.

**Issue 6: Audio manager** ✅
- **Built:**
  - `AlertScheduler`: fires on `spawn − lead` crossings; drops stale crossings (> 2 s); silent while paused; each alert at most once; resets per match. Roshan gets lead alerts before the window plus "Roshan is up" at its end (`alertAtMaxRespawn`).
  - `CueComposer`: one chime (per-timer pitch) plus one sentence per lead, in priority order (Roshan > Tormentor > Wisdom > Power > Lotus > Bounty > Water > Stack > Pull). Custom `sound`/`leadSounds` files (.wav/.mp3/.ogg) replace speech for that timer.
  - `AudioManager`:
    - One background thread with a 1.5 s merge window and a 6 s max age.
    - Master × per-timer volume; mute.
    - Chosen output device with automatic fallback to the Windows default (tray notice) and automatic return.
    - Offline Windows voice (System.Speech), pre-rendered in the background.
  - Settings → Audio: device picker, volume, voice/chime/mute toggles, test sound.
  - Packages: NAudio.Core/Wasapi 3.3.0 (pinned; an unlisted "22.0.0" exists), NAudio.Vorbis 3.0.0, System.Speech 10.0.15 (all MIT).
- **Verified live (at 0 % volume):** "Power and Lotus in 1 minute / 30 seconds / 10 seconds" merged and played on the real output device through WASAPI.
- **Original scope:** mixer, scheduler, priority queue, volumes, mute, custom files, chimes, voice cues, **output-device selection with live switching and unplug fallback**.
- **Acceptance:**
  - The 6:00 and 12:00 overlaps play cleanly.
  - No burst of alerts after alt-tab.
  - `.wav`, `.mp3` and `.ogg` all play.
  - Alerts play on the chosen device, and the unplug/replug fallback works.

**Issue 7: Settings window** ✅ → **v0.1.0**
- **Built:**
  - Tabbed Settings: Status, Timers, Overlays, Hotkeys, Audio, Backup.
  - Timer editor: on / HUD / speak, warning times, volume, custom sound with decode check, ▶ preview, HUD row options. Validated before saving, `.bak` kept, applied live.
  - Overlay size and opacity sliders (live preview).
  - Export/import/reset via `SettingsBundle`, which never exports or overwrites the GSI token, port, Dota folder, STRATZ token or audio device.
  - `publish.ps1`: single-file self-contained exe plus zip.
- **Release findings:**
  - A compressed single-file exe unpacks assemblies into RAM: 173 MB vs 72 MB private. It ships uncompressed (150.6 MB exe, 61.9 MB zip).
  - The speech engine now loads only once a match clock runs (idle 94 → 72 MB).
  - Idle footprint of the release: 0.08 % CPU, 71 MB private (target < 60 MB: Issue 13).
- **Real-client GSI findings** (your Dota, 2026-11-27):
  - During hero selection the `draft` block is present but **empty** for players, which confirms screen capture is needed for the draft assistant.
  - `map.clock_time` counts down (negative) during picks.
  - Dota sends `generic_event` events.
- **Original scope:** timers, audio (**device picker**), **hotkey recorder**, HUD appearance, import/export, reset.
- **Acceptance:**
  - Every option is saved to JSON and applies live.
  - Invalid input is rejected.
  - **→ v0.1 portable exe.**

**Issue 8: Meta data pipeline**
- **Acceptance:**
  - A STRATZ sync with a token works.
  - An OpenDota sync without a token works.
  - Fully usable offline after a sync.
  - The dataset loads in under 200 ms.

**Issue 9: Scoring engine and `DraftCli`**
- **Acceptance:**
  - Golden tests pass.
  - Under 5 ms for all 5 positions.
  - Never suggests a picked or banned hero.
  - Blind-pick mode works with no enemies revealed.
  - Badges are generated.

**Issue 10: Capture service and ROI calibration**
- **Acceptance:**
  - Capture runs only in `HERO_SELECTION` and stops ≤ 1 s after it ends.
  - Slot boxes align on your screenshots (16:9 and 21:9; 1080p, 1440p, 4K).
  - Under 3% CPU.

**Issue 11: Portrait matcher**
- **Acceptance:**
  - Zero false picks on the corpus.
  - At least 95% of picks recognised within 2 scans.
  - Hovered and empty slots are never accepted.
  - The ROI health indicator works.

**Issue 12: Draft overlay UI and end-to-end test**
- **Acceptance:**
  - Updates within 1.5 s of each pick.
  - No overlap with the top bar, hero grid or Pick button.
  - No focus stealing.

**Issue 13: Packaging, performance and fair-play audit** ✅ → **v0.2.0**
- **Built:**
  - `eng/Measure-Performance.ps1`: runs the published exe in an isolated portable folder against a fake "Dota 2" window (`tools/Watchtower.Tools.FakeDota`) fed by `GsiReplay`. In draft mode the window shows a draft screenshot, so capture, recognition and scoring really run.
  - **Release audit** (`tools/Watchtower.Tools.Audit`, run by every `publish.ps1`, report shipped as `AUDIT.md`; this release's copy is [AUDIT-0.2.0.md](AUDIT-0.2.0.md)). It reads the single-file bundle without running it:
    - Watchtower's own assemblies against the allowlist and denylist, and where HTTP, sockets and `Process` are used.
    - Every import of Microsoft's native code; denylisted ones must be explained, and `PenImc` must be absent.
    - Clean machine: .NET is inside the exe, and every DLL it loads is part of Windows.
  - **Uninstall:** tray → *Uninstall…* and `Watchtower.exe --uninstall [--purge] [--quiet]`. Removes the GSI cfg; `--purge` deletes exactly Watchtower's data folders and the unused runtime copies in `%TEMP%\.net\Watchtower`.
  - Scripts `eng/Test-Uninstall.ps1`, `eng/Test-CleanMachine.ps1` (`-Sandbox` writes a Windows Sandbox config) and `eng/Test-DotaHandles.ps1` (Sysinternals Handle, run by you). `eng/Probe-StartupMemory.ps1` logs memory after each start-up stage.
  - Denylist additions: `DuplicateHandle` and `NtDuplicateObject` (a handle to Dota could otherwise be copied from another process).
- **Performance findings:**
  - Software rendering (`RenderOptions.ProcessRenderMode = SoftwareOnly`): idle 73 → 46 MB, because Direct3D is never loaded. The overlays are tiny, so drawing them on the CPU costs almost nothing.
  - Dynamic PGO off (`TieredPGO=false`): the HUD went from 0.88 % to 0.21 % CPU. Most likely its once-a-second code no longer spends minutes in the slower instrumented form.
  - The HUD redraws once per game-clock second, just after it ticks. Alert and overlay timers run at 500 ms.
  - Methods are recompiled once they have run 30 times, so a 1 Hz HUD shows a one-off bump 30–50 s after start. The script measures after a 45 s warm-up.
  - ReadyToRun was tried and dropped: more memory and no CPU gain.
  - WPF's stylus/touch stack is switched off and `PenImc_cor3.dll` is left out of the exe.
- **Acceptance results:**
  - Clean Windows 11:
    - The audit shows nothing outside Windows is needed.
    - The exe starts with every installed .NET hidden and loads no module from one (`Test-CleanMachine.ps1`).
    - Windows Sandbox is not enabled on this PC, so a run in a fresh Windows image is left to you (`-Sandbox`).
  - Performance: all three modes pass (numbers above).
  - Import scan: the audit passes.
  - Zero handles to `dota2.exe`:
    - Proven from the binary: no API that opens or copies a process handle is reachable.
    - The live check needs Sysinternals Handle and admin rights, so it is left to you (`Test-DotaHandles.ps1`).
  - Uninstall: `Test-Uninstall.ps1` passes all 7 checks on the final 0.2.0 exe:
    - the cfg is installed on start and removed by uninstall;
    - another tool's cfg stays;
    - `--purge` deletes the data and an old runtime copy;
    - the exe stays.
    - On this PC, the purge removed 11 old dev-build runtime copies (about 86 MB) and kept the one in use.
  - `Test-CleanMachine.ps1` also passes on the final exe: version 0.2.0 starts, and none of its 77 modules come from an installed .NET.
- **Acceptance:**
  - Runs on a clean Windows 11 machine.
  - Performance targets are met.
  - The final binary's import scan is clean.
  - Zero handles to `dota2.exe`.
  - Uninstall removes the GSI cfg.

## Inputs needed from you
- **Issue 2:** play one bot match with the app running, to record payloads.
- **Issues 10–11:** 5–10 ranked draft screenshots at your resolution, showing empty, hovered and locked-in slots.
- **Issue 8:** enter your STRATZ token in Settings yourself.

## Sources
- [PC Gamer: honeypot bans](https://www.pcgamer.com/valve-lured-40000-dota-cheaters-into-a-trap-before-banning-them-in-one-day)
- [Top Gaming: Overwolf blocked](https://topgaming.gg/2023/02/27/overwolf-will-no-longer-work-in-dota-2/)
- [Strafe: Overplus](https://www.strafe.com/news/read/what-is-overplus-in-dota-2/)
- [Hawk Live: Valve update](https://hawk.live/posts/valve-has-released-a-new-update-for-dota-2)
- [esports.gg: Valve statement](https://esports.gg/news/dota-2/dota-2-update-kills-third-party-applications-including-overwolf/)
- [esports.gg: game-file lockdown](https://esports.gg/news/dota-2/valve-patches-out-modifying-dota-2-game-files-breaks-dozens-of-harmless-mods)
- [Dota2-Gameplay #36303](https://github.com/ValveSoftware/Dota2-Gameplay/issues/36303)
- [Dota Plus](https://dota2.com/plus)
- [SteelSeries × Dota 2](https://steelseries.com/blog/dota-2-steelseries-engine-114)
- [Dota2GSI](https://github.com/antonpup/Dota2GSI)
- [Overwolf Dota 2 GEP](https://dev.overwolf.com/ow-native/live-game-data-gep/supported-games/dota-2)
- [VAC partner docs](https://partner.steamgames.com/documentation/vac)
- [Liquipedia 7.42](https://liquipedia.net/dota2/Version_7.42)
- [esports.gg 7.42 notes](https://esports.gg/news/dota-2/dota-2-7-42-patch-notes/)
- [Liquipedia Roshan](https://liquipedia.net/dota2/Roshan)
- [Hawk Live 7.38 Tormentor](https://hawk.live/posts/what-changed-with-roshan-and-the-tormentors-in-patch-738-dota-2)
- [truesight-dota STRATZ notes](https://github.com/kozz36/truesight-dota/issues/73)
- [OpenDota API changes](https://blog.opendota.com/2018/04/17/changes-to-the-api)
