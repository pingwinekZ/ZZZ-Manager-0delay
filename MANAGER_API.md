# ZZZ Manager — Local API and Operations Guide

ZZZ Manager is a portable Windows app that runs a small HTTP server on `127.0.0.1` and acts on
Drive Discs in the English **Zenless Zone Zero** game UI for the zenless-optimizer website. The
website sends jobs to the local server; ZZZ Manager reads the game screen with OCR, verifies each
target, performs the requested action with game inputs, and reports per-instruction results.

This document covers installation, connecting the deployed website, the HTTP contract, security
boundaries and troubleshooting. For build and calibration details see [README.md](README.md) and
[PLAN.md](PLAN.md).

## 1. Install and run (release package)

End users need the release zip and the .NET 10 Desktop Runtime (x64), not the .NET SDK or a
compiler. Install the runtime from https://dotnet.microsoft.com/download/dotnet/10.0 (`.NET Desktop
Runtime 10.0` on Windows x64) before the first start.

1. Build or download `ZZZManager-<version>-win-x64.zip` and its `.sha256` file.
2. Install the .NET 10 Desktop Runtime (x64) from
   <https://dotnet.microsoft.com/download/dotnet/10.0> if it is not installed.
3. Check the checksum (optional):

   ```powershell
   Get-FileHash .\ZZZManager-1.0.1-win-x64.zip -Algorithm SHA256
   ```

4. Extract the zip to a writable folder, for example `C:\Tools\ZZZManager`. Do not extract under
   `Program Files`; settings and logs are stored next to the executable.
5. Run `ZZZManager.exe`.

The package is framework-dependent (`win-x64`) and includes the PP-OCRv5 model, `Data\scan_profiles.json`,
the English catalogs and the docs. It runs on the installed .NET 10 Desktop Runtime (x64). The binary is not code-signed, so Windows SmartScreen may show a
warning; choose **More info → Run anyway** only if you trust the source. No installer, admin rights
or Windows Firewall rule are needed because the server listens on loopback only.

Requirements:

- Windows 10/11 x64.
- .NET 10 Desktop Runtime (x64).
- English game UI at 1920×1080 (windowed or borderless).
- ZZZ Manager must run at the same or higher integrity level as the game. If the game runs as
  administrator, run ZZZ Manager as administrator too; otherwise Windows blocks input to the game.

### Build the release package from source

```powershell
powershell -ExecutionPolicy Bypass -File scripts\package.ps1
```

The script verifies the pinned OCR model (downloads it when missing), runs the unit tests,
publishes a framework-dependent win-x64 build, removes debug files, checks the required payload, copies
the docs, runs `ZZZManager.exe --preflight` and writes:

- `dist\ZZZManager-<version>-win-x64.zip`
- `dist\ZZZManager-<version>-win-x64.zip.sha256`
- `publish\ZZZManager-<version>-win-x64\` (unzipped package)

Use `-SkipTests` to skip only the test run. Release builds should not skip tests.

## 2. Manager window setup

Open ZZZ Manager. The release window shows only the end-user manager controls below in a Catppuccin
Mocha dark theme; Debug builds also have calibration, OCR, filter/tune test groups and a test client
on separate tabs.

| Control | Meaning |
|---|---|
| Port | Local listening port. Default `8765`. Change it while the server is stopped. |
| Start server / Stop server | Starts or stops the loopback listener. The status line shows the bound address. |
| Manager enabled | Off pauses the manager: `POST` endpoints return `503`, `GET /health` still reports `enabled: false`. |
| Dry run | Executors scan and verify but send no game input. Use this for a first connection test. |
| Use in-game filters | Allows the in-game Drive Disc filter for scans. Default on. |
| Cancel job | Cancels the running job (`Ctrl+Alt+Q`). Remaining instructions are reported as `aborted`. |
| Updates / Check for updates | Checks GitHub Releases (`pingwinekZ/ZZZ-Manager-0delay`). When a newer release is downloaded and verified, the button changes to **Restart to update**. |
| Check automatically | Checks for a newer version on startup. Stored as `autoUpdate` in `Data\manager_settings.json`; default on. |
| Website address allowed to connect | Public website origins, one per line or comma separated. Exact scheme + host + port must match the website origin. Defaults to `https://pingwinekz.github.io`; add others, for example `https://your-site.example`. |
| Activity log | Shows server events, job progress and errors. |
| Open logs folder | Opens `Data\diagnostics`, where failed instructions save their last screen image, short log and state JSON. |
| Export diagnostics… | Saves a zip with the `Data\diagnostics` files, `manager_settings.json`, `error.log` and a short `summary.txt`. |
| Job indicator | While a job runs, the animated GIF `Data\indicator.gif` bounces inside the screen edges. A min-max run holds it visible during the pauses between its jobs (`POST /minmax`, or `"minMax": true` on its jobs) until released or two minutes without activity. It is click-through, never takes focus, has no taskbar button, is excluded from screen capture (`WDA_EXCLUDEFROMCAPTURE`), and stays visible during game capture (it is never hidden or re-shown, so it does not flicker); if Windows cannot exclude it from capture, it is not shown. |

