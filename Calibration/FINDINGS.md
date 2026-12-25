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

## In-game Drive Disc filter findings (2026-12-22)

- The warehouse header count shows the **filtered** count (`17/3000` with two partitions selected
  vs `1961/3000` unfiltered), so filtered scans never compare against the full inventory count.
- A filter applies immediately while the drawer is open (header count and list update at once).
  **Reset** clears partitions and sets together; the drawer can stay open after Reset.
- At least 4 sets can be selected in one Filter Sets dialog session; the grid holds 32 sets in
  8 rows × 4 columns and scrolls with the mouse wheel (3 visible rows). Tile selection is shown by
  a yellow check mark `(254,222,0)`, not by tile position.
- Selected controls (partition buttons, set rows, active Filter button) are blue
  `(0,139,255)`; the active Filter button is dimmed while the drawer is open but keeps the blue
  dominance (`B>=100`, `B-R>=50`, `B-G>=25`).
- The drawer open/close button (red X) is detected by red fraction (~0.70–0.76 open vs 0 closed);
  the Filter Sets dialog has its own red close button and Reset / Confirm Filter buttons.
- The warehouse drawer shows `Set - MainStat ×count` rows for each selected set, pushing the
  Partition section down by 47 px per row. This is why partitions are always selected before
  sets (the profile partition points are measured in the reset drawer layout).
- The agent slot-list filter drawer has the same Filter Sets dialog but no partition section:
  only the set portion is applied (the clicked loadout slot already limits the list). Its funnel
  button sits at the top-left (`[207,46]`, active probe `[187,25,229,68]`).
- After a game update the Filter Sets tiles show a count badge and the set names moved up by
  about 13 px inside the tile (`nameRectOffset` changed from `[5,104,145,141]` to
  `[5,91,145,126]`). The name area holds up to two lines; single-line names sit between them.
  Old captures use the old offset. If the OCR text is only one line (for example `Melody` or
  `Blade Song`), the matcher resolves a unique partial name; ambiguous pieces like `Electro`
  fail closed. The dialog page log shows unmatched cells as `?<raw OCR text>`.
- Set tiles use two-line grey set names; `FilterProbe.FindTextLineBands` splits them into single
  OCR lines before matching names to the catalog (all 12 tile names in the capture resolve, and
  the drawer row `Monument of the Star - DEF× 17` resolves to `MonumentOfTheStar`).
- Occupied grid cells have a bright tile icon (luminance > 90 fraction > 0.2 around the cell
  center ±30 px); empty cells score 0. Filtered lists that fit one page have no scrollbar thumb.
- The Filter Sets dialog opens already scrolled to the top (no scroll-to-top step). One wheel
  notch moves the tile grid only a small distance, so paging sends `visibleRows` (3) notches,
  waits for the grid pixels to settle, and treats an unchanged settled grid as the list bottom
  (wheel at the bottom can bounce back to the same content). Page names are logged.
- The filter UI reacts slowly: clicks need a settle delay (600 ms for drawer/button clicks,
  700 ms before and after each set-tile click, 120 ms between wheel notches).
- Live `--filter-test` and the GUI **Test filter** button passed for warehouse and agent
  (apply, verify, reset, empty verified) on 2026-12-22. The live `--all-sets` test (all 32
  catalog sets across every dialog page) passed after the `nameRectOffset` update.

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
- The agent-name header at 1920×1080 is isolated by profile rectangle
  `agentNameHeader` `[1035, 272, 1520, 352]` (below the faction line, above the specialty/nickname
  line). Names can wrap onto two lines (`Alexandrina` / `Sebastiane`), so the recognizer segments
  bright rows into individual lines and OCRs each line separately. Feeding both lines to the
  single-line PP-OCR recognizer at once produces garbage (`Aebanirinea`); pre-upscaling with
  nearest-neighbor hurt more than it helped because PP-OCR always resizes to 48 px height.
  Tight grayscale line crops with padding read all 29 header captures exactly; an Otsu-binarized
  pass is kept as a fallback.
