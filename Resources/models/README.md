# OCR Model

`PP-OCRv5_mobile_rec_infer.onnx` lives in this folder at build/run time but is **not** tracked in Git.

Fetch it with the pinned download script (verifies SHA-256):

```powershell
powershell -ExecutionPolicy Bypass -File scripts\fetch-ocr-model.ps1
```

- Expected SHA-256: `70ca955eba4729651da42e7cbcc69aaf41a601939ee5ffaa7a90efdfcd13db6d`
- Source: ZZZ-Scanner.Next release asset `ocr-model-ppocrv5` (PaddleOCR PP-OCRv5 mobile recognizer)
- `characterDict.txt` is tracked and holds the recognizer's character dictionary.

`ZZZManager.csproj` copies this folder (`Resources\models\**`) to the build output. The runtime
preflight (`OcrModelPreflight`, exposed as `ZZZManager.exe --preflight`) fails closed when the model
is missing, has an unexpected hash or fails to load into ONNX Runtime.
