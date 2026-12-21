# Calibration findings (English 1920×1080 client)

Facts confirmed from the first calibration captures (2026-12-20, GDI capture, 1920×1080, DPI 96,
game text in English). These drive the layout profile and the later scan/executor milestones.

## Drive Disc Storage screen

- Header (top-left): `Drive Disc Storage [ 1961/3000 ]` — title plus `[ current / capacity ]`.
- Grid: 9 columns × 4 visible rows; selected tile has a yellow/green outline; tiles show rarity
  letter, level (`Lv. 15`), equipped-by badge (top-right) and state badges (bottom-right: lock,
  discard).
- Detail panel (right, under `DETAIL`): disc name wraps onto two lines (e.g. `Bloodwing` /
  `Nocturne [ 1 ]`), then slot number, set icon, rarity `S`, `Lv. 15/15`, `Main Stat` (+ value),
  `Sub-Stats` (4 rows, value right-aligned, upgrade counter like `PEN +3` / `ATK +2` in orange),
  `Set Effect`, then the discard (trash) and lock icon buttons and a `View` button.
- Sub-stat labels seen: `PEN`, `CRIT DMG`, `CRIT Rate`, `ATK`, `HP`, `DEF` (the orange `+n`
  upgrade counter follows the label, e.g. `PEN +3`, `ATK +2`; an upgraded stat row can OCR as the
  label alone if the counter is cut off).
- Values use thousands separators (`2,200`) and `%` for percentages (`4.8%`).
- OCR quirks handled by `Scanning/DiscPanelText.cs`:
  - A Level-0 disc can have only **3 substats**. The 4th row then shows the `Set Effect` heading
    (sometimes truncated, e.g. `et Effect`) and an empty value; that row is ignored and the disc
    keeps 3 substats. `+n` upgrade counters and the `Set Effect` heading are also stripped/ignored.
  - The closing slot bracket is sometimes read as `1` (`Feathered Fate [51` means slot `[5]`,
    `[61` means `[6]`) or dropped; the parser strips a misread trailing bracket when it follows a
    slot digit and extracts slots 1–6. Set-name keys ignore spaces/punctuation (`Bunnyin` =
    `Bunny in`).

## M2 verify-only scan findings (2026-12-21)

- The English detail panel omits `%` on percent stat labels: the `DEF` row shows `14.4%` and the
  `ATK` row shows `6%`. The `%` on the value tells flat (`def`, `atk`) and percent (`def_`, `atk_`)
  keys apart; `DiscPanelInterpreter` resolves with that hint.
- The orange counter is the number of level-up rolls; total `upgrades` = counter + 1, which always
  equals the roll count derived from the displayed value (e.g. `PEN +3` and `36` = 4 rolls,
  `ATK +1` and `38` = 2 rolls).
- Main-stat values use a thousands comma (`2,200` = 2200, not 2.2).
- PP-OCRv5 runs a Chinese model even on the English UI and occasionally emits full-width
  punctuation/numerals: the level-0 Bloodwing Nocturne [1] capture reads the main stat value as
  `：550` (U+FF1A) instead of `550`. `DiscPanelText.TryParseStatValue` applies NFKC and trims
  stray edge punctuation before parsing. When the value still cannot be parsed, the slot's
  allowed main-stat keys disambiguate labels like `HP` (slot 1 = flat `hp`, slot 4–6 = `hp_`);
  the panel still fails closed on the unreadable value.
- Set names are matched with a conservative edit-distance fallback after exact matching: a
  one-edit OCR slip on a long set name (`Bloodwingo Nocturne` → `Bloodwing Nocturne`) resolves
  when the runner-up catalog entry is at least two edits farther away; short or ambiguous names
  stay unknown.
- Detail-panel state probes at 1920×1080 (profile points `lockButton` [1523,838],
  `trashButton` [1444,838], `rarityBadge` [1433,414]): an active (locked / discarded) button has a
  light-gray circle with a dark glyph (median luminance in a 40×40 box ≈ 89–141) while an inactive
  button is dark with a bright glyph (≈ 0–12); threshold 50 separates them. The rarity badge's
  saturated pixels average to the profile rarity colors (S ≈ (242,181,22)).
- The Drive Disc Storage grid auto-scrolls the list when a disc in the top visible row or the
  bottom visible row is selected while the list is not at that end (this cannot be disabled).
  The scan walk avoids both edge rows: at the list top it reads rows 1–3, then scrolls two rows
  per step and reads only rows 2–3, and at the list bottom it also reads row 4 (safe there).
- Panel-change waits use a dense probe over `panelChangeProbeRect`: a 2 px luminance grid with a
  ≥28-level difference threshold (at least 8 changed samples). The earlier 4×12 sparse signature
  missed one-digit/substat differences on similar discs and fell through to the 1.2 s load
  timeout, making those cells ~1 s slower. The scanner now logs the timing summary and any slow
  cells (≥300 ms panel wait or timeout).