- Tabs at the bottom of the Details screen: `Base Stats`, `Skills`, `Equipment` (the selected tab
  is highlighted yellow).
- Equipment tab / slot list: disc list on the left, selected disc detail in the middle (two-line
  name, `Lv. 15/15`, `Main Stat`, `Sub-Stats`, `Set Effect`), disc loadout (6 slots) on the right.
  Top bar: `Filter`, `R` (trash), `T` (lock), `L Dismantle`, `Drive Disc Customization`.
  Bottom bar: `L Compare`, `Recommend`, `Unequip All`, `Remove` or `Replace` (when a different disc
  is selected), `Enhance`.
- After clicking the `Equipment` tab the screen can show only the character and the six-slot drive
  disc wheel, with no disc list on the left. One of the six disc slots must be clicked first to
  display the disc list. Automation must wait for the tab transition to finish before clicking the
  slot (change baseline captured before the click, then settle after the change) or the slot click
  lands while the tab is still animating and is ignored.
- The agent Equipment disc list is a fixed 4-column × 5-row viewport with **no game-forced
  auto-scroll**: every wheel notch scrolls one row, so scanning advances a full page by rolling
  the wheel 5 notches (`listWheelArea`). Scroll movement and the bottom of the list are detected
  from the list scrollbar thumb (same `WarehouseScrollbarProbe`/`WarehouseScrollMotion` logic as
  the warehouse): the thumb lives at x≈58 with arrow marks at y≈133–138 and 941–946, so the
  profile track points are `[58,150]`/`[58,930]` (excluding the arrows). When no thumb is visible
  the list fits the viewport and is already at the end. Grid-pixel probes alone are unreliable
  here because hover/selection animations change the grid even without scrolling, which produced
  phantom extra pages.
