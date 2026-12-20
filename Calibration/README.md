# Calibration captures

The calibration tool saves every shot here as `<timestamp>-<shot-id>.png` with a matching
`<timestamp>-<shot-id>.json` sidecar.

This folder's contents are **local only** (`calibration/captures/` is gitignored). Share captures
only if you choose to.

Required shots (see `Calibration/CalibrationChecklist.cs` for the full list and instructions):

- `warehouse_selected_unlocked` — Drive Disc storage with an unlocked, not discarded disc selected
- `warehouse_selected_locked` — same screen with a locked disc selected
- `warehouse_selected_discarded` — same screen with an unlocked disc marked as discarded
- `lock_key_hint` — lock button prompt including its key cap
- `discard_key_hint` — discard button prompt including its key cap
- `agent_equipment_screen` — agent equipment screen with the header name and a selected disc
- `agent_bar` — agent screen with the agent name in the header/agent bar

Optional: `warehouse_selected_locked_discarded`, `warehouse_top_count`, `agent_slot_list`,
`equip_replace_button`, `owner_switch_prompt`.

Sidecar fields: `shotId`, `shotTitle`, `requiredShot`, `note`, `capturedAt`, `appVersion`,
`processName`, `profileName`, `clientX/Y/Width/Height`, `dpi`, `captureModeRequested`,
`captureModeActive`, `captureFrameBackend`, `imageWidth/Height`, `imageFile`, `imageSha256`,
`captureMilliseconds`, `totalMilliseconds`, `captureHealthPassed`, `captureHealthScore`,
`meanLuminance`, `edgeDensityPermille`, `log`.
