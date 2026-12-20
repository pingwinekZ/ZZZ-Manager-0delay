using System.Security.Cryptography;
using ZZZManager.Core;

namespace ZZZManager.Ocr;

public sealed record OcrModelStatus(
    bool Ok,
    string Summary,
    string ModelPath,
    string DictPath,
    bool ModelExists,
    bool DictExists,
    string ModelSha256,
    bool ExpectedHashMatches,
    string Detail);

/// <summary>
/// Startup preflight for the PP-OCRv5 recognition runtime. The model is not tracked in Git; it is
/// downloaded by scripts/fetch-ocr-model.ps1. A missing file, an unexpected hash or an ONNX
/// session that fails to load all fail closed.
/// </summary>
public static class OcrModelPreflight
{
    public const string ExpectedModelFileName = "PP-OCRv5_mobile_rec_infer.onnx";
    public const string ExpectedModelSha256 = "70ca955eba4729651da42e7cbcc69aaf41a601939ee5ffaa7a90efdfcd13db6d";
    public const string DownloadHint = "Run scripts/fetch-ocr-model.ps1 (or download PP-OCRv5_mobile_rec_infer.onnx from the official release) and rebuild.";

    public static OcrModelStatus Check(bool loadSession)
    {
        var modelPath = AppPaths.ModelFile;
        var dictPath = AppPaths.CharacterDictFile;
        var modelExists = File.Exists(modelPath);
        var dictExists = File.Exists(dictPath);
        var sha256 = "";
        var hashMatches = false;

        if (modelExists)
        {
            using var stream = File.OpenRead(modelPath);
            sha256 = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
            hashMatches = string.Equals(sha256, ExpectedModelSha256, StringComparison.OrdinalIgnoreCase);
        }

        if (!modelExists)
        {
            return new OcrModelStatus(false,
                "OCR model missing: " + ExpectedModelFileName,
                modelPath, dictPath, false, dictExists, sha256, false,
                "The PP-OCRv5 model file was not found next to the app. " + DownloadHint);
        }

        if (!dictExists)
        {
            return new OcrModelStatus(false,
                "OCR character dictionary missing",
                modelPath, dictPath, true, false, sha256, hashMatches,
                $"The character dictionary was not found at {dictPath}.");
        }

        if (!hashMatches)
        {
            return new OcrModelStatus(false,
                "OCR model hash mismatch",
                modelPath, dictPath, true, true, sha256, false,
                $"Expected SHA-256 {ExpectedModelSha256} but found {sha256} (or an unexpected build). Replace the model with the official release file.");
        }

        if (loadSession)
        {
            try
            {
                using var recognizer = new PaddleOcrRecognizer(modelPath, dictPath, intraOpThreads: 2);
            }
            catch (Exception ex)
            {
                return new OcrModelStatus(false,
                    "OCR runtime failed to load the model",
                    modelPath, dictPath, true, true, sha256, true,
                    $"{ex.GetType().Name}: {ex.Message}");
            }
        }

        return new OcrModelStatus(true,
            $"PP-OCRv5 mobile recognizer ready (sha256 {sha256[..12]}…)",
            modelPath, dictPath, true, true, sha256, true,
            $"Model: {modelPath}{Environment.NewLine}Dictionary: {dictPath}");
    }
}