Settings are saved to `Data\manager_settings.json` next to `ZZZManager.exe`. If settings cannot
be read, defaults are used. Unreadable crash details from the UI are written to `Data\error.log`.
When an instruction fails with `ui_error` or `ocr_error`, the app saves the last screen image
(`.png`, when the game window is available), a short `.log` with the last activity lines and a
`.json` state file into `Data\diagnostics` (the newest 30 failure sets are kept). The diagnostics
zip contains this folder, `manager_settings.json`, `error.log` and `summary.txt`. Replace
`Data\indicator.gif` with your own transparent-background GIF to change the job indicator.

### Connect the deployed website

1. Find the deployed site origin: the browser address bar origin only, for example
   `https://zzz.example.com` (no path, slash, or query).
2. Confirm that origin is in **Website address allowed to connect** in the ZZZ Manager window.
   `https://pingwinekz.github.io` (the public site `https://pingwinekz.github.io/zenless-optimizer-0delay/`)
   is listed by default; paste any other site origin there.
3. Keep **Manager enabled** on and **Dry run** off for real actions.
4. Click **Start server**. `http://127.0.0.1:8765/health` must report `"status":"ok"`.
5. Open the deployed site in the browser and start a job from the site's Disc management page.
6. When the browser asks for permission to access devices or apps on the local network, allow it.

Loopback origins (`localhost`, `127.0.0.1`, `[::1]`, any port) are always allowed so the local
site build works without extra settings. `https://pingwinekz.github.io` is allowed by default, and
other public origins are denied unless listed. HTTPS pages
calling `http://127.0.0.1` trigger a Private Network Access preflight; the server answers it with
`Access-Control-Allow-Private-Network: true` and normal CORS headers.

### Updates

The app checks `https://api.github.com/repos/pingwinekZ/ZZZ-Manager-0delay/releases/latest`
on startup when **Check automatically** (`autoUpdate`) is on, and when you click **Check for
updates**. Only published, non-prerelease releases with a `ZZZManager-<version>-win-x64.zip` asset
and a matching `.zip.sha256` asset are accepted. The app downloads the zip into `Data\updates`,
checks its SHA-256 against the checksum asset, and asks whether to restart when the update is
ready. A hash mismatch removes the download and installs nothing.

On restart, a hidden helper (`Data\updates\apply-update.ps1`) waits for `ZZZManager.exe` to
exit, extracts the zip over the app folder, keeps `Data\manager_settings.json` and
`Data\diagnostics` (they are not in the release zip), deletes the zip, and starts the new
`ZZZManager.exe`. The helper writes `Data\updates\update.log`. **Restart to update** is refused
while a job is running. Updates require the app folder to be writable by the current user and
an internet connection to GitHub.

## 3. HTTP API contract

Base URL: `http://127.0.0.1:<port>` (default `8765`). One request per connection
(`Connection: close`). Request and response bodies are UTF-8 JSON with camelCase field names,
except result statuses and summary counters, which use the snake_case names below.

### Endpoints

