using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace ZZZManager.Scanning;

/// <summary>Result of locating the anchor row (level pill) in a captured frame.</summary>
public sealed record RowAnchorInfo(
    bool Detected,
    int SeedAnchorTop,
    int AnchorTop,
    int OffsetY,
    int TitleLineCount);

/// <summary>
/// One profile rectangle resolved for a captured frame. <see cref="Rect"/> is the logical
/// rectangle in profile coordinates; <see cref="OcrRegions"/> are the one or more regions that
/// must be OCR'd and joined (title lines / wrapped labels).
/// </summary>
public sealed record ResolvedProfileRoi(
    string Key,
    Rectangle Rect,
    IReadOnlyList<Rectangle> OcrRegions);

public sealed record ResolvedProfileLayout(
    RowAnchorInfo? Anchor,
    IReadOnlyList<ResolvedProfileRoi> Rois);

/// <summary>
/// Resolves a layout profile's OCR rectangles for a captured frame.
/// <list type="bullet">
/// <item>Profiles without <see cref="ScanProfile.RowAnchor"/> keep their calibrated seed
/// rectangles; rectangles that visibly contain stacked text lines (e.g. the wrapped disc name in
/// the warehouse detail panel) are split into one OCR region per line.</item>
/// <item>Profiles with <see cref="RowAnchorLayout"/> enabled locate the anchor row inside the
/// profile's search band, shift the preview rows by the measured offset (so one-line and two-line
/// titles both work) and lay the title lines out between the fixed title top and the gap above
/// the detected row.</item>
/// </list>
/// Coordinates in the returned records are profile pixels (e.g. 1920×1080); the capture inspector
/// scales them to the actual frame.
/// </summary>
public static class ProfileRoiResolver
{
    private const int InkLuminanceThreshold = 120;
    private const int MinimumInkPixelsPerRow = 3;
    private const int MinimumInkBandHeight = 6;
    private const int TallBandHeight = 36;

