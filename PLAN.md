# ZZZ Manager — Implementation Plan

Status: M0-M5 are implemented and live-validated; Drive Disc Customization (`POST /tune`) is implemented and live-validated for the Return flow (`after: "again"` is not live-confirmed yet); disc upgrading (`POST /upgrade`, Enhance menu from the agent Equipment screen) and dismantling discarded discs (`POST /dismantle-discarded`, Quick Select from the warehouse or the Drive Disc creation menu) are implemented and covered by unit tests, live game validation pending; M6 hardening, packaging and docs are implemented (`MANAGER_API.md`, `scripts/package.ps1`); live validation against the deployed website remains. This document is the agreed plan for building the app in `D:\AI\projects\ZZZ-Manager`.

## 1. Goal

Build an English-support Windows desktop app that acts as the local **ZZZManager** backend for the
`zenless-optimizer-0delay` website (local copy at `D:\AI\projects\zenless-optimizer-0delay`).

The website sends jobs over a local HTTP API. The app finds each requested drive disc in the game UI
with screen capture + OCR, verifies it against the instruction's exact fingerprint, then performs the
requested action (lock/unlock, mark as discarded, or equip on a character) using the game's own inputs.
It is not a data exporter: the packet-capture app (`zzz_packet_capture_0delay`) remains the inventory
source of truth for the website. This app only scans the game UI to find, verify, and act on discs.

The existing `D:\AI\projects\zzz_ocr\ZZZManager` is **out of scope** and is not used or modified.

## 2. Scope

In scope:

- Website HTTP API: `GET /health`, `GET /status`, `GET /result`, `POST /lock`, `POST /dismantle`,
  `POST /equip` (including equip, which needs agent-name scanning and the agent equipment screen),
  `POST /tune` (create a disc through Drive Disc Customization), `POST /upgrade` (upgrade any
  disc of a slot, equipped or not, through the Enhance menu on the agent Equipment screen) and
  `POST /dismantle-discarded` (dismantle every disc marked as discarded through Quick Select).
- English app UI and English game-UI recognition.
- 1920×1080 English layout profile first; other resolutions later.
- Warehouse (Drive Disc storage) scanning: lock, unlock, mark as discarded.
- Agent equipment mode for `/equip`: open character screen, OCR the agent name, find the target agent,
  open Equipment, select the slot, locate and verify the disc, Equip/Replace, handle the
  owner-switch prompt, verify the slot.
- Drive Disc Customization for `/tune`: open the customization screen from the Equipment slot list,
  pick the set (Track Settings), partition (1-6 or random), main stat (partitions 4-6: one of the
  options or random; partitions 1-3: fixed HP / ATK / DEF) and 0-2 sub-stats (Orientation / Stats
  Selection), press Tune x01 (or x10 only when the main stat is random), click Confirm on the main
  stat confirmation prompt and Skip on the animation, verify the Tuning Results screen and press
  Return or Tune Again.
- In-app controls: server on/off, port, allowed origins, enabled/pause, dry-run, cancellation, job
  log, calibration mode, and a test panel that exercises the real HTTP endpoints.
- Optional live ZOD feed client for in-app context (test picker, cross-checks); never used in place
  of on-screen verification.

Out of scope:

- Exporting disc data in any format.
- The optimizer website code itself (no website changes required).
- Any other game action besides lock/unlock/discard, dismantling discarded discs, equip and
  unequip, creating discs through Drive Disc Customization, and upgrading discs through
  the Enhance menu (`POST /upgrade`).
- Arena/Shiyu/other game modes.
- GUI automation of anything except the disc actions listed above.
- Reusing the old `zzz_ocr\ZZZManager` code.

## 3. Reference sources

| Source | Use |
|---|---|
| `https://github.com/ZztIsolation/ZZZ-Scanner.Next` | Fork base: window detection, GDI/DXGI capture, click/wheel navigation, selection-anchor scrolling, PP-OCRv5 runtime, preflight/fail-closed design, diagnostics (MIT — keep attribution). |
| `https://github.com/D1firehail/AdeptiScanner-ZZZ` | English game data reference (stat names, sets, agents). No code reuse planned. |
| `https://github.com/pingwinekZ/zzz_packet_capture_0delay` | ZOD live feed shape and protocol. |
| `D:\AI\projects\zenless-optimizer-0delay` | Authoritative HTTP API contract (`app/src/discManager/`, `docs/dev/disc-management.md`) and English localization data (`packages/zzz/dm-localization/src/assets/locales/en/`). |

## 4. Architecture