- Owner-switch confirm popup: `<Disc set> [ 1 ] is currently equipped by <Agent>. Switch?` with
  `Cancel` / `Confirm` (the current owner's name is highlighted in orange).

## M5 equip execution points and probes (agent-en-1920x1080)

- Details tabs: the selected tab is highlighted yellow-green. `equipmentTab` center is
  `[1652, 996]`; `baseStatsTab` center is `[1152, 996]` (the `Base Stats` tab is visible on both
  the Base Stats and Equipment overview screens, but hidden while a slot list is open).
- Bottom middle action button rectangle `equipActionButton` `[1385, 1000, 1620, 1060]` reads
  `Equip` (empty slot), `Replace` (different disc selected) or `Remove` (the selected disc is the
  equipped one). Raw OCR verified on captures: `Replace` on `equip_replace_button`, `Remove` on
  `agent_filter_applied`. Left button is `Unequip All`, right button is `Enhance`.
- Bottom bar rectangle `bottomTabs` `[980, 960, 1840, 1060]` reads `Base Stats Skills Equipment`
  on Base Stats / Equipment overview (tabs visible) and `Unequip ... Remove Enhance` on the slot
  list. Screen classification in M5 checks the agent name header first, then the tabs text, then
  the action button label.
- Owner-switch prompt: text rectangle `ownerSwitchPrompt` `[420, 495, 1500, 560]` reads
  `Yunkui Tales [1] is currently equipped by Yidhari. switch?`. Button centers are
  `ownerSwitchConfirm` `[1112, 627]` and `ownerSwitchCancel` `[786, 627]`. The green Confirm icon
  is centered at `ownerSwitchConfirmIcon` `[1003, 626]`; the green-pixel fraction in a ±30 box is
  0.176 on the prompt capture and 0.0 on the other equipment captures (threshold 0.05).
- M5 hardcoded keys: `C` opens the character screen, `ESC` returns from a slot list; `T`/`R`
  remain lock/discard in the warehouse.
- `C` and `B` work only in the in-game world screen (the overworld view with the top-right menu
  icons and `L Camera` / `Tab Shortcut Wheel` hints at the bottom-left). Navigation first leaves
  known menus with `ESC`, then presses `C` or `B`; unknown screens fail closed with no input.
- In-game world screen probes: `worldCameraHint` `[65, 955, 240, 1005]` reads `Camera` and
  `worldShortcutHint` `[65, 1012, 340, 1060]` reads `Tab Shortcut Wheel` (OCR of the 2026-12-22
  in-game screenshot: `Camera Tab Shortcut Wheel`).
- `C` opens the character menu (selected agent art, agent list on the right, vertical `Base` /
  `Skills` / `Equipment` buttons, no top agent bar and no bottom tabs). Clicking `Base`
  (`characterMenuBaseButton` `[1140, 812]`) opens the Base Stats screen with the agent name
  header. Menu button OCR boxes: `characterMenuBase` `[1090, 788, 1220, 845]`,
  `characterMenuSkills` `[1105, 868, 1245, 926]`, `characterMenuEquipment` `[1095, 948, 1305, 1014]`
  (OCR on the 2026-12-22 character menu capture: `Base Skils Eqripment`; the parser tolerates OCR
  slips in these tokens and rejects the text when it contains `Stats`).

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
- The rarity badge (`S`/`A`/`B` circle) sits immediately left of the level pill and shifts with it:
  center x≈637, and center y = level-pill top + 22 px (two-line title: anchor 209 → badge 231;
  one-line title: anchor 176 → badge 198; badge bbox is 29×29). `DiscStateProbe` follows the
  detected level pill vertically and uses the `rarityBadge` point's X only, so the calibrated Y
  does not matter when the title wraps differently. The profile also carries
  `rarityS`/`rarityA`/`rarityB` colors. The Equipment preview has no per-disc lock/trash state
  buttons (the top-bar `R`/`T` icons are key hints at `[1200,54]`/`[1314,53]`; reading them only
  gives inactive=false and is not used in the Equipment fingerprint).
- Wrapped labels (e.g. `Anomaly Proficiency` with `+1` on the next line) still fit in the same
  row height and are OCR'd line by line, then joined with spaces.
- The left disc grid has a vertical scrollbar at its left edge (track around x≈58, top/bottom
  arrows y≈140/925). The six loadout slots on the right sit at the hexagon positions
  (1239,319) (1558,319) (1134,540) (1663,540) (1239,761) (1558,761); these are stored as
  `discSlot1`–`discSlot6`, `scrollBarTop`/`scrollBarBottom` and `listWheelArea` points in the
  profile (editable/movable in the calibration editor).
- Disc detail panel notes apply here too: a Level-0 disc may have only 3 substats (`Set Effect`
  row ignored), and the title's `]` may OCR as `1` (e.g. `Feathered Fate [51` = slot 5).
- On the Equipment tab the disc list is already filtered to the clicked loadout slot, so the
  disc's slot is known even when title OCR loses the whole bracket suffix (`FeatheredFate`,
  `FeatheredFate ]`, `FeatheredFate 1]`). The scanner passes the clicked slot as
  `expectedSlot`; a readable bracket still wins, and the fallback only fills a missing slot.
  `DiscPanelText.ParseTitle` also repairs a surviving closing bracket without an opening one.
- OCR slip repairs in the detail panel: stat labels get a conservative edit-distance repair only
  within the requested category (substats / percent vs flat, single clear winner), so
  `AnomaiyProtlclency` resolves to `anomProf`; trailing stray punctuation after an upgrade counter
  (`CRIT DMG +2 .`) is ignored when stripping the counter. Roll-total errors that mention an
  unknown/missing substat are downstream of that row being skipped, not a roll-table mismatch.

## Drive Disc Customization (tuning) screens

