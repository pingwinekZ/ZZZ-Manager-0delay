# Third-party notices

ZZZ Manager is built on and bundles work from the following projects.

## ZZZ-Scanner.Next

- Source: https://github.com/ZztIsolation/ZZZ-Scanner.Next
- License: MIT, Copyright (c) 2025 TeaHeart (see `LICENSE`)

This repository is a fork of ZZZ-Scanner.Next. The window detection, GDI/DXGI capture,
click/wheel input, selection-anchor scrolling, visual probe/preflight evaluators and the
PP-OCRv5 recognition wrapper originate from that project. The upstream English README and
Chinese-only data (optimizer integration, Helper/Launcher, export/cleaning pipeline) were removed
or replaced in this fork.

## PP-OCRv5 recognition model and dictionary

- Model: `PP-OCRv5_mobile_rec_infer.onnx` from the ZZZ-Scanner.Next release asset
  `ocr-model-ppocrv5`, originally published by the PaddleOCR project.
- Dictionary: `Resources/models/characterDict.txt` (PaddleOCR character dictionary).
- Project: https://github.com/PaddlePaddle/PaddleOCR
- License: Apache License 2.0

The ONNX model is **not** tracked in this repository. Run `scripts/fetch-ocr-model.ps1` to download
the pinned file and verify its SHA-256:
`70ca955eba4729651da42e7cbcc69aaf41a601939ee5ffaa7a90efdfcd13db6d`.

## NuGet packages

| Package | License |
|---|---|
| `Microsoft.ML.OnnxRuntime` | MIT |
| `Vortice.Direct3D11` | MIT |
| `Vortice.DXGI` | MIT |

## English game-data catalogs

`Data/catalogs/disc_names_en.json`, `character_names_en.json` and `stat_labels_en.json` hold English
names and stat labels taken from the zenless-optimizer-0delay dataset
(`packages/zzz/dm-localization` and `packages/zzz/consts`). They are data derived from the game's
localized text and the community data set that project aggregates.

Zenless Zone Zero is a trademark of miHoYo/HoYoverse. This project is not affiliated with or
endorsed by miHoYo/HoYoverse.