| Method and path | Request | Success response |
|---|---|---|
| `GET /health` | — | `200 {"status":"ok","enabled":bool,"busy":bool,"gameAlive":bool,"capabilities":{...}}` |
| `GET /status` | — | `200` job state: idle, running or completed (see below) |
| `GET /result?jobId=<id>` | — | `200 {"results":[...],"summary":{...}}`; unknown id `404` |
| `POST /lock` | `{"lock":[DiscDto],"unlock":[DiscDto],"dismantle":[DiscDto],"unmark":[DiscDto]}` | `202 {"jobId":"...","total":n}` |
| `POST /dismantle` | `{"dismantle":[DiscDto]}` | `202 {"jobId":"...","total":n}` |
| `POST /dismantle-discarded` | `{"id":"optional-id"}` (body may be `{}`) | `202 {"jobId":"...","total":1}` |
| `POST /equip` | `{"equip":[{"disc":DiscDto,"location":"agentKey"}]}` | `202 {"jobId":"...","total":n}` |
| `POST /tune` | `{"tune":[TuneInstruction]}` | `202 {"jobId":"...","total":n}` |
| `POST /upgrade` | `{"upgrade":[UpgradeInstruction]}` | `202 {"jobId":"...","total":n}` |
| `POST /minmax` | `{"active":true\|false}` | `200 {"active":true\|false}`; holds/releases the indicator between min-max jobs |

Any job request (`/lock`, `/dismantle`, `/dismantle-discarded`, `/equip`, `/tune`, `/upgrade`) also accepts an
optional `"minMax": true` field. It starts or refreshes the same min-max indicator hold for that job and
keeps the indicator visible after the job finishes until the next job, `POST /minmax` with
`{"active":false}`, or two minutes without activity. The website's min-max optimizer sends both the
session start/release and the job flag.

`/lock` requires at least one entry across `lock`, `unlock`, `dismantle` and `unmark`.
`dismantle` and `unmark` are optional: the website merges triage locks and discards into one
`/lock` job so both act during the same filtered scan. A discard target that is locked in game is
unlocked with T and then marked with R (never R on a locked disc). Instruction ids must be unique
across all four lists. `/dismantle` also accepts an optional `unmark` list; the website does not
send it. `/dismantle` and the merged `dismantle` list only **mark** discs as discarded (game key
`R`). To actually **destroy** all discs that are marked as discarded, use `/dismantle-discarded`.
The website does not call `/dismantle-discarded` yet.

### Capability health (`GET /health`)

`/health` also returns `capabilities`. Each action reports whether this manager build supports
it (`supported`) and whether it can run right now (`ready`), with a `reason` when it cannot.
`ready` needs the layout profile used by the action, a passing OCR model check and the game
window. `dryRun` is the current Manager dry-run setting; `ocrReady` is the OCR preflight result.

```json
{
  "status": "ok",
  "enabled": true,
  "busy": false,
  "gameAlive": true,
  "capabilities": {
    "dryRun": false,
    "ocrReady": true,
    "lock": { "supported": true, "ready": true },
    "dismantle": { "supported": true, "ready": true },
    "equip": { "supported": true, "ready": true },
    "tune": { "supported": true, "ready": true },
    "upgrade": { "supported": true, "ready": false, "reason": "game window not found (open the game)" },
    "dismantleDiscarded": { "supported": true, "ready": true }
  }
}
```

- `tune` needs `agent-en-1920x1080` with the tune layout; `upgrade` needs the same profile with
the upgrade layout; `dismantleDiscarded` needs `dismantle-en-1920x1080` with the dismantle layout.
- `reason` is absent when `ready` is `true`. Use it to show why an action is not available (OCR
model missing, layout profile missing, or game window not found).
- Instruction ids are echoed in `results[].id` for every action, including `/tune` (`tune[].id`)
and `/upgrade` (`upgrade[].disc.id`).

### `DiscDto`

```json
{
  "id": "woodpecker-electro-slot-2",
  "setKey": "WoodpeckerElectro",
  "slotKey": "2",
  "rarity": "S",
  "level": 15,
  "mainStatKey": "atk",
  "substats": [
    { "key": "pen", "value": 27 },
    { "key": "crit_dmg_", "value": 0.096 },
    { "key": "hp_", "value": 0.06 },
    { "key": "atk_", "value": 0.03 }
  ],
  "location": "",
  "lock": false
}
```

- `id` is the correlation id, unique per job, and is echoed in `results[].id`.
- `lock` is optional. `location` is the owner agent key; empty or absent means unequipped.
- Substats carry `key` plus either `upgrades` (number of rolls, base roll included) or `value`
  (displayed value; percentages are fractions, checked with ±0.15 tolerance). The site normally
  sends only `upgrades`.