Captured at 1920×1080 English on 2026-12-22 (`customization_main`, `stats_selection` slots 4/5/6,
`track_settings_cancel`/`replace`, `tuning_skip`, `tuning_results`). Geometry lives in
`Data/scan_profiles.json` under `agent-en-1920x1080.tune`.
- Customization main: two-line white title at standard rect `[1280,118,1780,185]` (lines at
y≈124-143 and 153-177; the `03 LEVEL` badge at x≈1790-1850 must stay outside the rect). The
partition description is grey text at `[1195,858,1740,915]` (lines y≈866-882 and 889-909; text is
dim, so thresholding at >170 misses it). Both are OCR'd line by line; reading them whole
single-line merges the lines. The set name card (`[965,944,1135,988]`, lines y≈952-966 and
968-979) is white, not grey, so the grey-text line finder alone reads only fragments; bright-line
bands (luminance ≥170) are needed as the first pass. The `Track Settings` button text sits at
x≈981-1096, y≈1012-1024 (rect `[940,985,1150,1045]`), lower than the Tune buttons (`Tune x01`
≈x1200-1500, `Tune x10` ≈x1527-1822, y≈958-1020).
- Stats Selection: title `Stats Selection` at `[790,209,1100,268]`; main-stat grid 2 cols × 5 rows
at centers `(699,330)` and `(998,330)` pitch 298/82; sub-stat grid centers `(1355,330)` and
`(1652,330)`; sub-stat counter `0/2` at `[1725,235,1800,285]` (bright text x≈1738-1783,
y≈249-270). Wrapped cell labels (`Anomaly Proficiency` split over two lines) fail single-line OCR;
per-cell bright-line splitting resolves them. Selected main stat cell is blue (blue fraction
≈0.87 vs ≈0.0 for unselected). Confirm pill center ≈(1331,945), Cancel ≈(1020,945).
- Track Settings dialog: title `Track Settings`; 4-column tile grid, 2 fully visible rows, cells
162×152, col pitch 177, row pitch 170, first cell center `(897,490)`; tile names OCR cleanly
(`Bunny in Wonderland`, `Yunkui Tales`, `Bloodwing Nocturne`, `Monument of the Star`, `Thorned
Rose`, `Feathered Fate`; an `EMPTY` tile is skipped). Bottom button reads `Cancel` when the
selected tile is the current set and `Replace` when a different set is selected (confirm rect
`[790,832,1120,902]`).
- Tuning animation: top-right `Skip` button at `[1630,20,1870,90]` (text ≈x1635-1864, y≈26-83).
  Tuning Results: title `Tuning Results:` at `[930,105,1200,170]`; `Return` bottom-right
  (`[1450,960,1740,1030]`, reads `Return`); Tune Again pill bottom-left (`[1000,960,1425,1030]`,
  OCR of the full pill includes the cost icon and garbles `Tune Partition 4 × 01` to
  `6 Partitlong ×01`, but the click rect center is inside the pill).
- Tuning Results has two layouts (confirmed 2026-12-23):
  - Selected partition result (earlier capture): left repeat button (`Tune Partition 4 × 01`) and
    bottom-right `Return` at `returnButtonRect` `[1450,960,1740,1030]` (center `(1595,995)`;
    OCR text `Return` at x≈1542–1652, y≈987–1008).
  - Random partition / 10-disc result (new live capture): no Tune Again button; one centered
    `Return` pill at `returnCenteredButtonRect` `[1250,955,1530,1035]` (center `(1390,995)`;
    OCR text `Return` at x≈1334–1444, y≈987–1008). The old bottom-right rect misses this button
    completely (OCR of `[1450,960,1740,1030]` returned only `0`), which caused the failed Return
    click. Title on this screen reads `Tuning Results:` at the existing `results.title` rect
    (OCR gives `Tuning Resuts`, still accepted by `LooksLikeTuningResults`).
  - The driver now OCRs both Return candidate rects and clicks the one that reads `Return`
    (`ClickReturnButtonAsync`), and verifies the repeat button reads Tune/Partition/x01 before
    clicking Tune Again; if only Return exists (random partition), `after: "again"` fails closed
    with `ui_error`.
