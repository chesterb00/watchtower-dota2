# Watchtower

A lightweight, standalone Windows overlay for Dota 2:

- **Draft assistant** (hero selection): suggests counter-picks for each of your five positions, based only on the heroes shown on the draft screen.
- **Timer HUD** (in match): runes, Wisdom, Lotus, stacks and pulls, Tormentor and Roshan, with configurable sound alerts.

It uses only Valve's official Game State Integration plus read-only screen capture during hero selection. It never touches the game process. See [docs/FAIR_PLAY.md](docs/FAIR_PLAY.md).

> **Status:** v0.2.0, with the Timer HUD and the draft assistant, after the packaging, performance and fair-play audit (all 13 planned issues). See [CHANGELOG.md](CHANGELOG.md) and [docs/PLAN.md](docs/PLAN.md).

## Install (portable)

1. Build the release with `.\publish.ps1`, or use `artifacts\Watchtower-0.2.0-win-x64.zip`. Unzip it anywhere. It holds one `Watchtower.exe` (no .NET or other install needed), a README and `AUDIT.md`, the release audit of that exact exe.
2. Run `Watchtower.exe`. It lives in the system tray; left-click the icon for Settings.
3. In Steam, add `-gamestateintegration` to Dota 2's launch options, set Dota 2 to **Borderless Window**, and restart Dota 2 once.
4. For the draft assistant, download the hero statistics once: tray → **Update patch & meta data** (see below).

To keep everything in the exe's folder, create an empty `portable.txt` next to it.

## Uninstall

Tray → **Uninstall…** removes `gamestate_integration_watchtower.cfg` from Dota 2, the only file Watchtower puts outside its own folders, and quits. It asks whether to delete your settings, calibration, downloaded data and logs too. Then delete `Watchtower.exe`.

Without starting the app (Watchtower must not be running):

```powershell
.\Watchtower.exe --uninstall           # remove the GSI file from Dota 2
.\Watchtower.exe --uninstall --purge   # ...and delete Watchtower's data (add --quiet for no message boxes)
```

