# ZZZ Manager

A local Windows tool that reads the English **Zenless Zone Zero** Drive Disc storage with computer
vision / OCR (PP-OCRv5) and manages discs in game (lock / unlock, mark as discarded, equip in game
and create discs through Drive Disc Customization) for the zenless-optimizer companion site.

ZZZ Manager is a fork of [ZZZ-Scanner.Next](https://github.com/ZztIsolation/ZZZ-Scanner.Next)
(MIT, Copyright (c) 2025 TeaHeart), retargeted to .NET 10 and stripped down to an English-only
foundation. The optimizer web integration, Helper/Launcher, Chinese data/strings, fast-OCR shadow
tooling and the export/cleaning pipeline were removed. See [PLAN.md](PLAN.md) for the roadmap.

## Current status: M6 — hardening, packaging, docs and deployed-site validation

The M0–M5 calibration, server/matching, warehouse scan, action execution and equip flows are in
place and live-validated, and `POST /tune` is implemented and live-validated for the Return flow.
The M6 hardening, packaging and documentation work is complete; live validation against the
deployed website is the remaining M6 item.

- Game window detection (`ZenlessZoneZero` by default) with client size, DPI and capture backend
  reporting; refuses to run when the game needs elevation.
- GDI and DXGI desktop capture (GDI default) plus opt-in Windows Graphics Capture (WGC) window
  capture, click / wheel / drag input, selection-anchor scrolling and the visual preflight
  evaluators inherited from the upstream scanner (fail-closed checks included).
- PP-OCRv5 mobile recognizer runtime with a startup preflight (file presence, pinned SHA-256, ONNX
  session load).
- Calibration window: guided shot checklist, one-click / global-hotkey capture of the game client
  area (PNG + JSON sidecar), layout-profile overlay preview/editor and an OCR test over the profile
  rectangles of a capture.
- English data: `Data/scan_profiles.json` (calibrated `warehouse-en-1920x1080` and
  `agent-en-1920x1080` profiles) and `Data/catalogs/` (English disc set names, agent names, stat
  labels).
- **Local manager HTTP API** on `127.0.0.1:8765` (configurable): `GET /health`,
  `GET /status`, `GET /result?jobId=`, `POST /lock`, `POST /dismantle`, `POST /equip`, `POST /tune`, with
  loopback + configurable CORS origins, `Access-Control-Allow-Private-Network` preflight, 5 MB body
  limit, validation errors (`400`), busy (`409`), paused (`503`) and unknown job (`404`).
- **Job engine**: one job at a time, sequential execution, progress, per-instruction results with
  snake_case statuses, summary counters and in-app cancellation (remaining instructions become
  `aborted`).
- **Fingerprint matcher + roll tables**: unordered substat key/`upgrades` matching (or `value`
  within ±0.15), duplicate tie-breaking by on-screen lock/location state, substat roll inference
  from display values and main-stat expected-value checks.
- **In-app Manager tab**: server start/stop, port, enabled/paused, dry-run, additional allowed
  origins, status, job log, and a test client that posts real `/lock` / `/dismantle` / `/equip` / `/tune`
  requests and shows the same `/status` and `/result` payloads the website receives.
- **English warehouse scan (M2)**: `Scanning/WarehouseScanner.cs` walks the open Drive Disc
  storage (tile clicks + two-row wheel scrolling verified against the list scrollbar thumb), reads each
  detail panel with PP-OCRv5, reads the lock/discard buttons and rarity badge from pixels, and
  turns the panel into a ZOD-style fingerprint (`DiscPanelInterpreter`: set/slot/level/main stat,
  substats with `upgrades` inferred from displayed values, cross-checked against the `+n`
  counters, main-stat expected value and total roll bounds). Unreadable panels are reported, and
  an ambiguous scroll stops the scan (fail closed). The walk avoids the game's edge auto-scroll:
  it scans the first 3 rows at the top, then scrolls two rows and scans only the inner rows (2nd
  and 3rd) until the bottom, where it also reads the 4th row. A final index check refuses to report
  completion if any inventory tile was skipped or duplicated. `--scan-verify` and **Scan warehouse
  (verify only)** print the report.
- **Verify-only executor (M2)**: kept for tests/reference; it scans once per job and reports
  `already_correct` / `not_found` / `ocr_error` / `ui_error` with a "would press T/R" note
  without sending action keys. The `--scan-verify` and "Scan warehouse (verify only)" paths use
  the same scanner directly and likewise press no keys.
- **T/R action executor (M3)**: `/lock` and `/dismantle` jobs open Drive Disc storage when needed
  (`B` from the in-game screen; known menus are left with `ESC` first), scan the storage once per
  job, then press T (lock / unlock) or R (mark discarded / clear the discard mark) on the
  matched tile, re-read the detail panel and verify the resulting lock/discard state. `/lock` also
  accepts optional `dismantle`/`unmark` lists so triage locks and discards run in one job, one
  filter and one scan; a locked discard target is unlocked with T and then marked with R (a
  locked disc is never sent R). A failed verification retries once and then reports `ui_error`; a
  tile that cannot be re-read before or after the press reports `ocr_error`; a cancelled scan
  reports `aborted`. The executor re-selects the tile by inventory index (scrollbar-verified scrolling to
  the row, never an edge-row click) so actions work after the list has moved.
- **Equip executor (M5)**: `/equip` instructions route to `EquipmentActionExecutor` through
  `ManagerInstructionExecutor` (the warehouse executor still handles lock/dismantle). It can start
  from the in-game screen (or from an open menu/storage): it opens the character screen with `C`,
  clicks `Base` on the character menu to open the Base Stats screen, reads the agent name header
  (also clicking the `Base Stats` tab from the Equipment overview or pressing ESC out of a slot
  list), cycles the agent bar with
  the right arrow (up to 80 steps) to the target agent, opens Equipment and the instruction's
  slot, scans the slot list, reads the bottom `Equip`/`Replace`/`Remove` button, clicks it,
  handles the owner-switch prompt (`Confirm`), and verifies the slot by the button label turning
  `Remove` (equip/replace) or `Equip` (unequip). An empty target location unequips from the disc's
  owner (missing owner -> `ui_error`); already equipped / not equipped slots return
  `already_correct`. Dry runs verify the target and print the would-click button without
  clicking or filtering. The in-game set filter stays active through the click and is reset
  afterwards. CLI: `--equip-execute` (`--dry-run`, `--filter`). Live game validation of M5
  (Equip in Game from the website) passed on 2026-12-23.
- **Drive Disc Customization (tuning)**: `POST /tune` instructions route to `DriveDiscTuneExecutor`
  through `ManagerInstructionExecutor`. The live driver opens Drive Disc Customization from the
  Equipment slot list, selects the set in `Track Settings` (OCR tile names with scrolling), the
  partition (1-6 or random), the main stat and 0-2 sub-stats on the `Stats Selection` screen
  (`Orientation`). Partitions 4-6 allow a chosen or random main stat; partitions 1-3 have one fixed
  main stat (HP / ATK / DEF) and only substats can be selected. With a main stat selected the game
  offers only `Tune x01` and shows a confirmation prompt (`Main Stat Oriented: ...`), which the
  driver clicks `Confirm` on; with a random main stat `Tune x01` or `Tune x10` can be used. It then
  clicks `Skip` on the animation, verifies the `Tuning Results:` screen, then presses `Tune Again`
  (`after: "again"`) or `Return` (`after: "return"`). Every step is re-read and verified; unknown
  screens fail closed. Dry run sends no input. The website contract is documented in `PLAN.md`
  section 5. CLI: `--tune`. Live game validation of `/tune` passed on 2026-12-23 for set replace,
  partition/main stat selection, Tune x01/x10, Tuning Results and Return; `after: "again"` is not
  live-confirmed yet.
- **In-game Drive Disc filters**: `Scanning/DriveDiscFilterController.cs` is the only code
  that clicks filter controls. Warehouse jobs group instructions into contiguous batches (up to 4
  sets, union of partitions/sets; all 6 partitions = no partition buttons selected), reset and
  verify the drawer, select partitions, then select
  sets in the shared Filter Sets dialog by OCR name, scan the filtered list once per batch, and
  clear the filter after the batch (also on failure/cancellation). Filtered walking detects
  occupied tiles, handles empty/one-page/partial-row lists and assigns filtered-list indices.
  Agent equipment applies only the set portion after the slot list opens and skips empty cells.
  If apply fails the filter is reset and the job returns `ui_error`; it never falls back to an
  unfiltered inventory scan. The game window is brought to the foreground before the filter is
  applied and before the scan starts; if that fails the job stops without input. Dry runs never
  change filters. Enabled by
  default; turn it off with **Use in-game filters** in the Manager settings/`UseInGameFilters`.
  Test the filter with `--filter-test` (or `--all-sets`) and `--scan-verify --filter-set`. The Manager
  tab has an **In-game Drive Disc filter test** group with the same test (context, sets,
  partitions, dry run, live). Live filter apply/reset is verified for warehouse and agent;
  filtered scans and filtered agent recognition are not live-verified yet. The tab also has a
  **Drive Disc Customization (tune) test** group (set, partition, main stat, count, after,
  dry run/live) that selects only the main stat and no substats on the Stats Selection screen.
  Leave Main stat empty for a random main stat (partitions 4-6); the Count selector is locked to
  `x01` while a main stat is filled in.
- **M6 hardening, packaging and docs**: the server rejects non-loopback `Host` headers (DNS
  rebinding defence), validates origins strictly, caps concurrent clients at 16, keeps the 20 s
  request timeout / 64 KB header / 5 MB body limits, saves settings atomically and writes UI
  crash details to `Data\error.log`. On a failed instruction (`ui_error` / `ocr_error`) the app
  saves the last screen image, a short activity log and a state JSON into `Data\diagnostics`
  (newest 30 failure sets are kept); the release window has **Open logs folder** and
  **Export diagnostics…** buttons to open that folder or save a zip with the diagnostics,
  settings, `error.log` and a summary. While a job runs, a click-through animated GIF
  (`Data\indicator.gif`) bounces around the screen; the overlay is click-through, never takes
  focus, is excluded from screen capture by `WDA_EXCLUDEFROMCAPTURE` and stays visible during
  game captures (it is never hidden or re-shown, so it does not flicker), and stays hidden if
  Windows does not support capture exclusion, so it cannot cover the game capture or receive
  mouse/keyboard input. Release builds use a clean end-user window
  (`UserMainForm`: server controls, allowed website address, status, cancel button, activity log
  with the diagnostics buttons, with a Catppuccin Mocha dark theme); the full
  calibration, capture, OCR, filter/tune test and HTTP test tools remain in Debug builds
  (`MainForm`). `scripts/package.ps1` builds a framework-dependent `win-x64` release zip with the
  OCR model, data and docs plus a SHA-256 file; [MANAGER_API.md](MANAGER_API.md) documents the API,
  deployed-site setup, security and validation checklist.
- **ZOD live feed client (M2)**: connects to `ws://127.0.0.1:23313/ws`, reconnects every 5 s and
  keeps the latest snapshot as in-app context (Manager status line; never used instead of
  on-screen verification).
- Dependency-free unit tests under `tests/ZZZManager.Tests` covering validation, tables, matcher,
  wire JSON, CORS/origin policy, the HTTP server and job state machine.

## Requirements

- Windows 10/11 x64
- Release package: .NET 10 Desktop Runtime (x64) is required (framework-dependent `win-x64`); no .NET SDK needed
- Building from source: .NET SDK 10.0 (`net10.0-windows`, Windows Forms) and PowerShell
- The game running in English at 1920×1080 (windowed or borderless) for calibration captures and
  live jobs

## Getting started

### Run the release package

```powershell
powershell -ExecutionPolicy Bypass -File scripts\package.ps1
```

The script verifies/downloads the OCR model, runs the unit tests, publishes a framework-dependent
`win-x64` build and writes `dist\ZZZManager-<version>-win-x64.zip` plus a `.sha256` checksum.
Use `-SkipTests` only for local quick builds. Extract the zip to a writable folder (not
`Program Files`) and run `ZZZManager.exe`; the package includes the OCR model, data and docs.
The binary is not code-signed, so SmartScreen may ask for confirmation. The release window shows
only the end-user controls: server start/stop, port, manager enabled, dry run, in-game filters,
allowed website address, job status, cancel button and activity log. Setup, the HTTP API,
security notes and the deployed-site validation checklist are in [MANAGER_API.md](MANAGER_API.md).

### Build and run from source

Debug builds open the developer window with calibration, capture, OCR tests, filter/tune test
groups and the HTTP test client. Release builds open the end-user window.

```powershell
# 1. Fetch the pinned PP-OCRv5 model (not tracked in Git; verifies SHA-256)
powershell -ExecutionPolicy Bypass -File scripts\fetch-ocr-model.ps1

# 2. Build
dotnet build ZZZManager.csproj -c Debug

# 3. Run the calibration / manager window
dotnet run --project ZZZManager.csproj -c Debug
# or
.\bin\Debug\net10.0-windows\ZZZManager.exe

# 4. Run the unit tests (no external test packages required)
dotnet run --project tests\ZZZManager.Tests\ZZZManager.Tests.csproj -c Debug
```

### Using the Manager tab (M1, developer/Debug window)

The release window exposes the same server settings and log without the test groups below.

1. Open the **Manager server & test panel (M1)** tab in a Debug build.
2. Check the port (`8765` by default), **Manager enabled**, **Dry run**, and add the deployed site
   origin (for example `https://your-site.example`) under additional allowed origins; loopback
   origins are always allowed. See [MANAGER_API.md](MANAGER_API.md) for deployed-site setup and
   browser local-network permissions.
3. Click **Start server**. `GET http://127.0.0.1:8765/health` should report `"status":"ok"`.
4. Pick an endpoint, adjust the example JSON if needed and click **Send job**. The test client
   posts to the real endpoint, polls `/status` and displays the `/result` payload. In M3 the job
   opens Drive Disc storage when needed (`B` from the in-game screen or leaves known menus with `ESC`),
   scans the storage, then acts on the matched disc: a disc that already has the
   requested state returns `already_correct`; a disc that needs T/R is acted on and re-read to
   verify the new lock/discard state (success); no readable match returns `not_found` / `ocr_error`;
   `/equip` runs the M5 equip executor (equip, equip with replace, owner-switch confirm, unequip,
   slot verification). `/tune` runs the Drive Disc Customization executor (set, partition, main
   stat/sub-stats, Tune x01/x10, Skip, Tuning Results, Tune Again or Return).
5. Click **Scan warehouse (verify only)** (from the in-game screen or with Drive Disc storage open)
   to print the scanned discs, their state and any unreadable panels. The status line also shows the ZOD live
   feed state and disc count when the packet-capture app is running.
6. **Cancel job** (or `Ctrl+Alt+Q`) cancels a running job in-app; remaining instructions are
   reported as `aborted`.
7. Settings are saved to `Data\manager_settings.json` in the build output folder.

### Capturing the calibration screenshots

1. Start the game, set the language to **English**, resolution **1920×1080** (windowed/borderless),
   and log in to an account with Drive Discs in storage.
2. Start ZZZ Manager and check the **Game window** panel: it should report `client 1920×1080`.
   If the game runs elevated, restart ZZZ Manager as administrator.
3. Select a shot in the checklist, arrange the game to match the instruction and press
   **Ctrl+Shift+F9** (global hotkey — works while the game is focused) or click
   **Capture selected shot**. The tool brings the game to the front, captures the client area and
   saves `<timestamp>-<shot-id>.png` plus a `.json` sidecar into `calibration/captures/`.
4. The capture appears in the preview with the layout profile overlay. Use **Run OCR on preview**
   to see what PP-OCRv5 reads in each profile rectangle (an OCR model test, not required to save).
5. Capture the required shots:

   | Shot id | What to show |
   |---|---|
   | `warehouse_selected_unlocked` | Drive Disc Storage, unlocked disc selected (not discarded), detail panel visible |
   | `warehouse_selected_locked` | Same screen, locked disc selected |
   | `warehouse_selected_discarded` | Same screen, unlocked disc selected that is marked as discarded |
   | `lock_key_hint` | Bottom-right `T Lock` / `T Unlock` key hint |
   | `discard_key_hint` | Bottom-right `R Discard` / `R Remove Discard` key hint |
   | `agent_name_header` | Agent Details → Base Stats screen: agent name in the AGENT INFO header / agent bar (the Equipment tab does not show the name) |
   | `agent_equipment_screen` | Agent Details → Equipment tab: disc loadout with a disc selected and its detail preview |

   Optional extras are listed in the tool: `warehouse_top_count`, `discard_locked_confirm`
   (popup shown when pressing R on a locked disc — a disc cannot be locked and discarded at the
   same time), `agent_slot_list`, `equip_replace_button`, `owner_switch_prompt`. Confirmed English
   UI facts are recorded in [calibration/FINDINGS.md](calibration/FINDINGS.md).

`calibration/captures/` is gitignored — captures never leave your machine unless you copy them.
The JSON sidecar records the shot id, client geometry, DPI, capture backend, image SHA-256 and
capture health score.

### Command line

```text
ZZZManager.exe                                          Open the calibration window.
ZZZManager.exe --list-shots                             List calibration shot ids.
ZZZManager.exe --preflight [--process name] [--backend gdi|dxgi|wgc] [--out dir]
                                                        JSON report: profiles, OCR model, game window.
ZZZManager.exe --capture <shot-id> [--process name] [--backend gdi|dxgi|wgc] [--out dir]
               [--profile name] [--note text] [--no-front]
                                                        Capture a shot without opening the window.
ZZZManager.exe --ocr-smoke [--image <png>] [--profile name]
                                                        Load the OCR runtime and optionally OCR a capture
                                                        (prints panel state and fingerprint too).
ZZZManager.exe --scan-verify [--process name] [--backend gdi|dxgi|wgc] [--profile name] [--json]
               [--filter-set key,key] [--filter-slot 1-6,1-6] [--dry-run]
                                                        Walk the open Drive Disc storage (verify only).
                                                        --filter-set/--filter-slot filter first (cleared
                                                        afterwards); --dry-run skips filtering.
ZZZManager.exe --filter-test [--context warehouse|agent] [--sets key,key | --all-sets] [--partitions 0-5,0-5]
               [--profile name] [--process name] [--backend gdi|dxgi|wgc] [--no-front] [--dry-run]
                                                        Apply a filter, verify it, then reset and verify
                                                        the empty filter state (--dry-run only prints).
                                                        --all-sets tries every catalog set (all dialog pages).
ZZZManager.exe --equip-recognize ... [--filter]           Agent recognition; --filter uses the set filter.
ZZZManager.exe --equip-execute (--target <agentKey> | --unequip --agent <ownerKey>) --set <key>
               --slot <1-6> --rarity <S|A|B> --level <n> --mainstat <key>
               [--substats key:upgrades,key:upgrades] [--agent <key>] [--process name]
               [--dry-run] [--filter]
                                                        Run one /equip instruction end to end.
                                                        --dry-run verifies and prints the button but
                                                        clicks nothing; --filter uses the in-game set filter.
ZZZManager.exe --tune --set <key> [--slot <1-6|random>] [--mainstat <key>] [--substats key,key]
               [--count <1|10>] [--after return|again] [--process name] [--dry-run]
                                                        Create one disc in Drive Disc Customization:
                                                        select set/partition/stats, press Tune x01 or
                                                        x10, Skip, verify results, press After button.
```

## Project layout

| Path | Purpose |
|---|---|
| `MANAGER_API.md` | Local API contract, release setup, deployed-site connection, security and troubleshooting. |
| `Program.cs` | Entry point: WinForms calibration window and CLI commands. |
| `Ui/MainForm.cs` | Calibration / capture window. |
| `Calibration/` | Shot checklist, capture service, metadata, overlay renderer, OCR inspector. |
| `Core/` | Paths, app info, JSON defaults, DTOs/validation (`DiscDto.cs`, `JobModels.cs`, `JobValidation.cs`), catalogs, roll tables (`DiscStatTables.cs`), matcher (`DiscMatcher.cs`) and manager settings. |
| `Server/` | Loopback HTTP server (`ManagerServer.cs`) and job queue/state machine (`JobEngine.cs`). |
| `Interop/NativeMethods.cs` | Win32 P/Invoke (window metrics, input, DPI, hotkeys, elevation check). |
| `Ocr/` | PP-OCRv5 recognizer wrapper (`PaddleOcrRecognizer`), model preflight, diagnostics. |
| `Scanning/` | Game window, GDI/DXGI capture sources, click/wheel/drag/key input, selection-anchor scrolling, scan profile, visual probe and warehouse preflight evaluators; the M3/M5 action executors, the tune executor and their live action sources. |
| `Data/scan_profiles.json` | English 1920×1080 layout profiles (coordinates, colours, OCR rectangles, preflight policy). |
| `Data/catalogs/` | English disc set names, agent names and stat labels (see its README). |
| `tests/ZZZManager.Tests/` | Dependency-free console test runner for the Core + Server layers. |
| `Resources/models/` | PP-OCRv5 ONNX model (downloaded, gitignored) and character dictionary. |
| `scripts/fetch-ocr-model.ps1` | Pinned model download + SHA-256 verification. |
| `scripts/package.ps1` | Framework-dependent win-x64 release build, checks and zip + SHA-256 output. |
| `calibration/` | Notes for the capture folder (captures themselves are gitignored). |

## Attribution and license

MIT — see [LICENSE](LICENSE) and [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
Derived from ZZZ-Scanner.Next (Copyright (c) 2025 TeaHeart). PP-OCRv5 (PaddleOCR) and its model are
Apache-2.0. Zenless Zone Zero is a trademark of miHoYo/HoYoverse; this project is not affiliated
with or endorsed by them.