Stack: C# WinForms, x64, targeting `net10.0-windows`. .NET SDK 10.0.405 is installed at
`C:\Users\endmin\.dotnet` and that directory is first on the system PATH (ahead of the runtime-only
`C:\Program Files\dotnet`), so `dotnet` resolves to the SDK. The user-local install carries the .NET
10 / WindowsDesktop 10.0.16 runtimes only; no .NET 8 runtime there.

```
ZZZ Packet Capture 0delay
  ws://127.0.0.1:23313/ws  ── ZOD snapshots ──►  ZZZ Manager (context only)
Website (browser)
  http://127.0.0.1:8765  ── instructions ────►  ZZZ Manager
ZZZ Manager
  ── screen capture + OCR + verify ──►  game UI
  ── hardcoded hotkeys/clicks         ──►  game UI
```

Kept from ZZZ-Scanner.Next:

- Game window detection and 1920×1080 capture, GDI/DXGI fallback.
- Click and wheel navigation, selection-anchor scrolling.
- PP-OCRv5 ONNX runtime and preflight/fail-closed startup checks.
- Diagnostics/logging.

Replaced or removed from ZZZ-Scanner.Next:

- Chinese OCR data, preflight strings, app text, and layout profiles → English equivalents.
- Optimizer web integration, Helper/Launcher, Chinese export pipeline → removed.

Added:

- Website HTTP server (small loopback `TcpListener`; no admin rights, no ASP.NET runtime dependency).
- Job engine: validation, accept → running → completed, progress, per-instruction results, summary,
  cancellation.
- ZOD models/importer and live feed WebSocket client (`ws://127.0.0.1:23313/ws`, reconnect every
  5 s; the capture app sends the whole inventory on connect and on change; a quiet feed is normal).
- English catalogs and fingerprint matcher (with substat roll-count conversion).
- English layout profile for warehouse storage, disc detail panel, and the agent equipment screens.
- Input executor: hardcoded key presses and clicks, each followed by a re-read/verification.
- Calibration/capture tool.

## 5. Website HTTP API contract (binding)