- Identity matching uses set, slot, rarity, level, main stat and exact substat keys + upgrades
  (unordered). `location` and `lock` only break ties between identical discs; on-screen state is
  authoritative for the action decision.

### `EquipInstruction`

```json
{
  "equip": [
    { "disc": { "id": "d1", "setKey": "WoodpeckerElectro", "slotKey": "4", "rarity": "S", "level": 15, "mainStatKey": "crit_", "substats": [] }, "location": "Ellen" }
  ]
}
```

`location` is the target agent key, or `""` to unequip the disc from its current owner. Unknown
agent keys are rejected with `400`.

### `TuneInstruction`

```json
{
  "tune": [
    {
      "id": "tune-1",
      "setKey": "BunnyInWonderland",
      "slotKey": "6",
      "mainStatKey": "",
      "substats": [],
      "count": 1,
      "after": "return"
    }
  ]
}
```

- `slotKey`: `"1"`–`"6"`, or empty / `"random"` for a random partition.
- `mainStatKey`: optional.
  - Partitions `1`–`3` have one fixed main stat each (`1` = `hp`, `2` = `atk`, `3` = `def`).
    `mainStatKey` must be empty or exactly that key.
  - Partitions `4`–`6`: empty means a random main stat; otherwise the key must be a main-stat
    option for that partition (for a random partition, an option of any of partitions `4`–`6`).
    With a selected main stat the game offers only Tune x01 and shows a confirmation prompt.
- `substats`: 0–2 distinct known substat keys; a substat may not equal the effective main stat.
- `count`: `1` (default) or `10`. `10` is valid only when the main stat is random.
- `after`: `"return"` (default) or `"again"`. `"again"` requires a `Tune Again` button on the
  results screen (selected-partition results); random-partition results have only `Return` and
  return `ui_error`.
- `id` is the correlation id and is echoed in `results[].id`.
- Cost and balance: before pressing Tune, the executor reads the Tune cost on the Tune x01/x10
  button and the tuning currency balance in the top bar. If both are readable and the balance is
  below the cost, it returns `ui_error` and does not press Tune. The success message reports the
  cost and the balance before the tune. Unreadable cost/balance text is logged and does not
  block the tune.
- Dry run sends no game input. When the Drive Disc Customization main screen is already shown,
  it reads the Tune cost and currency balance (read-only) and includes them in the `dry-run`
  message; on other screens the cost check is skipped and the message says so.

### `UpgradeInstruction`

```json
{
  "upgrade": [
    {
      "disc": {
        "id": "up-1",
        "setKey": "WoodpeckerElectro",
        "slotKey": "4",
        "rarity": "S",
        "level": 3,
        "mainStatKey": "crit_",
        "substats": [
          { "key": "crit_dmg_", "upgrades": 2 },
          { "key": "atk_", "upgrades": 2 },
          { "key": "def", "upgrades": 1 },
          { "key": "hp", "upgrades": 1 }
        ],
        "location": "ZhuYuan"
      },
      "location": "ZhuYuan",
      "targetLevel": 15
    }
  ]
}
```

- Any disc of the slot can be upgraded, equipped or not. `location` is the agent key whose
  Equipment screen is opened to reach the slot list; when it is empty or absent,
  `disc.location` is used. If neither is set, the request is rejected with `400`.
- `targetLevel` is optional. It must be a stage level (a multiple of 3: `3`, `6`, `9`, `12`,
  `15`) that does not exceed the rarity cap (S = 15, A = 12, B = 9). Empty or `0` means the
  rarity cap. A disc that is already at or above the target level, or at its level cap, returns
  `already_correct`.
- `disc.substats` is optional for upgrade. The executor opens the agent's Equipment slot list
  and looks for a disc with the same set, slot, rarity and main stat. When substats are given,
  their count and keys (and upgrades/values when present) must match too. The level is not used
  to find the disc: the Enhance menu shows the real current level. It clicks **Enhance**,
  verifies the disc set in the upgrade menu (the selected slot list already fixes the slot), then presses **Add until next
  stage** until the preview level reaches the target and presses **Upgrade**. It repeats
  Add/Upgrade until the current level reaches the target level, checks the new level, closes
  the menu and returns `success`. EXP materials and Credits are consumed by the game.
