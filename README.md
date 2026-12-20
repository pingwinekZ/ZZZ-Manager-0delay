# ZZZ Manager

A local Windows tool that reads the English **Zenless Zone Zero** Drive Disc storage with computer
vision / OCR (PP-OCRv5) and will manage discs in game (lock / unlock / mark as discarded and
equip-in-game) for the zenless-optimizer companion site.

ZZZ Manager is a fork of [ZZZ-Scanner.Next](https://github.com/ZztIsolation/ZZZ-Scanner.Next)
(MIT, Copyright (c) 2025 TeaHeart), retargeted to .NET 10 and stripped down to an English-only
foundation. The optimizer web integration, Helper/Launcher, Chinese data/strings, fast-OCR shadow
tooling and the export/cleaning pipeline were removed. See [PLAN.md](PLAN.md) for the roadmap.

## Current status: M0 — calibration / capture tool

This milestone ships the foundation and a **calibration tool** that captures the 1920×1080 English
screenshots needed before any live-game automation is enabled:

- Game window detection (`ZenlessZoneZero` by default) with client size, DPI and capture backend
  reporting; refuses to run when the game needs elevation.
- GDI and DXGI desktop capture, click / wheel / drag input, selection-anchor scrolling and the
  visual preflight evaluators inherited from the upstream scanner (fail-closed checks included).
- PP-OCRv5 mobile recognizer runtime with a startup preflight (file presence, pinned SHA-256, ONNX
  session load).
- Calibration window: guided shot checklist, one-click / global-hotkey capture of the game client
  area (PNG + JSON sidecar), layout-profile overlay preview and an OCR test over the profile
  rectangles of a capture.
- English data: `Data/scan_profiles.json` (single `warehouse-en-1920x1080` profile; geometry is the
  upstream seed and must be verified against the calibration captures) and `Data/catalogs/`
  (English disc set names, agent names, stat labels).

> The layout profile coordinates and the expected English warehouse title (`Drive Discs`) are
> placeholders until the M0 calibration screenshots are reviewed.

## Requirements

- Windows 10/11 x64
- .NET SDK 10.0 (`net10.0-windows`, Windows Forms)
- The game running in English at 1920×1080 (windowed or borderless) for calibration captures

## Getting started

```powershell
# 1. Fetch the pinned PP-OCRv5 model (not tracked in Git; verifies SHA-256)
powershell -ExecutionPolicy Bypass -File scripts\fetch-ocr-model.ps1

# 2. Build
dotnet build ZZZManager.csproj -c Debug

# 3. Run the calibration tool
dotnet run --project ZZZManager.csproj -c Debug
# or
.\bin\Debug\net10.0-windows\ZZZManager.exe
```

### Capturing the calibration screenshots

1. Start the game, set the language to **English**, resolution **1920×1080** (windowed/borderless),
   and log in to an account with Drive Discs in storage.
2. Start ZZZ Manager and check the **Game window** panel: it should report `client 1920×1080`.
   If the game runs elevated, restart ZZZ Manager as administrator.
3. Select a shot in the checklist, arrange the game to match the instruction and press
   **Ctrl+Shift+F9** (global hotkey — works while the game is focused) or click
   **Capture selected shot**. The tool brings the game to the front, captures the client area and
   saves `<timestamp>-<shot-id>.png` plus a `.json` sidecar into `calibration/captures/`.
4. The capture appears in the preview with the layout profile overlay. Use **Run OCR on preview**
   to see what PP-OCRv5 reads in each profile rectangle (an OCR model test, not required to save).
5. Capture the required shots:

   | Shot id | What to show |
   |---|---|
   | `warehouse_selected_unlocked` | Drive Disc Storage, unlocked disc selected (not discarded), detail panel visible |
   | `warehouse_selected_locked` | Same screen, locked disc selected |
   | `warehouse_selected_discarded` | Same screen, unlocked disc selected that is marked as discarded |
   | `lock_key_hint` | Bottom-right `T Lock` / `T Unlock` key hint |
   | `discard_key_hint` | Bottom-right `R Discard` / `R Remove Discard` key hint |
   | `agent_name_header` | Agent Details → Base Stats screen: agent name in the AGENT INFO header / agent bar (the Equipment tab does not show the name) |
   | `agent_equipment_screen` | Agent Details → Equipment tab: disc loadout with a disc selected and its detail preview |

   Optional extras are listed in the tool: `warehouse_top_count`, `discard_locked_confirm`
   (popup shown when pressing R on a locked disc — a disc cannot be locked and discarded at the
   same time), `agent_slot_list`, `equip_replace_button`, `owner_switch_prompt`. Confirmed English
   UI facts are recorded in [calibration/FINDINGS.md](calibration/FINDINGS.md).

`calibration/captures/` is gitignored — captures never leave your machine unless you copy them.
The JSON sidecar records the shot id, client geometry, DPI, capture backend, image SHA-256 and
capture health score.

### Command line

```text
ZZZManager.exe                                          Open the calibration window.
ZZZManager.exe --list-shots                             List calibration shot ids.
ZZZManager.exe --preflight [--process name] [--backend gdi|dxgi] [--out dir]
                                                        JSON report: profiles, OCR model, game window.
ZZZManager.exe --capture <shot-id> [--process name] [--backend gdi|dxgi] [--out dir]
               [--profile name] [--note text] [--no-front]
                                                        Capture a shot without opening the window.
ZZZManager.exe --ocr-smoke [--image <png>] [--profile name]
                                                        Load the OCR runtime and optionally OCR a capture.
```

## Project layout

| Path | Purpose |
|---|---|
| `Program.cs` | Entry point: WinForms calibration window and CLI commands. |
| `Ui/MainForm.cs` | Calibration / capture window. |
| `Calibration/` | Shot checklist, capture service, metadata, overlay renderer, OCR inspector. |
| `Core/` | Paths, app info, colour math, JSON defaults. |
| `Interop/NativeMethods.cs` | Win32 P/Invoke (window metrics, input, DPI, hotkeys, elevation check). |
| `Ocr/` | PP-OCRv5 recognizer wrapper (`PaddleOcrRecognizer`), model preflight, diagnostics. |
| `Scanning/` | Game window, GDI/DXGI capture sources, click/wheel/drag input, selection-anchor scrolling, scan profile, visual probe and warehouse preflight evaluators. |
| `Data/scan_profiles.json` | English 1920×1080 layout profile (coordinates, colours, OCR rectangles, preflight policy). |
| `Data/catalogs/` | English disc set names, agent names and stat labels (see its README). |
| `Resources/models/` | PP-OCRv5 ONNX model (downloaded, gitignored) and character dictionary. |
| `scripts/fetch-ocr-model.ps1` | Pinned model download + SHA-256 verification. |
| `calibration/` | Notes for the capture folder (captures themselves are gitignored). |

## Attribution and license

MIT — see [LICENSE](LICENSE) and [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
Derived from ZZZ-Scanner.Next (Copyright (c) 2025 TeaHeart). PP-OCRv5 (PaddleOCR) and its model are
Apache-2.0. Zenless Zone Zero is a trademark of miHoYo/HoYoverse; this project is not affiliated
with or endorsed by them.
