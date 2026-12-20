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

Sidecar fields: `shotId`, `shotTitle`, `requiredShot`, `note`, `capturedAt`, `appVersion`,
`processName`, `profileName`, `clientX/Y/Width/Height`, `dpi`, `captureModeRequested`,
`captureModeActive`, `captureFrameBackend`, `imageWidth/Height`, `imageFile`, `imageSha256`,
`captureMilliseconds`, `totalMilliseconds`, `captureHealthPassed`, `captureHealthScore`,
`meanLuminance`, `edgeDensityPermille`, `log`.

See [FINDINGS.md](FINDINGS.md) for the English UI facts confirmed from these captures.
