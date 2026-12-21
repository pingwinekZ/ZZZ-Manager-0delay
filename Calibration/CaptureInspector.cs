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
    string InventoryCountText,
    WarehouseHeaderProbeResult? HeaderProbe,
    double OcrMilliseconds,
    RowAnchorInfo? RowAnchor = null);

/// <summary>
/// Runs the PP-OCRv5 recognizer over the layout profile's rectangles of a captured client-area
/// screenshot and evaluates the warehouse header probe. Used by the calibration tool to confirm
/// the English wording and coordinates before any live-game action is enabled.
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
        return RecognizeCore(bitmap, profile, recognizer, keys).Readings;
    }

    private static (IReadOnlyList<OcrRoiReading> Readings, ResolvedProfileLayout Layout) RecognizeCore(
        Bitmap bitmap,
        ScanProfile profile,
        PaddleOcrRecognizer recognizer,
        IReadOnlyList<string>? keys)
    {
        var requestedKeys = keys is { Count: > 0 } ? keys : profile.OrderedRoiKeys();
        var layout = ProfileRoiResolver.Resolve(profile, bitmap, requestedKeys);
        var regions = new List<Rectangle>();
        foreach (var roi in layout.Rois)
        {
            foreach (var region in roi.OcrRegions)
            {
                regions.Add(ScaleProfileRect(profile, region, bitmap.Size));
            }
        }

        var results = regions.Count == 0
            ? []
            : recognizer.Recognize(bitmap, regions.ToArray());

        var readings = new List<OcrRoiReading>(layout.Rois.Count);
        var index = 0;
        foreach (var roi in layout.Rois)
        {
            var parts = new List<string>(roi.OcrRegions.Count);
            var scoreSum = 0f;
            var scoreCount = 0;
            for (var i = 0; i < roi.OcrRegions.Count; i++)
            {
                var result = index < results.Count ? results[index] : new OcrResult(0, string.Empty);
                index++;
                var text = result.Text?.Trim() ?? string.Empty;
                if (text.Length > 0)
                {
                    parts.Add(text);
                }

                if (text.Length > 0 || result.Score > 0)
                {
                    scoreSum += result.Score;
                    scoreCount++;
                }
            }

            readings.Add(new OcrRoiReading(
                roi.Key,
                ScaleProfileRect(profile, roi.Rect, bitmap.Size),
                scoreCount > 0 ? scoreSum / scoreCount : 0f,
                string.Join(" ", parts)));
        }

        return (readings, layout);
    }

    public static CaptureInspection Inspect(
        Bitmap bitmap,
        ScanProfile profile,
        PaddleOcrRecognizer recognizer)
    {
        var health = WarehousePreflightEvaluator.EvaluateCaptureHealth(bitmap);

        // Read every rectangle that has a known key (preview ROIs + header title/count).
        var keys = new List<string>(profile.OrderedRoiKeys());
        if (profile.Rectangles.ContainsKey("warehouseTitle"))
        {
            keys.Add("warehouseTitle");
        }

        if (profile.Rectangles.ContainsKey("inventoryCount"))
        {
            keys.Add("inventoryCount");
        }

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var (readings, layout) = RecognizeCore(bitmap, profile, recognizer, keys);
        watch.Stop();

        // The header title and the [ current / capacity ] count are separate rectangles. Legacy
        // profiles without a warehouseTitle rectangle keep reading both from inventoryCount.
        var titleReading = readings.FirstOrDefault(reading => reading.Key == "warehouseTitle");
        var countReading = readings.FirstOrDefault(reading => reading.Key == "inventoryCount");
        string headerText;
        float headerConfidence;
        string countText;
        if (titleReading is not null)
        {
            headerText = titleReading.Text;
            headerConfidence = titleReading.Score;
            countText = countReading?.Text ?? string.Empty;
        }
        else if (countReading is not null)
        {
            headerText = countReading.Text;
            headerConfidence = countReading.Score;
            countText = countReading.Text;
        }
        else
        {
            headerText = string.Empty;
            headerConfidence = 0f;
            countText = string.Empty;
        }

        WarehouseHeaderProbeResult? headerProbe = null;
        if (titleReading is not null || countReading is not null)
        {
            var policy = profile.VisualProbes.WarehousePreflight;
            headerProbe = WarehousePreflightEvaluator.EvaluateHeader(headerText, headerConfidence, countText, policy);
        }

        return new CaptureInspection(
            health,
            readings,
            headerText,
            headerConfidence,
            countText,
            headerProbe,
            watch.Elapsed.TotalMilliseconds,
            layout.Anchor);
    }

    public static string Format(CaptureInspection inspection, ScanProfile profile)
    {
        var builder = new StringBuilder();
        builder.AppendLine($"Capture health: {(inspection.CaptureHealth.Passed ? "PASS" : "FAIL")} " +
            $"(score {inspection.CaptureHealth.Score}, mean luminance {inspection.CaptureHealth.MeanLuminance}, " +
            $"edge density {inspection.CaptureHealth.EdgeDensityPermille}‰)");
        builder.AppendLine($"Profile '{profile.Name}' rectangles ({inspection.Rois.Count} ROIs, OCR {inspection.OcrMilliseconds:F0} ms):");
        foreach (var reading in inspection.Rois)
        {
            builder.AppendLine($"  {reading.Key,-16} [{reading.Rect.X},{reading.Rect.Y} {reading.Rect.Width}x{reading.Rect.Height}] " +
                $"{reading.Score * 100,5:F1}%  \"{reading.Text}\"");
        }

        if (inspection.RowAnchor is { } anchor)
        {
            builder.AppendLine();
            builder.AppendLine(anchor.Detected
                ? $"Row anchor: DETECTED at y={anchor.AnchorTop} (seed {anchor.SeedAnchorTop}, dy {anchor.OffsetY:+0;-0;0}), title lines {anchor.TitleLineCount}"
                : $"Row anchor: not detected (using seed y={anchor.SeedAnchorTop}, title lines {anchor.TitleLineCount})");
        }

        if (inspection.HeaderProbe is { } probe)
        {
            builder.AppendLine();
            builder.AppendLine($"Header probe (expected title \"{profile.VisualProbes.WarehousePreflight.WarehouseTitle}\"): " +
                $"{(probe.HeaderDetected ? "DETECTED" : "not detected")}, " +
                $"score {probe.HeaderScore}, edit distance {probe.TitleEditDistance}, " +
                $"confidence {inspection.HeaderConfidence * 100:F1}%");
            builder.AppendLine($"  header text: \"{inspection.HeaderText}\"");
            if (!string.Equals(inspection.InventoryCountText, inspection.HeaderText, StringComparison.Ordinal))
            {
                builder.AppendLine($"  count text: \"{inspection.InventoryCountText}\"");
            }

            builder.AppendLine($"  inventory count: {(probe.InventoryCountDetected ? $"{probe.InventoryCount} / {probe.InventoryCapacity}" : "not parsed")}");
        }

        var texts = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var reading in inspection.Rois)
        {
            texts.TryAdd(reading.Key, reading.Text);
        }

        if (texts.ContainsKey("name") || texts.ContainsKey("subStat1"))
        {
            var parsed = DiscPanelText.ParsePanel(key => texts.GetValueOrDefault(key));
            var slot = parsed.Title.Slot?.ToString() ?? "?";
            builder.AppendLine();
            builder.AppendLine($"Disc panel: set \"{parsed.Title.SetName}\" slot {slot}; level \"{parsed.Level}\"; " +
                $"main \"{parsed.MainStat}\" \"{parsed.MainStatValue}\"; substats {parsed.SubStats.Count}" +
                (parsed.SubStats.Count == 0
                    ? ""
                    : ": " + string.Join(", ", parsed.SubStats.Select(stat => $"{stat.Label} {stat.Value}"))));
            if (parsed.SubStats.Count < 4)
            {
                builder.AppendLine($"  note: only {parsed.SubStats.Count} substat(s) read; the remaining row(s) are ignored" +
                    (parsed.ReachedSetEffectHeading ? " (Set Effect heading reached)" : "") +
                    $"; raw title \"{parsed.Title.Raw}\"");
            }
        }

        return builder.ToString();
    }
}
