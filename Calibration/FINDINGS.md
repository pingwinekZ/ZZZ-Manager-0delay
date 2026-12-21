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