- Material balance and cost checks: owned EXP material balances (Molded, Crystallized and Ether
  Plating Agent) and Dennies come from the packet-capture live export
  (`ws://127.0.0.1:23313/ws`, `materials` object), never from OCR of the on-screen balance
  counters. The Enhance menu only supplies the selected EXP material counts and the Credits
  required for the upgrade. Before clicking **Upgrade**, the executor compares the selected and
  required amounts with the live balances: when a requirement is above the owned balance, it
  returns `ui_error` and does not click **Upgrade**. Missing live balances or unreadable
  requirements do not block the upgrade. The success message reports the EXP materials used and
  the Credits used.
- Dry run finds and selects the disc, opens the Enhance menu read-only to check the costs, reads
  the disc level and the live-exports material/Credits balances, closes the menu and stops
  without clicking **Add until next stage** or **Upgrade** (`ui_error` with a verify-only message
  that includes the balances, like `/equip` dry run).
- `disc.id` is the correlation id and is echoed in `results[].id`.
- The executor waits until the menu stops changing after each click: the XP and level numbers
  count up during the game's animation, and a half-counted value is never used to decide. If
  the preview level ends up more than one level above the target level, it stops with
  `ui_error` and does not click **Upgrade** (no large overshoot). A preview one level above the
  target is accepted.
- A disc that is not found, an unreadable action button or level, a different disc in the menu,
  exhausted EXP materials/Credits, or an Upgrade that does not raise the level returns
  `ui_error` (or `ocr_error` when OCR cannot read the level or the action button) and sends no
  further input.

### `DismantleDiscardedRequest`

```json
{ "id": "dismantle-1" }
```

`POST /dismantle-discarded` destroys every Drive Disc that is currently marked as discarded. It
takes no disc list; the body may be `{}` and `id` is optional (default `dismantle-discarded`,
at most 128 characters). The job has one instruction.

- The executor opens the **Dismantle Drive Discs** screen from the **Dismantle** button in
  **Drive Disc Storage** (warehouse) or in the **Drive Disc creation menu** (Drive Disc
  Customization main screen), whichever is shown. Other known screens are navigated to Drive
  Disc Storage first (press `B` in the in-game world; if storage opens on another tab such as
  **W-Engine Storage**, it clicks the **Drive Disc** tab and verifies the **Drive Disc Storage**
  title). Unknown screens return `ui_error` without input.
- It expects the Dismantle screen to show `0/300` selected. If discs are already selected, it
  returns `ui_error` and sends no input.
- Flow: click **Quick Select**, click **Select all discarded** (the button turns blue), verify
  the count in `Drive Discs that meet the above conditions: N`, click **Confirm** and verify the
  Dismantle screen title shows the same `N/300` selected, click **Dismantle**, click **Confirm**
  on the prompt (`There are S-Rank Drive Discs among those selected. Dismantle?`; the prompt is
  skipped when it does not appear), click **Confirm** on the **Obtained** screen, then verify the
  Dismantle screen shows `0/300` selected.
- If the Quick Select count is `0` (no discarded discs), it closes the dialog and returns
  `already_correct`; nothing is dismantled. This action cannot be undone: the selected discs and
  their EXP materials are removed from the account.
- Fail closed: every button label is OCR'd before the click, and each screen change is verified
  before the next click. A missing button, an unreadable count/title, an unverified Select all
  discarded click, a different selected count, a missing Obtained screen or a non-zero selection
  at the end returns `ui_error` or `ocr_error`.
- Dry run sends no game input at all and returns `success` with a `dry-run` message.

### Job status and results

`GET /status` returns one of:

```json
{ "state": "idle" }
```

```json
{ "state": "running", "jobId": "job-1", "progress": { "completed": 1, "total": 3, "phase": "scanning" } }
```

```json
{ "state": "completed", "jobId": "job-1", "summary": { "total": 3, "success": 2, "already_correct": 1, "not_found": 0, "errors": 0, "aborted": 0 } }
```

`GET /result?jobId=<id>` returns:

```json
{
  "results": [
    { "id": "d1", "status": "success" },
    { "id": "d2", "status": "already_correct" },
    { "id": "d3", "status": "not_found", "message": "disc not found in storage" }
  ],
  "summary": { "total": 3, "success": 1, "already_correct": 1, "not_found": 1, "errors": 0, "aborted": 0 }
}
```