The field names and shapes mirror `app/src/discManager/types.ts` and `client.ts` in the website repo.
Default port `8765` (configurable in the app and in the site's triage settings).

### Endpoints

| Method / path | Request | Response |
|---|---|---|
| `GET /health` | — | `{ "status": "ok", "enabled": bool, "busy": bool, "gameAlive": bool }` |
| `GET /status` | — | `{"state":"idle"}` or `{"state":"running","jobId":...,"progress":{"completed":n,"total":n,"phase":"..."}}` or `{"state":"completed","jobId":...,"summary":{...}}` |
| `GET /result?jobId=` | — | `{"results":[{"id":...,"status":...,"message":...}],"summary":{...}}`; unknown job → `404` |
| `POST /lock` | `{"lock":[DiscDto],"unlock":[DiscDto],"dismantle":[DiscDto],"unmark":[DiscDto]}` | `202 {"jobId":...,"total":n}` |
| `POST /dismantle` | `{"dismantle":[DiscDto]}` | `202 {"jobId":...,"total":n}` |
| `POST /equip` | `{"equip":[{"disc":DiscDto,"location":agentKey}]}` | `202 {"jobId":...,"total":n}` |
| `POST /tune` | `{"tune":[TuneInstruction]}` | `202 {"jobId":...,"total":n}` |

### DTOs

```ts
type DiscDto = {
  id?: string                    // correlation id, unique per job, echoed in results
  setKey: string                 // ZOD key, e.g. "HormonePunk"
  slotKey: string                // "1".."6"
  rarity: 'S' | 'A' | 'B'
  level: number
  mainStatKey: string
  substats: { key: string; upgrades?: number; value?: number }[]
  location?: string              // owner agent key; empty/absent = unequipped
  lock?: boolean
}
```

- The site sends `upgrades` only and omits `value`; only real substats (`upgrades > 0`, non-empty key)
  are sent. The app derives `upgrades` from OCR'd display values; `value` (±0.15 tolerance) is
  accepted but the app will not require it.
- `EquipInstruction.location`: target agent key (website `characterKey`), or `""` to unequip.

```ts
type TuneInstruction = {
  id: string                    // correlation id, unique per job, echoed in results
  setKey: string                // catalog set key, e.g. "BunnyInWonderland"
  slotKey?: string              // "1".."6"; empty or "random" = random partition
  mainStatKey?: string          // optional; empty = random main stat (4-6) or fixed main stat (1-3)
  substats?: string[]           // 0-2 substat keys, e.g. ["hp", "pen"]
  count?: 1 | 10                // Tune x01 (default) or x10; x10 only with a random main stat
  after?: 'return' | 'again'    // button on the Tuning Results screen (default "return")
}
```

### Results and summaries

- `InstructionStatus`: `success`, `already_correct`, `not_found`, `ocr_error`, `ui_error`, `aborted`.
  Only `success` and `already_correct` are written back to the site's database.
- `ResultSummary`: `{ total, success, already_correct, not_found, errors, aborted, note? }`.
- Statuses are flat per requested disc id; equip results are keyed by the `disc.id`.

### Errors, limits, CORS

- One job at a time. `409` busy, `503` paused (manager disabled), `403` disallowed origin, `400`
  validation errors, `404` unknown job, `{"error":"..."}` bodies, 5 MB body limit.
- Default allowed origins: `localhost`, `127.0.0.1`, `[::1]` on any port; the user can add the public
  site origin in the app.
- CORS preflight handling with `Access-Control-Allow-Private-Network: true`.
- No cancel endpoint; the site stops polling after 20 minutes. In-app cancellation is an extra and
  reports remaining instructions as `aborted`.

### Validation (mirrors site checks)

- Unique `id` per job; slot `1`–`6`; rarity `S`/`A`/`B`; level within the rarity cap; 1–4 substats;
  no duplicate substat keys; no substat equal to the main stat; non-empty set/main-stat keys.
- `/lock`: at least one list may be empty, all empty is rejected. Optional `dismantle`/`unmark`
  lists merge triage locks and discards into one job (one filter, one scan); ids are unique across
  all lists.
- `/dismantle` (and the merged `dismantle` list): no `lock: true` discs from the site. A disc the
  app sees as locked in game is unlocked with T (verified) and then marked with R; R is never sent
  to a locked disc. The site never sends `unmark`; optionally accept an `unmark` list for clearing
  the mark.
- `/equip`: `location` must resolve to a known agent key; empty means unequip.
- `/tune`: at least one instruction; unique `id`; known set key; `slotKey` `1`-`6`, empty or `random`;
  optional `mainStatKey`: for partitions 4-6 empty means a random main stat, otherwise it must be an
  option for that partition (for a random partition it must be an option of partitions 4-6);
  partitions 1-3 have only one fixed main stat each (1 `hp`, 2 `atk`, 3 `def`), so `mainStatKey`
  must be empty or exactly that key; 0-2 distinct known substat keys, none equal to the (fixed or
  selected) main stat; `count` is `1` or `10`, and `count` must be `1` when a selectable main stat
  is set (the game has only Tune x01 with a main stat selected; Tune x10 requires a random main
  stat); `after` is `return` or `again`.

### Matching rule

An instruction matches a disc found in the game only on all of:

- set, slot, rarity, level, main stat;
- exact substat count and every substat key + `upgrades` (unordered multiset);
- `location` and `lock` are never required for identity; they are used only to break ties between
  otherwise identical discs, and the on-screen state is authoritative for the action decision.

Duplicate identical discs resolve in inventory order; an ambiguous or partially verified match is
never acted on. `already_correct` is returned when the panel already shows the desired state (e.g.
disc already locked for `/lock`, already marked for `/dismantle`, already in the target slot for
`/equip`).

## 6. Game flows

All flows fail closed: no verified match → no input; re-read after every action; stop the instruction
on mismatch. Default configurable pace/timing via the calibration profile. Tune clicks move the
cursor first, wait 120 ms for hover, then click with a 140 ms hold; the Track Settings
`Replace`/`Cancel` button is retried once if the dialog stays open.

### 6.1 `/lock`

1. Open Drive Disc storage (`B`) if not already there.
2. Walk the inventory: read each disc's detail panel in English — set, slot, rarity, level, main stat,
   substats (display values → `upgrades`), and the lock/discard icons.
3. Match on the full fingerprint. Already-correct → `already_correct`. Matched and state differs →
   press the Lock hotkey (`T`), wait for the panel to settle, re-read the state; verified → `success`,
   otherwise retry once, then `ui_error`/`ocr_error`.
4. Discs not found after the full walk → `not_found`. Discs that could not be read reliably →
   `ocr_error`.

### 6.2 `/dismantle`

Same walk; matched disc → press the Discard hotkey (`R`), re-read the mark. A locked disc is never
pressed (`ui_error`). Only marks the disc; never opens the dismantle screen or removes anything.

### 6.3 `/equip`

1. From the in-game screen (`C` and `B` work only there), open the character menu with `C` and
   click `Base` to open the Base Stats screen; OCR the agent name and cycle the agent bar with the
   left/right arrows until the target agent (matched by English name from the catalog) is shown.
2. Open `Agent Details → Equipment → Drive Disc`.
3. For each instruction: select the target slot, open its disc list, locate the disc matching the
   fingerprint (set filter when reliable, otherwise page-by-page scrolling), verify tile/preview.
4. Act: `Equip`/`Replace`, handle the "currently equipped by …" switch prompt when shown; for
   `location: ""` unequip. Verify the slot afterwards.
5. Not owned/no slot list → `ui_error`; disc not found → `not_found`; unreadable → `ocr_error`.

### 6.5 `/tune` (Drive Disc Customization)

1. Reach the Drive Disc Customization main screen from any known screen: leave storage with `ESC`,
   press `C` in the in-game screen, click `Base`, open the `Equipment` tab, open a slot list
   (`discSlot1`) and click the top-bar `Drive Disc Customization` button. Known sub-screens
   (Tuning Results, animation, Stats Selection, Track Settings) are left with their Return / Skip /
   Cancel / Close controls. Unknown screens fail closed with `ui_error` and no input.
2. Set the orientation set: skip if the main screen card already shows the requested set; otherwise
   open `Track Settings`, page through the set grid by OCR name, click the tile, verify the bottom
   button changed from `Cancel` to `Replace`, click it, and verify the main card shows the set.
3. Set the partition: click the slot point (`1`-`6`); clicking a selected slot clears it back to
   random. Verify with the description line (`random` present = random partition). Clicking the
   same slot twice always lands on the selected slot; slot 1 clicked twice always lands on random.
4. Stats (only when a selectable `mainStatKey` or `substats` are sent): open `Orientation` ->
   `Stats Selection`, OCR the 2x5 main-stat and 2x5 sub-stat grids, click the requested cells, verify
   the selected blue highlight for the main stat and the `n/2` counter (plus highlight state when
   clearing existing sub-stats) for sub-stats, then click `Confirm` and verify the customization
   main screen returned. The main stat can be chosen only for partitions 4-6 (the main-stat grid
   is absent on 1-3, whose main stat is fixed); with an empty `mainStatKey` on 4-6 the main-stat
   selection is left untouched (random main stat). Selecting sub-stats alone works on every
   partition.
5. Press `Tune x01`, or `Tune x10` only when the main stat is random. With a main stat selected
   the game shows a confirmation prompt (`Main Stat Oriented: <stat>`, materials, `Cancel` /
   `Confirm`): click `Confirm`. During the animation click `Skip`; verify the `Tuning Results:`
   screen appears. Wait about 2 seconds for the result animation to finish (the `Return` and
   `Tune Again` buttons are inactive until then). Then press `Tune Again` (`after: "again"`) or
   `Return` (`after: "return"`), and verify the screen transition. `Return` is bottom-right when `Tune Again` is shown; a random
   partition / 10-disc result shows only a centered `Return` (no `Tune Again`, so `after: "again"`
   fails closed there). Dry run sends no input at all.

### 6.6 `/dismantle-discarded` (dismantle all marked discs)

1. Ensure the Dismantle Drive Discs screen is open: click `Dismantle` on the Drive Disc Storage
   (warehouse) screen or on the Drive Disc Customization (creation) main screen, whichever is
   shown; other known screens are navigated to Drive Disc Storage first (if the storage opens
   on another tab, for example W-Engine Storage, click the Drive Disc tab and verify the Drive
   Disc Storage title). Unknown screens fail closed with `ui_error` and no input.
2. Require the title `Dismantle Drive Discs 0/300` (nothing preselected); otherwise fail closed.
3. Click `Quick Select`, then `Select all discarded` (verify the blue highlight and the count in
   `Drive Discs that meet the above conditions: N`; retry the click once when it is dropped). A
   count of 0 closes the dialog and returns `already_correct`.
4. Click `Confirm` and verify the Dismantle screen title shows `N/300` selected.
5. Click `Dismantle`, confirm the prompt (`There are S-Rank Drive Discs among those selected.
   Dismantle?`) when it appears, confirm `Obtained`, and verify the Dismantle screen shows
   `0/300` selected afterwards. Return `success`.

### 6.4 Hotkeys (hardcoded)

Single constant file; defaults to be confirmed from calibration screenshots of the English UI:

- `T` = Lock
- `R` = Discard
- `C` = character screen
- `B` = storage
- `ESC` = close

Locking clears Discard in game; the executor treats state transitions as a state machine and verifies
after each key.

## 7. English catalogs and OCR

- Agents: `packages/zzz/dm-localization/src/assets/locales/en/charNames_gen.json` in the website repo
  (`Soldier11` → "Soldier 11", `ZhuYuan` → "Zhu Yuan"), plus ZOD `characters` keys.
- Sets: `.../en/discNames_gen.json` (`HormonePunk` → "Hormone Punk").
- Stat labels: English stat text map from the site/shared consts, validated against the live English
  game UI during calibration.
- OCR: keep PP-OCRv5 runtime (model fetched from its official release, not tracked in git). Benchmark
  PP-OCRv5 on the English game font; keep Tesseract as a fallback option if accuracy is insufficient.
- Substat `upgrades`: derive from OCR'd displayed numeric values using the game's per-rarity roll
  tables; main-stat value derived from rarity/level/slot as a consistency check. Calibrate the
  `upgrades` semantics against live ZOD data.

## 8. App UI (English, WinForms)

- Start/stop server, port (default 8765), allowed origins list, Manager enabled, Dry run, Save debug
  images.
- Status: game alive, feed connected, server state, current job/progress.
- Job log with per-instruction results; Cancel job button (+ `Ctrl+Alt+Q`).
- Calibration mode and screenshot capture tool.
- Test panel: post real `/lock`, `/dismantle`, `/equip`, `/tune` jobs via a JSON box or pick discs from the live
  ZOD feed; shows the same statuses the website would receive.
- Manager tab test groups: in-game Drive Disc filter test, Drive Disc Customization (tune) test
  (set, partition, main stat, count, after, dry run/live; selects no substats on Stats Selection),
  Enhance (upgrade) test and dismantle test (discarded discs, dry run/live).
- Dry run performs scanning and verification but presses no keys.

## 9. Milestones

| Phase | Deliverable |
|---|---|
| M0 | Clone/fork `ZZZ-Scanner.Next` into `D:\AI\projects\ZZZ-Manager`, retarget/verify build on `net10.0-windows` with the installed SDK 10.0.405; remove Chinese/optimizer/Helper/export parts; obtain PP-OCRv5 model; build calibration/capture tool. User captures 1920×1080 English screenshots: storage + selected disc (locked/unlocked, discarded/not), agent equipment screen with header name and selected disc, lock/discard key hints. |
| M1 | DTOs, validation, upgrade-value tables, matcher; loopback HTTP server (CORS/origin policy, health/status/result, 202 jobs, error codes); job queue/state machine; in-app test client; unit tests; dry-run plumbing. |
| M2 | English warehouse scan: detail panel OCR, lock/discard state, ZOD-style fingerprint match, verify-only report; live feed client for context. |
| M3 | `T`/`R` executor with post-press verification; `/lock` and `/dismantle` work end to end; tested from the site's Disc management page. |
| M4 | `/equip` recognition: agent-name OCR and agent-bar cycling, Equipment tab, slot list filtering/paging, tile/preview matching. |
| M5 | `/equip` execution: Equip/Replace, owner-switch prompt, unequip, slot verification; tested from the site's Equip in Game button. |
| M6 | Hardening (loopback Host check, strict origins, connection cap, atomic settings, crash log), packaging (`scripts/package.ps1`, framework-dependent win-x64 zip + SHA-256; .NET 10 Desktop Runtime required), docs (`MANAGER_API.md`, README/PLAN updates), live validation against the deployed site. Hardening, packaging and docs are done; live validation against the deployed site is pending. |

## 10. Risks and open points

- `/equip` navigation (filters, paging, prompts) is the largest automation effort.
- English game font OCR accuracy; PP-OCRv5 benchmark needed on real screenshots.
- Exact English in-game agent header format (full name vs short name) and equipment screen labels must
  be confirmed from calibration screenshots.
- Substat `upgrades` ↔ displayed value mapping must be calibrated against live data.
- Default hotkeys `T`/`R` and navigation keys must be confirmed from calibration screenshots before
  any key is pressed in a live game.
- Layout profiles blocked until English 1920×1080 calibration screenshots are captured.

## 11. Next steps

M0–M5 and the `/tune` Return flow are done and live-validated. M6 hardening, packaging
(`scripts/package.ps1`, framework-dependent win-x64 zip) and docs (`MANAGER_API.md`) are done.
Next: run the deployed-site validation checklist in [MANAGER_API.md](MANAGER_API.md) — configure
the deployed site origin, run real `/lock`, `/dismantle`, `/equip` and `/tune` jobs from the live
site — and confirm `/tune` `after: "again"`, `/upgrade` and `/dismantle-discarded` in the live
game.
