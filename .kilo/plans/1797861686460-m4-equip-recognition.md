# M4 plan: /equip recognition (agent-name OCR, cycling, Equipment tab, slot list, tile/preview matching)

Scope: recognition only. Execution (Equip/Replace, prompts, unequip, verification) is M5.

## Goal
Implement `/equip` recognition path: open character screen, OCR agent name, cycle agent bar to target, open Equipment tab, select slot, locate+verify disc via tile/preview matching. No key presses beyond navigation needed for recognition; fail closed.

## Screenshot needs (1920x1080 English)
Already captured: agent_name_header (2), agent_equipment_screen (many), agent_slot_list (1).
Still needed for calibration/validation:
1. Agent Details with Base Stats tab showing header for 3-5 distinct agents (full + wrapped names) — for agent-name OCR template.
2. Agent bar with target portrait highlighted/selected at left/right edges — cycling bounds.
3. Equipment tab with empty slot and occupied slot (all 6 slot positions) — slot hit targets.
4. Equipment disc grid scrolled to top/middle/bottom with scrollbar visible — paging geometry.
5. Selected-disc preview with one-line title and wrapped two-line title — rowAnchor validation.
6. Owner-switch popup "currently equipped by X. Switch?" — for M5 (recognition of popup text).
7. Disc grid tile with rarity/level badges — tile matching.

## Implementation tasks
- Add agent-name OCR region + catalog mapping (charNames_gen.json) and cycling logic (left/right arrows) with bounds detection.
- Equipment tab navigation: open Details→Equipment, tab focus.
- Slot selection by slot number; open slot disc list.
- Disc location in list: set filter when reliable, else page-by-page scroll using scrollbar thumb (reuse warehouse scrollbar logic).
- Tile/preview matching using existing DiscPanelInterpreter + fingerprint (set/slot/rarity/level/main/substats).
- Return recognition result (found/not_found/ocr_error/ui_error) without acting; dry-run safe.
- Add unit tests for agent name parsing and tile matching.

## Risks
- Agent header exact format (faction + name) must be confirmed.
- Wrapped title rowAnchor already handled; verify on new captures.
- Set filter reliability unknown; fallback to paging.

## Validation
- --ocr-smoke on captures prints agent name + matched fingerprint.
- Dry-run /equip job reports found/not_found correctly.