Per-instruction statuses: `success`, `already_correct`, `not_found`, `ocr_error`, `ui_error`,
`aborted`. Only `success` and `already_correct` are written back to the site database. The summary
counters are `total`, `success`, `already_correct`, `not_found`, `errors`, `aborted` and optional
`note`.

### Validation and limits

- Maximum 300 instructions per job (matching the site's `MANAGER_MAX_BATCH`).
- Unique instruction `id` per job.
- `/lock`: slot `1`–`6`, rarity `S`/`A`/`B`, level within the rarity cap, 1–4 substats, no
  duplicate substat keys, no substat equal to the main stat, non-empty set and main-stat keys.
- `/dismantle`: rejects discs sent with `lock: true`. If the game shows the disc as locked, the
  executor reports `ui_error` and presses no key.
- `/dismantle-discarded`: body must be a JSON object; optional `id` at most 128 characters.
- `/equip`: `location` must resolve to a known agent key or be empty (unequip).
- `/tune`: rules listed in the `TuneInstruction` section above.
- `/upgrade`: disc fingerprint rules as for `/lock`, a known agent `location` (or `disc.location`),
  and an optional `targetLevel` that is a stage level within the rarity cap.
- Maximum request body: 5 MB. Maximum header size: 64 KB. Request timeout: 20 seconds. Chunked
  request bodies are rejected with `411`.
- One job at a time. A job is accepted only when the manager is enabled and not busy.

### Errors

Error bodies are `{"error":"..."}` with these status codes:

| Status | When |
|---|---|
| `400` | Validation error, missing body, invalid JSON |
| `403` | Disallowed `Origin` or non-loopback `Host` |
| `404` | Unknown route or unknown `jobId` |
| `405` | Wrong HTTP method |
| `409` | Manager busy with another job |
| `411` | Chunked request body |
| `413` | Request body larger than 5 MB |
| `431` | Request headers larger than 64 KB |
| `500` | Internal error (details in the Manager job log) |
| `503` | Manager paused (`enabled` off) |

There is no cancel endpoint. The website stops polling after 20 minutes; in-app **Cancel job**
(or `Ctrl+Alt+Q`) is an extra and reports remaining instructions as `aborted`.

## 4. Security and hardening

- The server binds to `127.0.0.1` only. It is not reachable from the LAN or the internet.
- **Host check:** requests with a non-loopback `Host` header are rejected with `403`, which blocks
  DNS-rebinding pages from reaching the local server through a public hostname. Loopback hosts
  (`localhost`, `127.0.0.1`, `[::1]`) are accepted.
- **Origin check:** browser requests from any origin other than loopback origins and configured
  `AllowedOrigins` are rejected with `403` and receive no CORS headers. Configured origins are
  normalized to scheme + host + port; paths, userinfo, wildcards and invalid URLs are rejected.
- **Resource limits:** 64 KB headers, 5 MB body, 20 s per-request timeout, 16 concurrent client
  connections (extra connections wait briefly, then close).
- **No authentication token:** loopback-only binding and the origin allowlist protect browser
  access. Any local process can still call the server without an `Origin` header, so do not run
  untrusted software on the same Windows account while the manager is running.
- **Fail-closed game actions:** unknown screens or failed verification return `ui_error` or
  `ocr_error` and send no further input. Dry run scans and verifies without sending input. A
  locked disc is never sent the discard key.
- **Settings and logs:** settings are written atomically to `Data\manager_settings.json`; UI
  crashes are appended to `Data\error.log`; failed instructions save a last screen image, short
  log and state JSON to `Data\diagnostics` (newest 30 sets). Keep the app folder writable by the
  current user only.
- **Job indicator overlay:** click-through (`WS_EX_TRANSPARENT`), no activation
  (`WS_EX_NOACTIVATE`, `ShowWithoutActivation`), no taskbar button, and excluded from screen
  capture (`SetWindowDisplayAffinity` with `WDA_EXCLUDEFROMCAPTURE`). Game jobs use the proven
  GDI/DXGI capture path by default; the overlay is excluded from those captures by Windows and
  is never hidden/re-shown during captures (no flicker). WGC window capture is also available as
  an opt-in backend. If capture exclusion fails, the indicator is not shown. It never sends
  input or changes focus.

## 5. Live validation checklist (deployed site)

Run this after installing the release zip or starting the app from the build output:

1. Run `ZZZManager.exe --preflight`. Confirm `"ok": true`, the OCR model hash matches and the game
   window is found (`client` 1920×1080 for the calibrated profiles).
2. In the ZZZ Manager window, confirm the deployed site origin is in **Website address allowed to
   connect** (`https://pingwinekz.github.io` is pre-filled by default), keep **Manager enabled** on,
   set **Dry run** off (or on for a first no-input check), and start the server.
3. Open `http://127.0.0.1:8765/health` in a browser on the same PC. Confirm `"status":"ok"`,
   `"enabled":true`, `"gameAlive":true` and `capabilities.tune.ready` / `capabilities.upgrade.ready`
   are `true` with the game running.
4. Open the deployed site, start a small real job such as locking or unlocking one Drive Disc,
   and allow the browser's local-network permission prompt.
5. Confirm the site shows the job status and final result, and that the game state matches the
   reported status (`success` / `already_correct` / error).
6. Repeat for `/equip` (Equip in Game) and `/tune` (create a disc, Return flow). Test cancellation
   and **Manager enabled** off if desired.
7. Check the Manager job log for errors and confirm the server answers the site origin with
   `Access-Control-Allow-Origin` and `Access-Control-Allow-Private-Network: true`.

Current status: live validation from the website passed for `/lock`, `/dismantle` and `/equip`
(M3/M5) and for `/tune` Return (set replace, partition/main stat, Tune x01/x10, Tuning Results,
Return) on 2026-12-23. `/upgrade` and `/dismantle-discarded` are implemented and covered by unit
tests, but live game validation is still pending. Validation from the deployed site and `/tune`
`after: "again"` remain to be confirmed.

## 6. Troubleshooting

| Symptom | Check |
|---|---|
| Website shows CORS or network error | The site origin must be exactly in **Website address allowed to connect** (scheme, host, port). Check the server is running and the port matches. Allow the browser's local-network permission. |
| `503 Manager is paused` | Turn **Manager enabled** on. |
| `409 Manager is busy...` | Wait for the current job to finish or cancel it in the app. |
| `Cannot start server ... address already in use` | Another process uses the port (often another ZZZ Manager or the packet-capture tool). Pick another port and update the site setting. |
| `gameAlive: false` or scan fails to find the game | Start the game in English at 1920×1080. If the game is elevated, run ZZZ Manager as administrator. |
| Actions do nothing in game | Check the game is focused/foreground when the job runs, the UI language is English, and the **Dry run** box is off. |
| OCR model / preflight error | Run `scripts\fetch-ocr-model.ps1` and check the SHA-256. The release zip already contains the model, so a missing model usually means files were deleted or moved. |
| Failed instruction (error result) | Click **Open logs folder** in the release window and open the newest files in `Data\diagnostics`: `.png` last screen, `.log` recent activity, `.json` job/instruction state. Use **Export diagnostics…** to save a zip for support. |
| Job indicator does not show | Windows capture exclusion is unavailable, so the indicator stays hidden to protect OCR. `Data\indicator.gif` may also be missing or unreadable. |
| Update check fails | Check the internet connection and that `github.com/pingwinekZ/ZZZ-Manager-0delay` has a public published release. Check the activity log for the error. |
| Update will not restart | Finish or cancel the running job first. Check `Data\updates\update.log`; the app folder must be writable. Install the zip by hand if the helper cannot run. |
| Settings not saved | Extract the app to a writable folder (not `Program Files`). |
| App crashes | Check `Data\error.log` in the app folder and the Manager job log. |

## 7. CLI reference

`ZZZManager.exe --help` lists all CLI commands. The most useful ones:

```text
ZZZManager.exe --preflight                  Profiles, OCR model and game window report (JSON).
ZZZManager.exe --list-shots                 Calibration shot list.
ZZZManager.exe --scan-verify                Verify-only warehouse scan.
ZZZManager.exe --equip-execute ...         Run one /equip instruction.
ZZZManager.exe --tune --set <key> ...      Run one /tune instruction.
ZZZManager.exe --upgrade --agent <key> ... Run one /upgrade instruction.
ZZZManager.exe --dismantle-discarded ...  Dismantle all discarded discs (from warehouse or creation menu).
ZZZManager.exe --filter-test ...           Test the in-game Drive Disc filter.
```

See [README.md](README.md) for the full option list and calibration workflow.
