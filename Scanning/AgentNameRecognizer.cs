using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using ZZZManager.Core;
using ZZZManager.Ocr;

namespace ZZZManager.Scanning;

/// <summary>Recognizes the agent name shown in the agent-name header region on the Base Stats screen.</summary>
public static class AgentNameRecognizer
{
    /// <summary>Minimum per-line PP-OCR confidence accepted as a real reading.</summary>
    public const float MinimumConfidence = 0.60f;

    /// <summary>When set, each preprocessed line crop is saved here as PNGs for visual debugging.</summary>
    public static string? DebugOutputDir { get; set; }

    /// <summary>Most recent grayscale header ROI produced by <see cref="Recognize"/>, owned by this class. Null until a recognition has run.</summary>
    public static Bitmap? LastGrayBitmap { get; private set; }

    /// <summary>Vertical padding kept around each detected text line (adds breathing room for the OCR model).</summary>
    private const int LinePadY = 8;

    /// <summary>Horizontal padding kept around each detected text line.</summary>
    private const int LinePadX = 8;

    /// <summary>Minimum height in pixels of a row-projection band to count as a text line.</summary>
    private const int MinimumLineHeight = 8;

    /// <summary>Minimum count of bright pixels in a row for it to be part of a text line.</summary>
    private const int MinimumRowPixels = 2;

    /// <summary>Maximum number of stacked lines treated as a wrapped agent name.</summary>
    private const int MaximumNameLines = 3;

    private static int _dumpCounter;

    public static AgentNameRecognitionResult Recognize(Bitmap source, Rectangle roi, GameCatalogs catalogs, PaddleOcrRecognizer recognizer)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(catalogs);
        ArgumentNullException.ThrowIfNull(recognizer);

        var header = PrepareHeader(source, roi);
        LastGrayBitmap?.Dispose();
        LastGrayBitmap = header.GrayBitmap;

        string? lastProblem = null;

        // Primary pass: grayscale line crops with padding. PP-OCR resizes every crop to 48 px height
        // internally, so pre-upscaling adds no detail; instead, cropping each line tightly and
        // removing the surrounding card background gives the model clean glyphs.
        foreach (var variant in new[] { LineVariant.Gray, LineVariant.Binarized })
        {
            var texts = new List<string>(header.LineRects.Length);
            var allLinesConfident = true;
            for (var i = 0; i < header.LineRects.Length; i++)
            {
                using var line = MakeLineBitmap(header, header.LineRects[i], variant);
                DumpDebug(line, $"{variant.ToString().ToLowerInvariant()}-line{i + 1}");
                var results = recognizer.Recognize(line, new[] { new Rectangle(0, 0, line.Width, line.Height) });
                var reading = results.Count > 0 ? results[0] : new OcrResult(0f, string.Empty);
                if (reading.Score < MinimumConfidence || string.IsNullOrWhiteSpace(reading.Text))
                {
                    allLinesConfident = false;
                    lastProblem = $"OCR confidence too low ({reading.Score:F2}) on {variant.ToString().ToLowerInvariant()} line {i + 1}.";
                    break;
                }

                texts.Add(reading.Text.Trim());
            }

            if (!allLinesConfident)
            {
                continue;
            }

            var combined = Normalize(string.Join(" ", texts));
            if (combined.Length == 0)
            {
                continue;
            }

            var match = Match(combined, catalogs);
            if (match.Recognized)
            {
                return match;
            }

            lastProblem = match.Problem;
        }

