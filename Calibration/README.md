# Calibration captures

The calibration tool saves every shot here as `<timestamp>-<shot-id>.png` with a matching
`<timestamp>-<shot-id>.json` sidecar.

This folder's contents are **local only** (`calibration/captures/` is gitignored). Share captures
only if you choose to.

Required shots (see `Calibration/CalibrationChecklist.cs` for the full list and instructions):

- `warehouse_selected_unlocked` — Drive Disc Storage with an unlocked, not discarded disc selected
- `warehouse_selected_locked` — same screen with a locked disc selected
- `warehouse_selected_discarded` — same screen with an unlocked disc marked as discarded
- `lock_key_hint` — bottom-right `T Lock` / `T Unlock` hint
- `discard_key_hint` — bottom-right `R Discard` / `R Remove Discard` hint
- `agent_name_header` — agent Details → Base Stats / Character screen, name in the AGENT INFO header
  and agent bar (the Equipment tab does not show the agent name)
- `agent_equipment_screen` — agent Details → Equipment tab with the disc loadout and a selected disc

Optional: `warehouse_top_count`, `discard_locked_confirm` (popup shown when pressing R on a locked
disc: "This Drive Disc is locked. Switch it to discarded status?") and the agent-slot captures
`agent_slot_list`, `equip_replace_button`, `owner_switch_prompt`.

In-game filter captures (required unless marked optional):

- Warehouse: `warehouse_filter_closed`, `warehouse_filter_open_empty`,
  `warehouse_filter_partition_set`, `warehouse_filter_applied`; optional
  `warehouse_filter_applied_scroll`.
- Agent slot list: `agent_filter_closed`, `agent_filter_open_empty`,
  `agent_filter_set_selected`, `agent_filter_applied`.
- Shared Filter Sets dialog: `filter_sets_empty`, `filter_sets_one_selected`,
  `filter_sets_multiple_selected`; optional `filter_sets_scrolled`.

Select partitions before choosing a set. Reset the filters after capturing so no filter is left
active in the game.

Filter validation commands (in-game filters are on by default; turn them off in the Manager settings).
The Manager tab has the same test in **In-game Drive Disc filter test**: choose warehouse or
agent, enter set keys and partitions, tick **Dry run** to print the plan, or press **Test filter**
to apply, verify, reset and verify the empty state:


- `ZZZManager.exe --filter-test --dry-run --context warehouse --sets WoodpeckerElectro --partitions 1`
  prints the planned request without touching the game.
- `ZZZManager.exe --filter-test --context warehouse --sets WoodpeckerElectro,MonumentOfTheStar --partitions 1,2`
  applies the filter, verifies it, then resets and verifies the empty filter state.
- `ZZZManager.exe --filter-test --context agent --sets WoodpeckerElectro` tests the agent drawer
  (set portion only).
- `ZZZManager.exe --filter-test --context agent --all-sets` selects every catalog set to check that
  all dialog pages and set names can be read (the drawer set-row check is skipped). The GUI has an
  **All sets (try every catalog set)** checkbox for the same test.
- `ZZZManager.exe --scan-verify --filter-set WoodpeckerElectro --filter-slot 4` scans the filtered
  warehouse list, then resets the filter. `--scan-verify --dry-run --filter-set ...` skips filtering.
- `ZZZManager.exe --equip-recognize ... --filter` applies the target set filter in the agent slot
  list and clears it afterwards.

Sidecar fields: `shotId`, `shotTitle`, `requiredShot`, `note`, `capturedAt`, `appVersion`,
`processName`, `profileName`, `clientX/Y/Width/Height`, `dpi`, `captureModeRequested`,
`captureModeActive`, `captureFrameBackend`, `imageWidth/Height`, `imageFile`, `imageSha256`,
`captureMilliseconds`, `totalMilliseconds`, `captureHealthPassed`, `captureHealthScore`,
`meanLuminance`, `edgeDensityPermille`, `log`.

See [FINDINGS.md](FINDINGS.md) for the English UI facts confirmed from these captures.

## Profiles and layout editor

- `warehouse-en-1920x1080` — Drive Disc Storage grid + detail panel. The header is split into
  `warehouseTitle` (title text only) and `inventoryCount` (the number only, e.g. `1961/3000`),
  because a single rectangle spanning `Drive Disc Storage [ 1961/3000 ]` fails OCR.
- `agent-en-1920x1080` — Agent Equipment tab preview panel. Uses `rowAnchor` to locate the level
  pill and shift the stat rows for one-line or two-line disc titles automatically. The editor draws
  the resolved (shifted) rectangles on whichever capture is loaded and shows the measured anchor
  offset in the overlay legend, so you can calibrate on the two-line capture and verify on the
  one-line capture (or edit either — changes are stored in the two-line seed coordinates).

Editor tips:

- Click a rectangle/point to select it. Ctrl+click toggles, Shift+click adds; drag any selected
  target (or use the arrow keys, Shift = 10 px) to move all selected targets together.
- Drag the white square handles on a single selected rectangle to resize it. X1/Y1/X2/Y2 edit the
  primary target.
- Yellow dots are the disc grid cell centers: drag any dot to move the whole grid
  (`driveDiscOffset`). Drag the yellow squares halfway between the first two dots of the first
  row/column to change column/row spacing (`driveDiscStep`); the first cell stays anchored.
  With `driveDiscStep` selected, arrow keys fine-tune the spacing by 1 px.
- **Add point…** / **Add rect…** add a new named target at the screen centre (for example
  `discSlot7`, `scrollBarTop`, `listWheelArea`); drag it into place. **Remove** deletes the selected
  target. `agent-en-1920x1080` already ships with the six loadout slot points (`discSlot1`–`discSlot6`)
  and the left-list scroll points (`scrollBarTop`/`scrollBarBottom` at the scrollbar track,
  `listWheelArea` in the grid) as editable starting points. It also carries the in-game screen
  hints (`worldCameraHint`, `worldShortcutHint`) and the character menu (`characterMenuBaseButton`,
  `characterMenuBase`/`Skills`/`Equipment` OCR boxes) used to open storage (`B`) and the character
  screen (`C`) and to click `Base`.
- Use **Save profile** to write `Data\scan_profiles.json` (source and build output), then run
  `ZZZManager.exe --ocr-smoke --image <capture.png> --profile <name>` to check OCR values. The
  output also prints the parsed disc panel (`Disc panel: set "…" slot N; level …; substats N: …`).
