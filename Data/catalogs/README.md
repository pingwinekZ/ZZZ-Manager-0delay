# English catalogs

These files hold the English game data used by ZZZ Manager for OCR correction and fingerprint
matching. They replace the upstream Chinese dictionaries (`drive_discs.json`, `stat_rules.json`).

| File | Source | Contents |
|---|---|---|
| `disc_names_en.json` | `zenless-optimizer-0delay/packages/zzz/dm-localization/src/assets/locales/en/discNames_gen.json` | ZOD set key → English set name shown in game (`HormonePunk` → `Hormone Punk`). |
| `character_names_en.json` | `.../locales/en/charNames_gen.json` | ZOD agent key → English name shown in game (`ZhuYuan` → `Zhu Yuan`). |
| `stat_labels_en.json` | `zenless-optimizer-0delay/packages/zzz/consts/src/{common,disc}.ts` | Disc stat key → English label, slot main-stat key lists, substat key list. |

`stat_labels_en.json` is written from the site's shared constants. The exact in-game English
wording (for example whether slot 5 shows `Physical DMG Bonus` or `Physical DMG Boost`) is
confirmed from the 1920×1080 calibration screenshots before OCR matchers rely on it.

`Core/GameCatalogs.cs` loads these files at startup for validation (`/equip` agent keys) and
matcher/display use. The catalogs are copied into `Data/catalogs/` in the build output by
`ZZZManager.csproj`.