- Partition wheel geometry (confirmed on 2026-12-23 live captures at 1920×1080): wheel center
  `(1514, 524)`; the six slot button centers are slot 1 `(1398, 363)`, slot 2 `(1315, 524)`,
  slot 3 `(1398, 685)`, slot 4 `(1631, 685)`, slot 5 `(1713, 524)`, slot 6 `(1631, 363)`
  (highlighted slot 4 green ring bbox is x 1575–1686, y 630–740, center `(1630.5, 685)`).
  The previous profile points were 25–73 px too high, so slot clicks missed the buttons. When a
  slot is selected the wheel shows a green `+` on that slot and the left card header changes to
  `Partition N` with its `Possible Main Stats`; the description under the wheel becomes
  `Guaranteed S-Rank Drive Disc for the selected partition` (line 1 x 1207–1749, so the OCR rect
  extends to x 1780), while the unselected state reads `for a random partition` (line 1 ends at
  x 1730). The `Orientation` button pill spans x≈947–1135, y≈731–773 (center ≈ `(1041, 752)`),
  lower than the earlier rect; `trackSettingsButton` center `(1045, 1015)` and the two Tune
  button centers `(1355, 994)` / `(1685, 994)` were already inside their pills.
- Main stat orientation rules (clarified 2026-12-23 with live captures): partitions 4-6 have a
  selectable main stat (options above) or a random main stat when none is oriented; partitions 1-3
  have one fixed main stat each (1 HP, 2 ATK, 3 DEF) and no selectable main stat. When a main stat
  is oriented on partition 4-6 the left card shows `Main Stat Orientation: <stat>` and the bottom
  area has one wide `Tune Partition N x 01` button (span x≈1285–1743, y≈958–1020; the existing
  `tuneButton01` center `(1355,994)` is inside it); there is no Tune x10 button. With a random
  main stat both Tune x01 and Tune x10 are shown.
- Tune x01 with an oriented main stat opens a confirmation overlay before the animation:
  title `Main Stat Oriented: CRIT Rate` at `[660,355,1270,435]` (text rows y≈382–406,
  x≈696–1223), materials row and `Consume the above materials to obtain ... [4] x1?`, and the
  bottom `Cancel` (text x≈773–881, y≈747–768) / `Confirm` (text x≈1066–1194, y≈747–768) buttons.
  Profile rects: `confirm.title` `[660,355,1270,435]`, `confirm.confirmButtonRect`
  `[1035,725,1225,790]` (center `(1130,757)`), `confirm.cancelButtonRect` `[745,725,910,790]`
  (center `(827,757)`). OCR on the capture reads `Main Stat Oriented: CRIT Rate`, `Confirm` and
  `Cancel`. The driver detects this screen (`TuneConfirm`), clicks `Confirm` to continue to the
  animation/`Skip`, and uses `Cancel` if navigation needs to leave the prompt.
- Click input on tune screens: the live run showed the cursor reach the Track Settings `Replace`
  button but the click was not registered. Clicks are now sent by moving the cursor to the target,
  waiting 120 ms for the game to process hover, then pressing/releasing with a 140 ms hold (plus
  80 ms settle). The Track Settings tile click has an 700 ms settle before the button label is read;
  the `Replace`/`Cancel` button is clicked up to twice (800 ms wait, screen detection, re-read the
  button label) if the dialog is still open. The button pill is at x≈790–1135, y≈830–900
  (click point `(955,867)` is inside).
- Tuning Results button timing: after the results screen appears, the in-game result animation
  keeps `Return` and `Tune Again` inactive for about 2 seconds; clicks during that time are ignored
  (the cursor sits on the button and nothing happens). The driver now logs the results screen,
  waits 2400 ms for the buttons to become active, and only then presses `Tune Again` or `Return`.