    public static ResolvedProfileLayout Resolve(
        ScanProfile profile,
        Bitmap? image,
        IReadOnlyList<string>? keys = null)
    {
        var requestedKeys = keys is { Count: > 0 } ? keys : profile.OrderedRoiKeys();
        var orderedKeys = new HashSet<string>(profile.OrderedRoiKeys(), StringComparer.Ordinal);
        var layout = profile.RowAnchor;
        var anchoring = layout is { IsEnabled: true };
        var titleKey = anchoring ? layout!.TitleKey : string.Empty;
        var splitWrappedLines = !anchoring || layout!.SplitWrappedLines;

        RowAnchorInfo? anchor = null;
        var offsetY = 0;
        var titleLineCount = 0;
        PixelMap? pixels = null;
        try
        {
            var anchorDetected = false;
            var anchorTop = 0;
            if (anchoring)
            {
                anchorTop = layout!.SeedAnchorTop;
                if (image is not null)
                {
                    pixels = PixelMap.Create(image);
                    anchorDetected = TryDetectAnchorTop(
                        pixels, profile.StandardScreen, image.Size, layout, out anchorTop);
                }

                offsetY = anchorTop - layout.SeedAnchorTop;
                titleLineCount = Math.Clamp(
                    layout.SeedTitleLines
                        + (int)Math.Round(offsetY / (double)Math.Max(1, layout.TitleLinePitch), MidpointRounding.AwayFromZero),
                    1,
                    Math.Max(1, layout.MaximumTitleLines));
                anchor = new RowAnchorInfo(anchorDetected, layout.SeedAnchorTop, anchorTop, offsetY, titleLineCount);
            }

            if (splitWrappedLines && image is not null && pixels is null)
            {
                pixels = PixelMap.Create(image);
            }

            var rois = new List<ResolvedProfileRoi>(requestedKeys.Count);
            foreach (var key in requestedKeys)
            {
                if (!profile.Rectangles.TryGetValue(key, out var points) || points.Length != 4)
                {
                    continue;
                }

                var rect = Rectangle.FromLTRB(points[0], points[1], points[2], points[3]);
                if (rect.Width <= 0 || rect.Height <= 0)
                {
                    continue;
                }

                List<Rectangle>? regions = null;
                if (anchoring && string.Equals(key, titleKey, StringComparison.Ordinal))
                {
                    // Title block: top stays fixed at the calibrated seed top, bottom sits
                    // TitleLevelGap above the detected anchor row (level pill). Each title line
                    // gets its own OCR region so multi-line titles are never merged by the model.
                    var lineCount = Math.Max(1, titleLineCount);
                    var bottom = Math.Min(rect.Bottom, anchorTop - layout!.TitleLevelGap);
                    var height = bottom - rect.Top;
                    if (height >= lineCount * 8)
                    {
                        regions = new List<Rectangle>(lineCount);
                        for (var line = 0; line < lineCount; line++)
                        {
                            var y1 = rect.Top + ((line * height) / lineCount);
                            var y2 = rect.Top + (((line + 1) * height) / lineCount);
                            regions.Add(Rectangle.FromLTRB(rect.Left, y1, rect.Right, y2));
                        }

                        rect = Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, bottom);
                    }
                }
                else if (anchoring && orderedKeys.Contains(key))
                {
                    rect = new Rectangle(rect.X, rect.Y + offsetY, rect.Width, rect.Height);
                }

                if (regions is null && splitWrappedLines && orderedKeys.Contains(key) && pixels is not null)
                {
                    var lines = DetectTextLineRegions(pixels, profile.StandardScreen, image!.Size, rect);
                    if (lines.Count > 1)
                    {
                        regions = lines;
                    }
                }

                regions ??= [rect];
                rois.Add(new ResolvedProfileRoi(key, rect, regions));
            }

            return new ResolvedProfileLayout(anchor, rois);
        }
        finally
        {
            pixels?.Dispose();
        }
    }

    internal static bool TryDetectAnchorTop(
        PixelMap pixels,
        int[] standardScreen,
        Size imageSize,
        RowAnchorLayout layout,
        out int anchorTop)
    {
        anchorTop = layout.SeedAnchorTop;
        if (layout.ProbeX2 <= layout.ProbeX1 || layout.SearchBottom <= layout.SearchTop)
        {
            return false;
        }

        var scaleX = imageSize.Width / (double)standardScreen[0];
        var scaleY = imageSize.Height / (double)standardScreen[1];
        var firstX = Math.Clamp((int)Math.Round(layout.ProbeX1 * scaleX), 0, imageSize.Width - 1);
        var lastX = Math.Clamp((int)Math.Round(layout.ProbeX2 * scaleX), firstX + 1, imageSize.Width);
        var sampleStep = Math.Max(1, (int)Math.Round(2 * scaleX));
        var firstY = Math.Clamp((int)Math.Floor(layout.SearchTop * scaleY), 0, imageSize.Height - 1);
        var lastY = Math.Clamp((int)Math.Ceiling(layout.SearchBottom * scaleY), firstY + 1, imageSize.Height);
        var minimumRun = Math.Max(4, (int)Math.Round(layout.MinimumRunHeight * scaleY));

        var runs = new List<(int Start, int End)>();
        var inRun = false;
        var runStart = 0;
        var runLast = 0;
        for (var y = firstY; y < lastY; y++)
        {
            var dark = 0;
            var total = 0;
            for (var x = firstX; x < lastX; x += sampleStep)
            {
                total++;
                if (pixels.Luminance(x, y) <= layout.DarkThreshold)
                {
                    dark++;
                }
            }

            var pillRow = total > 0 && (dark / (double)total) >= layout.MinimumDarkFraction;
            if (pillRow)
            {
                if (!inRun)
                {
                    inRun = true;
                    runStart = y;
                }

                runLast = y;
            }
            else if (inRun && y - runLast > 1)
            {
                inRun = false;
                if ((runLast - runStart + 1) >= minimumRun)
                {
                    runs.Add((runStart, runLast));
                }
            }
        }

        if (inRun && (runLast - runStart + 1) >= minimumRun)
        {
            runs.Add((runStart, runLast));
        }

        if (runs.Count == 0)
        {
            return false;
        }

        var best = runs
            .OrderBy(run => Math.Abs((run.Start / scaleY) - layout.SeedAnchorTop))
            .First();
        anchorTop = (int)Math.Round(best.Start / scaleY);
        return true;
    }

    /// <summary>
    /// Finds stacked text lines inside a rectangle (bright ink rows separated by a small gap).
    /// Returns one wide region per line when two or more lines are found; otherwise the rectangle
    /// is returned unchanged.
    /// </summary>
    private static List<Rectangle> DetectTextLineRegions(
        PixelMap pixels, int[] standardScreen, Size imageSize, Rectangle rect)
    {
        var scaleX = imageSize.Width / (double)standardScreen[0];
        var scaleY = imageSize.Height / (double)standardScreen[1];
        var left = Math.Clamp((int)Math.Floor((rect.Left + 4) * scaleX), 0, imageSize.Width - 1);
        var right = Math.Clamp((int)Math.Ceiling((rect.Right - 4) * scaleX), left + 1, imageSize.Width);
        var top = Math.Clamp((int)Math.Floor((rect.Top + 1) * scaleY), 0, imageSize.Height - 1);
        var bottom = Math.Clamp((int)Math.Ceiling((rect.Bottom - 1) * scaleY), top + 1, imageSize.Height);
        if (right <= left || bottom <= top)
        {
            return [rect];
        }

        var columnStep = Math.Max(1, (int)Math.Round(scaleX));
        var bands = new List<(int Start, int End)>();
        var rowInk = new int[bottom - top];
        var inBand = false;
        var bandStart = 0;
        var bandLast = 0;
        for (var y = top; y < bottom; y++)
        {
            var ink = 0;
            for (var x = left; x < right; x += columnStep)
            {
                if (pixels.Luminance(x, y) >= InkLuminanceThreshold)
                {
                    ink++;
                }
            }

            rowInk[y - top] = ink;
            if (ink >= MinimumInkPixelsPerRow)
            {
                if (!inBand)
                {
                    inBand = true;
                    bandStart = y;
                }

                bandLast = y;
            }
            else if (inBand && y - bandLast > 1)
            {
                inBand = false;
                bands.Add((bandStart, bandLast));
            }
        }

        if (inBand)
        {
            bands.Add((bandStart, bandLast));
        }

        var minimumBand = Math.Max(3, (int)Math.Round(MinimumInkBandHeight * scaleY));
        bands = bands.Where(band => (band.End - band.Start + 1) >= minimumBand).ToList();

        // Wrapped titles (two stacked lines) can touch vertically with no blank row between
        // them (descenders of the first line meet ascenders of the second), so a single bright
        // band is split at the sparsest row in its middle third when it is tall enough to hold
        // two lines of text.
        var tallBandThreshold = Math.Max(24, (int)Math.Round(TallBandHeight * scaleY));
        if (bands.Count == 1 && bands[0].End - bands[0].Start + 1 >= tallBandThreshold)
        {
            var (start, end) = bands[0];
            var height = end - start + 1;
            var from = start + (height / 4);
            var to = end - (height / 4);
            var valley = start + (height / 2);
            var minimum = int.MaxValue;
            for (var y = from; y <= to; y++)
            {
                var ink = rowInk[Math.Clamp(y - top, 0, rowInk.Length - 1)];
                if (ink < minimum)
                {
                    minimum = ink;
                    valley = y;
                }
            }

            if (valley > start + 2 && valley < end - 2)
            {
                bands = [(start, valley), (valley + 1, end)];
            }
        }

        if (bands.Count < 2)
        {
            return [rect];
        }

        var regions = new List<Rectangle>(bands.Count);
        for (var i = 0; i < bands.Count; i++)
        {
            var y1 = i == 0
                ? rect.Top
                : (int)Math.Round(((bands[i - 1].End + 1 + bands[i].Start) / 2.0) / scaleY);
            var y2 = i == bands.Count - 1
                ? rect.Bottom
                : (int)Math.Round(((bands[i].End + 1 + bands[i + 1].Start) / 2.0) / scaleY);
            y1 = Math.Clamp(y1, rect.Top, rect.Bottom - 1);
            y2 = Math.Clamp(y2, y1 + 1, rect.Bottom);
            regions.Add(Rectangle.FromLTRB(rect.Left, y1, rect.Right, y2));
        }

        return regions;
    }

    internal sealed class PixelMap : IDisposable
    {
        private readonly Bitmap _bitmap;
        private readonly BitmapData _data;
        private readonly int _width;
        private readonly int _height;
        private bool _disposed;

        private PixelMap(Bitmap bitmap, BitmapData data)
        {
            _bitmap = bitmap;
            _data = data;
            _width = bitmap.Width;
            _height = bitmap.Height;
        }

        public int Width => _width;
        public int Height => _height;

        public static PixelMap Create(Bitmap bitmap)
        {
            var data = bitmap.LockBits(
                new Rectangle(0, 0, bitmap.Width, bitmap.Height),
                ImageLockMode.ReadOnly,
                PixelFormat.Format32bppArgb);
            return new PixelMap(bitmap, data);
        }

        public int Luminance(int x, int y)
        {
            if ((uint)x >= (uint)_width || (uint)y >= (uint)_height)
            {
                return 0;
            }

            var argb = Marshal.ReadInt32(_data.Scan0, (y * _data.Stride) + (x * 4));
            var r = (argb >> 16) & 0xFF;
            var g = (argb >> 8) & 0xFF;
            var b = argb & 0xFF;
            return ((r * 299) + (g * 587) + (b * 114)) / 1000;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _bitmap.UnlockBits(_data);
        }
    }
}