        return new AgentNameRecognitionResult(null, null, lastProblem ?? "No readable agent name.", string.Empty);
    }

    private enum LineVariant
    {
        Gray,
        Binarized
    }

    private sealed class HeaderPreprocess
    {
        public required int Width { get; init; }
        public required int Height { get; init; }
        public required byte[] Luminance { get; init; }
        public required Rectangle[] LineRects { get; init; }
        public required Bitmap GrayBitmap { get; init; }
    }

    /// <summary>
    /// Crops the header ROI to grayscale and splits it into stacked text lines (one line for most
    /// names, two for names such as "Alexandrina Sebastiane"). PP-OCR's recognizer reads a single
    /// text line, so feeding it two stacked lines in one image jumbles both into garbage.
    /// </summary>
    private static HeaderPreprocess PrepareHeader(Bitmap source, Rectangle roi)
    {
        var width = Math.Max(1, roi.Width);
        var height = Math.Max(1, roi.Height);
        var luminance = new byte[width * height];
        var gray = new Bitmap(width, height, PixelFormat.Format32bppArgb);

        using (var crop = new Bitmap(width, height, PixelFormat.Format32bppArgb))
        {
            using (var graphics = Graphics.FromImage(crop))
            {
                graphics.DrawImage(source, new Rectangle(0, 0, width, height), roi, GraphicsUnit.Pixel);
            }

            var bounds = new Rectangle(0, 0, width, height);
            var data = crop.LockBits(bounds, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            var bytes = new byte[data.Stride * height];
            Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
            crop.UnlockBits(data);

            var grayData = gray.LockBits(bounds, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            var grayBytes = new byte[grayData.Stride * height];
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    var sourceIndex = y * data.Stride + x * 4;
                    // GDI+ Format32bppArgb stores bytes in B, G, R, A order.
                    var value = (byte)(0.299 * bytes[sourceIndex + 2]
                        + 0.587 * bytes[sourceIndex + 1]
                        + 0.114 * bytes[sourceIndex]);
                    luminance[y * width + x] = value;
                    var targetIndex = y * grayData.Stride + x * 4;
                    grayBytes[targetIndex] = value;
                    grayBytes[targetIndex + 1] = value;
                    grayBytes[targetIndex + 2] = value;
                    grayBytes[targetIndex + 3] = 255;
                }
            }
            Marshal.Copy(grayBytes, 0, grayData.Scan0, grayBytes.Length);
            gray.UnlockBits(grayData);
        }

        var threshold = Math.Max(120, OtsuThreshold(luminance));
        var bands = FindTextLineBands(luminance, width, height, threshold);
        if (bands.Count == 0)
        {
            // Could not segment: fall back to reading the whole ROI as one line.
            return new HeaderPreprocess
            {
                Width = width,
                Height = height,
                Luminance = luminance,
                LineRects = new[] { new Rectangle(0, 0, width, height) },
                GrayBitmap = gray
            };
        }

        var lineRects = new List<Rectangle>(bands.Count);
        foreach (var band in bands)
        {
            var minX = width;
            var maxX = -1;
            for (var y = band.Top; y <= band.Bottom; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    if (luminance[y * width + x] < threshold) continue;
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                }
            }

            if (maxX < minX) continue;
            var left = Math.Max(0, minX - LinePadX);
            var right = Math.Min(width, maxX + 1 + LinePadX);
            var top = Math.Max(0, band.Top - LinePadY);
            var bottom = Math.Min(height, band.Bottom + 1 + LinePadY);
            lineRects.Add(Rectangle.FromLTRB(left, top, right, bottom));
        }

        if (lineRects.Count == 0)
        {
            lineRects.Add(new Rectangle(0, 0, width, height));
        }

        return new HeaderPreprocess
        {
            Width = width,
            Height = height,
            Luminance = luminance,
            LineRects = lineRects.ToArray(),
            GrayBitmap = gray
        };
    }

    private static List<(int Top, int Bottom)> FindTextLineBands(byte[] luminance, int width, int height, int threshold)
    {
        var rowCounts = new int[height];
        for (var y = 0; y < height; y++)
        {
            var count = 0;
            for (var x = 0; x < width; x++)
            {
                if (luminance[y * width + x] >= threshold) count++;
            }
            rowCounts[y] = count;
        }

        var rawBands = new List<(int Top, int Bottom)>();
        var start = -1;
        for (var y = 0; y <= height; y++)
        {
            var isText = y < height && rowCounts[y] >= MinimumRowPixels;
            if (isText && start < 0)
            {
                start = y;
            }
            else if (!isText && start >= 0)
            {
                if (y - start >= MinimumLineHeight)
                {
                    rawBands.Add((start, y - 1));
                }
                start = -1;
            }
        }

        if (rawBands.Count == 0)
        {
            return rawBands;
        }

        // A wrapped agent name is a stack of similarly tall, closely spaced lines. Stop when the
        // gap grows (e.g. the specialty/subtitle block below the name) or the line gets shorter.
        var kept = new List<(int Top, int Bottom)> { rawBands[0] };
        for (var i = 1; i < rawBands.Count && kept.Count < MaximumNameLines; i++)
        {
            var previous = kept[^1];
            var previousHeight = previous.Bottom - previous.Top + 1;
            var bandHeight = rawBands[i].Bottom - rawBands[i].Top + 1;
            var gap = rawBands[i].Top - previous.Bottom - 1;
            var maximumGap = Math.Max(8, (int)Math.Round(previousHeight * 0.45));
            if (gap > maximumGap || bandHeight < previousHeight * 0.6)
            {
                break;
            }

            kept.Add(rawBands[i]);
        }

        return kept;
    }

    private static Bitmap MakeLineBitmap(HeaderPreprocess header, Rectangle rect, LineVariant variant)
    {
        var sub = new byte[rect.Width * rect.Height];
        for (var y = 0; y < rect.Height; y++)
        {
            Array.Copy(
                header.Luminance,
                (rect.Top + y) * header.Width + rect.Left,
                sub,
                y * rect.Width,
                rect.Width);
        }

        var threshold = variant == LineVariant.Binarized
            ? Math.Max(120, OtsuThreshold(sub))
            : 0;

        var bitmap = new Bitmap(rect.Width, rect.Height, PixelFormat.Format32bppArgb);
        var bounds = new Rectangle(0, 0, rect.Width, rect.Height);
        var data = bitmap.LockBits(bounds, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        var bytes = new byte[data.Stride * rect.Height];
        for (var y = 0; y < rect.Height; y++)
        {
            for (var x = 0; x < rect.Width; x++)
            {
                byte value;
                if (threshold > 0)
                {
                    value = (byte)(sub[y * rect.Width + x] >= threshold ? 255 : 0);
                }
                else
                {
                    value = sub[y * rect.Width + x];
                }

                var index = y * data.Stride + x * 4;
                bytes[index] = value;
                bytes[index + 1] = value;
                bytes[index + 2] = value;
                bytes[index + 3] = 255;
            }
        }
        Marshal.Copy(bytes, 0, data.Scan0, bytes.Length);
        bitmap.UnlockBits(data);
        return bitmap;
    }

    /// <summary>Otsu's method: finds the luminance threshold that best separates dark and bright pixels.</summary>
    private static int OtsuThreshold(byte[] luminance)
    {
        var histogram = new int[256];
        foreach (var value in luminance)
        {
            histogram[value]++;
        }

        var total = luminance.Length;
        if (total == 0)
        {
            return 128;
        }

        double sumAll = 0;
        for (var i = 0; i < 256; i++)
        {
            sumAll += i * histogram[i];
        }

        double sumBackground = 0;
        var backgroundCount = 0;
        double bestVariance = -1;
        var bestThreshold = 128;
        for (var t = 0; t < 256; t++)
        {
            backgroundCount += histogram[t];
            if (backgroundCount == 0) continue;
            var foregroundCount = total - backgroundCount;
            if (foregroundCount == 0) break;

            sumBackground += t * histogram[t];
            var backgroundMean = sumBackground / backgroundCount;
            var foregroundMean = (sumAll - sumBackground) / foregroundCount;
            var between = (double)backgroundCount * foregroundCount
                * (backgroundMean - foregroundMean) * (backgroundMean - foregroundMean);
            if (between > bestVariance)
            {
                bestVariance = between;
                bestThreshold = t;
            }
        }

        return bestThreshold;
    }

    private static void DumpDebug(Bitmap bitmap, string suffix)
    {
        var dir = DebugOutputDir;
        if (dir is null) return;
        try
        {
            Directory.CreateDirectory(dir);
            var index = Interlocked.Increment(ref _dumpCounter);
            var path = Path.Combine(dir, $"{index:D4}-{suffix}.png");
            bitmap.Save(path, ImageFormat.Png);
        }
        catch
        {
            // Debug dump failures must not break recognition.
        }
    }

    /// <summary>Matches an OCR'd agent-name string against the catalog (exact compact match, then close edit-distance match with an ambiguity margin).</summary>
    public static AgentNameRecognitionResult Match(string text, GameCatalogs catalogs)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(catalogs);

        var normalized = Normalize(text);
        if (normalized.Length == 0)
        {
            return new AgentNameRecognitionResult(null, null, "Agent name header is empty.", normalized);
        }

        // Both the short display name ("Anby") and the full in-game header name
        // ("Anby Demara") are valid readings for the same agent key.
        var catalogNames = new List<(string Key, string Name, string Compact)>();
        foreach (var key in catalogs.CharacterNames.Keys)
        {
            var name = catalogs.AgentName(key);
            if (!string.IsNullOrEmpty(name))
            {
                catalogNames.Add((key, name, Compact(name)));
            }
        }

        foreach (var (fullName, key) in catalogs.AgentFullNameToKey)
        {
            if (string.IsNullOrEmpty(fullName)) continue;
            var compactFull = Compact(fullName);
            if (!catalogNames.Any(x => string.Equals(x.Key, key, StringComparison.Ordinal)
                && string.Equals(x.Compact, compactFull, StringComparison.Ordinal)))
            {
                catalogNames.Add((key, fullName, compactFull));
            }
        }

        var compactOcr = Compact(normalized);

        // 1. Exact match after removing spaces/punctuation — always wins. This also accepts
        //    "UkinamiYuzuha" for "Ukinami Yuzuha" and "Soldier 0 - Anby" variants with different
        //    spacing. A short catalog name like "Anby" does not outrank a full-name match.
        foreach (var (key, name, compactName) in catalogNames)
        {
            if (string.Equals(compactOcr, compactName, StringComparison.Ordinal))
            {
                return new AgentNameRecognitionResult(key, name, null, normalized);
            }
        }

        if (compactOcr.Length == 0)
        {
            return new AgentNameRecognitionResult(null, null, $"OCR '{normalized}' does not match any agent in the catalog.", normalized);
        }

        // 2. Close edit-distance match. Require a clear margin over the runner-up so ambiguous
        //    short names (e.g. "Robin"/"Corin", "Lucy"/"Lucia") fail closed instead of guessing.
        var ranked = catalogNames
            .Select(entry => (entry.Key, entry.Name, entry.Compact, Distance: EditDistance(compactOcr, entry.Compact)))
            .OrderBy(candidate => candidate.Distance)
            .ThenByDescending(candidate => candidate.Compact.Length)
            .ToList();

        var best = ranked[0];
        var bestLength = Math.Max(compactOcr.Length, best.Compact.Length);
        var maximumDistance = bestLength <= 10 ? 1 : bestLength <= 18 ? 2 : 3;
        var runnerUp = ranked.Count > 1 ? ranked[1].Distance : int.MaxValue;

        if (best.Distance <= maximumDistance && runnerUp >= best.Distance + 2)
        {
            return new AgentNameRecognitionResult(best.Key, best.Name, null, normalized);
        }

        if (best.Distance <= maximumDistance && runnerUp < best.Distance + 2)
        {
            return new AgentNameRecognitionResult(
                null,
                null,
                $"OCR '{normalized}' is ambiguous between agents (distance {best.Distance} vs {runnerUp}).",
                normalized);
        }

        return new AgentNameRecognitionResult(null, null, $"OCR '{normalized}' does not match any agent in the catalog.", normalized);
    }

    public static string Normalize(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var character in text)
        {
            if (char.IsWhiteSpace(character))
            {
                if (builder.Length > 0 && !char.IsWhiteSpace(builder[^1]))
                {
                    builder.Append(' ');
                }
            }
            else
            {
                builder.Append(character);
            }
        }

        return builder.ToString().Trim();
    }

    /// <summary>Lowercase letters/digits only, for punctuation- and spacing-insensitive agent-name comparison.</summary>
    private static string Compact(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var character in text.Normalize(NormalizationForm.FormKC))
        {
            if (char.IsLetterOrDigit(character))
            {
                builder.Append(char.ToLowerInvariant(character));
            }
        }

        return builder.ToString();
    }

    public static bool FuzzyTokenSubsequenceWithin(string haystack, string needle, int maxTokenEditDistance)
    {
        var haystackTokens = haystack.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var needleTokens = needle.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (needleTokens.Length == 0 || haystackTokens.Length == 0)
        {
            return false;
        }

        var haystackIndex = 0;
        foreach (var needleToken in needleTokens)
        {
            var matched = false;
            while (haystackIndex < haystackTokens.Length)
            {
                if (EditDistance(needleToken, haystackTokens[haystackIndex]) <= maxTokenEditDistance)
                {
                    matched = true;
                    haystackIndex++;
                    break;
                }

                haystackIndex++;
            }

            if (!matched)
            {
                return false;
            }
        }

        return true;
    }

    private static int EditDistance(string left, string right)
    {
        if (string.IsNullOrEmpty(left))
        {
            return right.Length;
        }

        if (string.IsNullOrEmpty(right))
        {
            return left.Length;
        }

        if (left.Length < right.Length)
        {
            (left, right) = (right, left);
        }

        var previous = new int[right.Length + 1];
        for (var i = 0; i <= right.Length; i++)
        {
            previous[i] = i;
        }

        for (var i = 1; i <= left.Length; i++)
        {
            var current = new int[right.Length + 1];
            current[0] = i;
            for (var j = 1; j <= right.Length; j++)
            {
                var substitution = previous[j - 1] + (char.ToUpperInvariant(left[i - 1]) == char.ToUpperInvariant(right[j - 1]) ? 0 : 1);
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), substitution);
            }

            previous = current;
        }

        return previous[right.Length];
    }
}

public sealed record AgentNameRecognitionResult(string? AgentKey, string? AgentName, string? Problem, string? RawText)
{
    public bool Recognized => AgentKey is not null;
}