- Live game validation of the `/tune` flow passed on 2026-12-23 for set replace, partition/main
  stat selection, Tune x01/x10, Tuning Results and Return, including the 2400 ms result-button
  wait and the hover-settle click fix. `Tune Again` (`after: "again"`) was not confirmed live;
  the driver now checks that the results screen is left before accepting new results.

## Disc upgrade (Enhance) menu

Screenshots at 1920x1080 English (2026-12-24) show the upgrade flow from the agent Equipment slot
list. Geometry lives in `Data/scan_profiles.json` under `agent-en-1920x1080.upgrade`.
- The slot list bottom bar has `Unequip All` (x≈1110–1340), `Replace` (x≈1366–1596, the existing
  `equipActionButton` rect) and `Enhance` (x≈1622–1853, y≈995–1055) at the bottom right. The
  Enhance button upgrades the selected disc (equipped or not); the executor matches the target
  by set, slot, rarity, main stat and optional substats, and reads the bottom action button only
  to confirm that a disc is selected before clicking Enhance.
- The Enhance menu is a large dark modal. Title at top-left `<set> [slot]` (e.g. `Swing Jazz [6]`,
  text x≈252–509, y≈211–241); red X close pill at `[1616,181,1703,238]`.
- Progress bar pill y≈534–589, x≈917–1648: left cell shows the current level (digits at
  x≈991–1005, y≈552–571), middle cell shows the XP text (`0 / 1440`, `45800 / 7200`, or `MAX`),
  right cell shows the level after applying the added materials (digits at x≈1556–1582). A disc
  at the cap shows `15 | MAX | 15`.
- Status/hint line pill at y≈784–836 (text y≈793–820): `Hold to add materials continuously`
  (no materials added), `Randomly boost 4 stat(s)` / `1 new stat(s). Randomly boost 5 stat(s)`
  (materials added), or `The Drive Disc has reached its upgrade limit.` (level cap; Add and
  Upgrade are disabled).
- Bottom row: Credits at x≈1020–1170; `Add until next stage` pill x≈1175–1390, y≈840–892;
  `Upgrade` pill x≈1422–1636, y≈840–892. Material icons (green/blue/purple) sit above the row
  with counts `243/243`, `43/133`, `0/298`.
- Pressing `Add until next stage` selects EXP materials until the next stage: from level 3 with a
  0 XP bar it fills the bar to the maximum reachable level (screenshots show `45800 / 7200` and
  right level `15`), and the button can be pressed again for the following stage. `Upgrade` then
  applies the selected materials and raises the level. The executor presses Add until the right
  preview level reaches the target level (or the menu stops changing), then Upgrade, verifies the
  left level rose, and repeats until the target level is reached.
- Live validation of `POST /upgrade` on the game is still pending.

## Dismantle Drive Discs screens

Screenshots at 1920x1080 English (2026-12-25) show the dismantle flow. Geometry lives in
`Data/scan_profiles.json` under the `dismantle-en-1920x1080` profile (`dismantle` section).
- Entry buttons: in **Drive Disc Storage** (warehouse, title `Drive Disc Storage [2003/3000]`) the
  bottom-left `Dismantle` pill sits at `[190,890,540,980]` (OCR reads `Dismantle`). In the **Drive
  Disc creation menu** (Drive Disc Customization main screen, `Press the number to select a Drive
  Disc partition`, `Bunny in Wonderland`) the bottom-left `Dismantle` button is under the `Craft`
  button at `[40,985,230,1065]` (OCR can read `Disnantle`); the blue icon center is about
  `(121, 998)`.
- Dismantle Drive Discs screen: title `Dismantle Drive Discs N/300` at `[150,20,700,90]`; the left
  number is the selected count. Bottom-left button is `Quick Select` at `[130,995,410,1070]`
  (`Deselect` after selecting). Bottom-right `Dismantle` button (inside the detail panel) is at
  `[1570,865,1890,955]`. Top-right `Show Equipped` toggle is not used.
