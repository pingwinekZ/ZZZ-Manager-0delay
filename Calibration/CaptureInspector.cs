using System.Drawing;
using System.Text;
using ZZZManager.Ocr;
using ZZZManager.Scanning;

namespace ZZZManager.Calibration;

public sealed record OcrRoiReading(string Key, Rectangle Rect, float Score, string Text);

public sealed record CaptureInspection(
    CaptureHealthResult CaptureHealth,
    IReadOnlyList<OcrRoiReading> Rois,
    string HeaderText,
    float HeaderConfidence,
    WarehouseHeaderProbeResult HeaderProbe,
    double OcrMilliseconds);

/// <summary>
/// Runs the PP-OCRv5 recognizer over the layout profile's detail-panel rectangles of a captured
/// client-area screenshot and evaluates the warehouse header probe. Used by the calibration tool to
/// confirm the English wording and coordinates before any live-game action is enabled.
/// </summary>
public static class CaptureInspector
{
    /// <summary>
    /// Maps a profile rectangle (1920×1080 client pixels) to image pixels of a capture.
    /// </summary>
    public static Rectangle ScaleProfileRect(ScanProfile profile, Rectangle profileRect, Size imageSize)
    {
        var sx = imageSize.Width / (double)profile.StandardScreen[0];
        var sy = imageSize.Height / (double)profile.StandardScreen[1];
        var x1 = (int)Math.Floor(profileRect.X * sx);
        var y1 = (int)Math.Floor(profileRect.Y * sy);
        var x2 = (int)Math.Ceiling(profileRect.Right * sx);
        var y2 = (int)Math.Ceiling(profileRect.Bottom * sy);
        var left = Math.Clamp(x1, 0, Math.Max(0, imageSize.Width - 1));
        var top = Math.Clamp(y1, 0, Math.Max(0, imageSize.Height - 1));
        var right = Math.Clamp(x2, left + 1, imageSize.Width);
        var bottom = Math.Clamp(y2, top + 1, imageSize.Height);
        return new Rectangle(left, top, right - left, bottom - top);
    }

    public static IReadOnlyList<OcrRoiReading> RecognizeProfileRois(
        Bitmap bitmap,
        ScanProfile profile,
        PaddleOcrRecognizer recognizer,
        IReadOnlyList<string>? keys = null)
    {
        var requestedKeys = keys is { Count: > 0 } ? keys : profile.OrderedRoiKeys();
        var entries = new List<(string Key, Rectangle Rect)>();
        foreach (var key in requestedKeys)
        {
            if (profile.Rectangles.TryGetValue(key, out var points) && points.Length == 4)
            {
                var rect = Rectangle.FromLTRB(points[0], points[1], points[2], points[3]);
                entries.Add((key, ScaleProfileRect(profile, rect, bitmap.Size)));
            }
        }

        if (entries.Count == 0)
        {
            return [];
        }

        var results = recognizer.Recognize(bitmap, entries.Select(entry => entry.Rect).ToArray());
        var readings = new List<OcrRoiReading>(entries.Count);
        for (var i = 0; i < entries.Count; i++)
        {
            var result = i < results.Count ? results[i] : new OcrResult(0, "");
            readings.Add(new OcrRoiReading(entries[i].Key, entries[i].Rect, result.Score, result.Text));
        }

        return readings;
    }

    public static CaptureInspection Inspect(
        Bitmap bitmap,
        ScanProfile profile,
        PaddleOcrRecognizer recognizer)
    {
        var health = WarehousePreflightEvaluator.EvaluateCaptureHealth(bitmap);

        // Read every rectangle that has a known key (ROIs + header/count region).
        var keys = new List<string>(profile.OrderedRoiKeys());
        if (profile.Rectangles.ContainsKey("inventoryCount"))
        {
            keys.Add("inventoryCount");
        }

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var readings = RecognizeProfileRois(bitmap, profile, recognizer, keys);
        watch.Stop();

        // The header probe reads the whole inventory-count rectangle text (title + count).
        var headerText = "";
        var headerConfidence = 0f;
        var countReading = readings.FirstOrDefault(reading => reading.Key == "inventoryCount");
        if (countReading is not null)
        {
            headerText = countReading.Text;
            headerConfidence = countReading.Score;
        }

        var policy = profile.VisualProbes.WarehousePreflight;
        var headerProbe = WarehousePreflightEvaluator.EvaluateHeader(headerText, headerConfidence, policy);
        return new CaptureInspection(
            health,
            readings,
            headerText,
            headerConfidence,
            headerProbe,
            watch.Elapsed.TotalMilliseconds);
    }

    public static string Format(CaptureInspection inspection, ScanProfile profile)
    {
        var builder = new StringBuilder();
        builder.AppendLine($"Capture health: {(inspection.CaptureHealth.Passed ? "PASS" : "FAIL")} " +
            $"(score {inspection.CaptureHealth.Score}, mean luminance {inspection.CaptureHealth.MeanLuminance}, " +
            $"edge density {inspection.CaptureHealth.EdgeDensityPermille}‰)");
        builder.AppendLine($"Profile '{profile.Name}' rectangles ({inspection.Rois.Count} regions, OCR {inspection.OcrMilliseconds:F0} ms):");
        foreach (var reading in inspection.Rois)
        {
            builder.AppendLine($"  {reading.Key,-16} [{reading.Rect.X},{reading.Rect.Y} {reading.Rect.Width}x{reading.Rect.Height}] " +
                $"{reading.Score * 100,5:F1}%  \"{reading.Text}\"");
        }

        builder.AppendLine();
        builder.AppendLine($"Header probe (expected title \"{profile.VisualProbes.WarehousePreflight.WarehouseTitle}\"): " +
            $"{(inspection.HeaderProbe.HeaderDetected ? "DETECTED" : "not detected")}, " +
            $"score {inspection.HeaderProbe.HeaderScore}, edit distance {inspection.HeaderProbe.TitleEditDistance}, " +
            $"confidence {inspection.HeaderConfidence * 100:F1}%");
        builder.AppendLine($"  header text: \"{inspection.HeaderText}\"");
        builder.AppendLine($"  inventory count: {(inspection.HeaderProbe.InventoryCountDetected ? $"{inspection.HeaderProbe.InventoryCount} / {inspection.HeaderProbe.InventoryCapacity}" : "not parsed")}");
        return builder.ToString();
    }
}