- Scrolling is verified from the list scrollbar thumb, not from row pixels: the thumb is a solid
  light-gray bar (≈ RGB 128,128,128) in the strip at x≈1364–1367 between arrow marks at
  y≈224–229 and y≈874–879. The profile points `scrollBarTop` [1366,242] and `scrollBarBottom`
  [1366,862] bound the sampled track; the thumb's subpixel top/bottom (luminance-weighted
  centroid, threshold 45% of `colors.scrollBar`) gives a height of ≈365 px at 57 discs / 4 visible
  rows and ≈12 px at 1961 discs. One wheel notch moves one row, shifting the thumb by
  thumb-height / visible-rows ≈ 88 px at 57 discs and ≈3 px at 1961 discs; two-row scrolling uses
  two 1-row notches. Row-pixel signatures were ambiguous on near-identical disc rows, so the walk
  decides scroll movement from the thumb displacement and fails closed if the thumb is missing or
  the shift is not clearly 0, 1 or 2 rows.
- `--ocr-smoke --image` on the three warehouse captures prints the fingerprint and state:
  unlocked → `locked=false, discarded=false, rarity=S`; locked → `locked=true, discarded=false`;
  discarded → `locked=false, discarded=true`.

## Disc states and key hints

- Key hints are at the bottom-right of the storage screen: `R Discard` / `T Lock` for a normal
  unlocked disc; `T Unlock` for a locked disc; `R Remove Discard` for a discarded disc.
- A disc can **not** be locked and marked as discarded at the same time:
  - Locking a discarded disc clears the discard mark and locks it.
  - Pressing `R` (Discard) on a locked disc opens the confirmation popup
    `This Drive Disc is locked. Switch it to discarded status?` with `Cancel` / `Confirm`.
- Lock state is visible as a lock badge on the tile and on the lock button in the detail panel;
  discard state is visible as a red discard badge on the tile and on the trash button.

## Agent screens

- The agent name is **not** shown on the `Equipment` tab. It is shown on the agent Details screen
  with the `Base Stats` tab selected: `AGENT INFO` header contains faction + name (e.g. `Robin`)
  and the agent bar of portraits sits at the top.
- Tabs at the bottom of the Details screen: `Base Stats`, `Skills`, `Equipment` (the selected tab
  is highlighted yellow).
- Equipment tab / slot list: disc list on the left, selected disc detail in the middle (two-line
  name, `Lv. 15/15`, `Main Stat`, `Sub-Stats`, `Set Effect`), disc loadout (6 slots) on the right.
  Top bar: `Filter`, `R` (trash), `T` (lock), `L Dismantle`, `Drive Disc Customization`.
  Bottom bar: `L Compare`, `Recommend`, `Unequip All`, `Remove` or `Replace` (when a different disc
  is selected), `Enhance`.
- Owner-switch confirm popup: `<Disc set> [ 1 ] is currently equipped by <Agent>. Switch?` with
  `Cancel` / `Confirm` (the current owner's name is highlighted in orange).

## Agent Equipment preview panel (calibration profile `agent-en-1920x1080`)

- The selected disc preview in the middle of the Equipment tab has a 4×5 visible disc grid on the
  left (4 columns, 5 rows) and a detail panel on the right (disc title, level pill, main stat row,
  four sub-stat rows).
- The disc title can be one line (`Yunkui Tales [ 1 ]`) or two lines (`Bunny in Wonderland` /
  `[ 1 ]`). A wrapped title pushes the level pill and every stat row below it down by the same
  amount (33 px at 1920×1080); row heights stay the same.
- Because of that shift, the profile uses `rowAnchor` instead of separate profiles per title
  length: the dark level pill is located in a vertical search band, the title lines are laid out
  between the fixed title top and the gap above the pill, and every other preview rectangle is
  shifted by the measured offset.
- Wrapped labels (e.g. `Anomaly Proficiency` with `+1` on the next line) still fit in the same
  row height and are OCR'd line by line, then joined with spaces.
- The left disc grid has a vertical scrollbar at its left edge (track around x≈58, top/bottom
  arrows y≈140/925). The six loadout slots on the right sit at the hexagon positions
  (1239,319) (1558,319) (1134,540) (1663,540) (1239,761) (1558,761); these are stored as
  `discSlot1`–`discSlot6`, `scrollBarTop`/`scrollBarBottom` and `listWheelArea` points in the
  profile (editable/movable in the calibration editor).
- Disc detail panel notes apply here too: a Level-0 disc may have only 3 substats (`Set Effect`
  row ignored), and the title's `]` may OCR as `1` (e.g. `Feathered Fate [51` = slot 5).