- Quick Select dialog: title `Quick Select` at `[560,270,920,360]`; red X close at
  `[1250,265,1360,360]`. `Select all discarded` button at `[660,455,920,512]` (a tighter rect around the label; the wider
  `[610,445,970,520]` includes the pill edges and OCR often returned only `elect l`); it is gray when not
  selected (blue fraction 0.0) and bright blue when selected (blue fraction 0.42 in the full
  button rect). The condition line `Drive Discs that meet the above conditions: N` is at
  `[610,675,1310,745]` (19 after selecting all discarded, 0 before). `Reset` and `Confirm` buttons
  at `[640,740,970,830]` and `[960,740,1280,830]` (`Confirm`).
- After `Confirm`, the Dismantle screen shows the same selected count (`Dismantle Drive Discs
  19/300`) and the bottom-left button reads `Deselect`.
- Pressing `Dismantle` shows the prompt `There are S-Rank Drive Discs among those selected.` /
  `Dismantle?` on two lines at `[470,470,1460,545]` and `[800,520,1120,585]`; `Cancel` and
  `Confirm` buttons at `[650,595,970,695]` and `[940,590,1270,700]` (`Confirm` OCRs as `confi`).
- The result screen title `Obtained` is at `[850,380,1080,505]`; its centered `Confirm` button is at
  `[785,675,1125,785]` (OCRs as `confim`). After confirming, the game returns to the Dismantle
  Drive Discs screen with 0 selected (expected; confirm live).
- OCR notes: the `Dismantle` button label OCRs as `Dismant`/`Disnantle` on some screenshots and
  `Select all discarded` OCRs as `select al icarded`; the text predicates accept these slips.
- Storage tab: pressing `B` opens storage on its last used tab, which can be another storage
  (for example the W-Engine Storage screen with title `W-Engine Storage [312/2000]`). The top-right
  storage tabs are W-Engine (yellow, selected in that screenshot), Drive Disc, and two more;
  the Drive Disc tab is the second icon, at the warehouse profile point `driveDiscTab`
  `[1547,170]` (1920x1080). The navigation OCRs the `warehouseTitle` rect, clicks that point when
  the title is another storage tab, and waits for `Drive Disc Storage`. The Dismantle button is
  only on the Drive Disc storage tab.
- Live validation of `POST /dismantle-discarded` on the game is still pending.

## Tune and upgrade cost / balance regions

Calibrated from 1600x900 English screenshots scaled to 1920x1080 and OCR-probed (2026-12-25).
Geometry is in `Data/scan_profiles.json`.
- Tune main screen: top bar shows three balances; the rightmost is the tuning currency (icon
  matches the Tune button cost icon). `tune.currencyBalanceRect` `[1685,16,1815,68]` OCRs
  `00000144` (parse digits, leading zeros ignored). Tune x01 cost number at
  `tune.tuneCost01Rect` `[1300,910,1390,975]` OCRs `3`; Tune x10 cost at
  `tune.tuneCost10Rect` `[1620,915,1710,965]` OCRs `30`. The left two top-bar balances are dim
  gray and OCR unreliably, so they are not used.
- Enhance menu: EXP material counters (selected/owned) at `upgrade.materialRects`
  `[1110,730,1210,770]`, `[1250,730,1345,770]`, `[1370,730,1480,770]` OCR as `0/343`, `0/133`,
  `0/298` (after Add: `243/343`, `43/133`, `0/298`); the separator can drop out (`07298`) or a
  digit can misread (`343` -> `243`), so unreadable counters are skipped by the cost check.
  Credits (owned/required) at `upgrade.creditsRect` `[1020,850,1260,900]` OCR as
  `12762676/0` or `12762676/68400Add`; the number pair is parsed with a `left/right` pattern.
- A `MAX` Enhance menu (disc at level 15) has no material counter text; those reads are
  unreadable and the upgrade returns `already_correct` before any cost check.
- Live validation of the cost/balance reads on the running game is still pending.