`--purge` deletes `%APPDATA%\Watchtower` and `%LOCALAPPDATA%\Watchtower` (or a portable install's `data` folder). It also deletes the unused copies of WPF's native DLLs that the exe unpacks to `%TEMP%\.net\Watchtower`. Other tools' GSI files are never touched.

## Performance

Measured on the published exe (Windows 11, 4K at 125 %, `.\eng\Measure-Performance.ps1 -Mode Tray|Hud|Draft`):

| Mode | CPU (one core) | Private memory | Target |
|---|---|---|---|
| Tray (idle) | 0.00–0.15 % | 45 MB | ~0 %, < 60 MB |
| Timer HUD | 0.16–0.31 % | 75–77 MB | < 0.5 %, < 90 MB |
| Draft (capture + recognition + scoring) | 0.57–1.0 % | 98 MB (peak 104) | < 3 %, < 150 MB |

## Sound alerts

Wisdom, Power runes, Lotus, Tormentor and Roshan speak by default, 60, 30 and 10 seconds ahead ("Power and Lotus in 30 seconds"), after a short chime. Choose the output device, volume, voice and chime in **Settings → Audio**. Per-timer warning times, volume and custom `.wav`/`.mp3`/`.ogg` sounds are set in `timers.jsonc` (each timer's `audio` block). Mute with `Ctrl+Shift+F12` or from the tray.

## Draft data (hero statistics)

The draft assistant needs public hero statistics, downloaded once and then used offline. Choose **Update patch & meta data** in the tray, or **Settings → Draft data → Update**. Updates only run outside matches; one that is running stops (changing nothing) if a match starts.

- **Without a token:** OpenDota, about 11 minutes the first time in a patch and 3 after that. Positions are estimated from lanes and gold per minute, and matchups come from a smaller sample shared by all brackets.
- **With a free STRATZ token (recommended):** about a minute, with numbers per bracket and position, plus ally synergy. Sign in at [stratz.com/api](https://stratz.com/api) with Steam, then paste the token in **Settings → Draft data**. It is stored encrypted for your Windows account.

Pick your bracket in the same tab. Only aggregate hero statistics are downloaded, never anything about players or matches.

To test an update without touching the app's cache:

```powershell
dotnet run --project tools\Watchtower.Tools.MetaSync -- update --dir .\meta-test
dotnet run --project tools\Watchtower.Tools.MetaSync -- show --dir .\meta-test --bracket divine-immortal --hero axe
```

To see what the draft assistant would suggest for a draft (heroes by name, id or short name):

```powershell
dotnet run --project tools\Watchtower.Tools.DraftCli -- --bracket divine-immortal --allies "axe,crystal maiden" --enemies "huskar,lina" --explain
```

For STRATZ, put the token in an environment variable first (`$env:STRATZ_TOKEN = '<token>'`) and add `--stratz-token-env STRATZ_TOKEN`.

## Draft assistant

During ranked hero selection, the draft panel (right edge of the screen) shows:
- the picks it has recognised (allies with their likely positions, and enemies);
- for each of the five positions, the 3–5 best heroes with a short reason, such as `+3.4% vs Axe, Huskar` or `Safe blind pick · 53.2% WR`.

Picked heroes are never suggested. Before any enemy is known, suggestions favour safe blind picks.

In **Settings → Draft data**, choose:
- your bracket and how many suggestions per position;
- a **compact view** that shows only open positions, or only the ones you **pin**;
- **favorite heroes** per position: starred, and either nudged up or just highlighted.

Press **Interactive mode** (`Ctrl+Shift+F7`) during the draft to click the panel's Compact and pin buttons. The panel never takes focus from Dota. To check the panel does not cover the hero grid or the Pick button at your resolution, use **Show the draft panel** in the calibration window on a draft screenshot. To move it, use *Unlock / reposition overlays* in the tray.

## Draft slot calibration

To recognise picks (from Issue 11), Watchtower reads the ten hero portraits of the top bar during hero selection. The slot positions are built in for 16:9 and wide screens, but are not yet verified for every resolution. To check or adjust them:

1. During a ranked draft, press **F12** (Steam screenshot).
2. Open **Calibrate draft slots…** from the tray (or Settings → Draft data), choose **Load screenshot…**, and pick it from your Steam screenshots folder.
3. Line the ten boxes up with the portraits (use the numbers, or click the image and use the arrow keys), then **Save for this resolution**.

The screen is read only during hero selection, only while Dota 2 is the active window, and only the strip with the portraits. Nothing is saved to disk. **Draft rescan** (`Ctrl+Shift+F8`) reads it again at once.

Picks are recognised locally by comparing each slot with the hero portraits downloaded with the meta data. A pick counts only after two matching scans, and dimmed (hovered) portraits never count. The draft panel lists the recognised allies and enemies, and warns if the boxes look misaligned.

To check recognition on your own screenshots (JPG or PNG):

```powershell
dotnet run --project tools\Watchtower.Tools.PortraitBench -- extract --screenshot draft.jpg --out .\slots
# sort the slot images into folders named by hero (antimage, axe, ...) or _empty / _hovered, then:
dotnet run --project tools\Watchtower.Tools.PortraitBench -- eval --corpus .\slots
```

## Hotkeys (rebind in Settings)

| Action | Default |
|---|---|
| Roshan killed | `Ctrl+Shift+F9` |
| Tormentor killed | `Ctrl+Shift+F10` |
| Undo last kill | `Ctrl+Shift+F11` |
| Mute alerts | `Ctrl+Shift+F12` |
| Draft rescan | `Ctrl+Shift+F8` |
| Interactive mode (draft panel) | `Ctrl+Shift+F7` |

## Timers

All timers live in `%APPDATA%\Watchtower\timers.jsonc` (patch 7.42 defaults, with comments). Edit it in any editor and the HUD updates when you save. For Turbo matches, tick **Turbo timers (this match)** in the tray; it switches itself off after the match.

## Build

Requires the .NET 10 SDK (pinned in `global.json`).

```powershell
.\build.ps1
```

This restores, builds, runs all tests, and runs the guardrail probes, which prove that forbidden techniques fail to compile. `.\publish.ps1` does the same in Release, then builds the single-file exe, runs the release audit on it (fails the publish if anything is off) and zips it. The release checks (uninstall, clean machine, handles to Dota, performance) are listed in [docs/FAIR_PLAY.md](docs/FAIR_PLAY.md#running-the-checks).

## Run

```powershell
dotnet run --project src\Watchtower.App
```

Watchtower lives in the system tray. Settings are in `%APPDATA%\Watchtower\settings.json`, and logs are in `%LOCALAPPDATA%\Watchtower\logs`. For portable mode, put an empty `portable.txt` next to `Watchtower.exe`.

On first start, Watchtower finds Dota 2 and installs `game\dota\cfg\gamestate_integration\gamestate_integration_watchtower.cfg`. Dota 2 also needs the `-gamestateintegration` launch option (Steam > Dota 2 > Properties > Launch Options). Restart Dota 2 once after the config is installed.

## Simulate a match without Dota

```powershell
dotnet run --project tools\Watchtower.Tools.GsiReplay -- synthetic --speed 20
dotnet run --project tools\Watchtower.Tools.GsiReplay -- replay <recording.jsonl>
```

Recordings come from Settings > **Start recording**. They are written to `%LOCALAPPDATA%\Watchtower\cache\gsi-recordings`, with Steam IDs, player names and the auth token removed.
