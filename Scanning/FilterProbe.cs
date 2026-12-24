using System.Drawing;
using ZZZManager.Core;

namespace ZZZManager.Scanning;

/// <summary>
/// Pixel probes for the in-game Drive Disc filter UI (drawer open, dialog open, active filter
/// indicator, selected partition / set buttons, selected check mark and empty grid cells).
/// All rectangles and points use the profile's 1920x1080 client coordinates and are scaled to
/// the captured frame. The calibrated colours live in the profile's <c>filter</c> section.
/// </summary>
public static class FilterProbe
{
    public const int CloseButtonHalfWidth = 35;
    public const int CloseButtonHalfHeight = 25;
    public const int SelectedButtonHalfWidth = 100;
    public const int SelectedButtonHalfHeight = 12;
    public const int OccupancyHalfSize = 30;
    public const double BlueMinimumFraction = 0.08;
    public const double SelectedButtonMinimumBlueFraction = 0.2;
    public const double YellowMinimumFraction = 0.05;
    public const double RedMinimumFraction = 0.15;
    public const double SelectedRowMinimumBlueFraction = 0.2;
    public const double OccupiedMinimumBrightFraction = 0.2;

    public static int[] RectAround(int[] point, int halfWidth, int halfHeight)
    {
        return
        [
            Math.Max(0, point[0] - halfWidth),
            Math.Max(0, point[1] - halfHeight),
            point[0] + halfWidth,
            point[1] + halfHeight
        ];
    }

    public static bool IsRedButton(Bitmap frame, ScanProfile profile, int[] point)
    {
        return IsRedButton(ProbeFrame.Full(frame, profile), profile, point);
    }

    public static bool IsRedButton(ProbeFrame frame, ScanProfile profile, int[] point)
    {
        return RedFraction(frame, profile, RectAround(point, CloseButtonHalfWidth, CloseButtonHalfHeight))
            >= RedMinimumFraction;
    }

    public static bool IsFilterButtonActive(Bitmap frame, ScanProfile profile, int[] activeProbeRect)
    {
        return IsFilterButtonActive(ProbeFrame.Full(frame, profile), profile, activeProbeRect);
    }

    public static bool IsFilterButtonActive(ProbeFrame frame, ScanProfile profile, int[] activeProbeRect)
    {
        var color = profile.Filter?.Drawer.ActiveColor ?? [255, 0, 139, 255];
        return Fraction(frame, activeProbeRect, pixel => Matches(pixel, ColorMath.FromArgbArray(color)))
            >= BlueMinimumFraction;
    }

    public static bool IsButtonSelected(Bitmap frame, ScanProfile profile, int[] centerPoint)
    {
        return IsButtonSelected(ProbeFrame.Full(frame, profile), profile, centerPoint);
    }

    public static bool IsButtonSelected(ProbeFrame frame, ScanProfile profile, int[] centerPoint)
    {
        var color = profile.Filter?.Drawer.SelectedColor ?? [255, 0, 139, 255];
        var rect = RectAround(centerPoint, SelectedButtonHalfWidth, SelectedButtonHalfHeight);
        return Fraction(frame, rect, pixel => Matches(pixel, ColorMath.FromArgbArray(color)))
            >= SelectedButtonMinimumBlueFraction;
    }

    public static bool IsSetMarkSelected(Bitmap frame, ScanProfile profile, int[] rect)
    {
        return IsSetMarkSelected(ProbeFrame.Full(frame, profile), profile, rect);
    }

    public static bool IsSetMarkSelected(ProbeFrame frame, ScanProfile profile, int[] rect)
    {
        var color = profile.Filter?.SetDialog.SelectedMarkColor ?? [255, 254, 222, 0];
        return Fraction(frame, rect, pixel => Matches(pixel, ColorMath.FromArgbArray(color)))
            >= YellowMinimumFraction;
    }

    public static double BlueFraction(Bitmap frame, ScanProfile profile, int[] rect)
    {
        return BlueFraction(ProbeFrame.Full(frame, profile), profile, rect);
    }

    public static double BlueFraction(ProbeFrame frame, ScanProfile profile, int[] rect)
    {
        _ = profile;
        return Fraction(frame, rect, IsBlue);
    }

    public static double RedFraction(Bitmap frame, ScanProfile profile, int[] rect)
    {
        return RedFraction(ProbeFrame.Full(frame, profile), profile, rect);
    }

    public static double RedFraction(ProbeFrame frame, ScanProfile profile, int[] rect)
    {
        _ = profile;
        return Fraction(frame, rect, IsRed);
    }

    public static double YellowFraction(Bitmap frame, ScanProfile profile, int[] rect)
    {
        return YellowFraction(ProbeFrame.Full(frame, profile), profile, rect);
    }

    public static double YellowFraction(ProbeFrame frame, ScanProfile profile, int[] rect)
    {
        _ = profile;
        return Fraction(frame, rect, IsYellow);
    }

    public static double BrightFraction(Bitmap frame, ScanProfile profile, int[] rect)
    {
        return BrightFraction(ProbeFrame.Full(frame, profile), profile, rect);
    }

    public static double BrightFraction(ProbeFrame frame, ScanProfile profile, int[] rect)
    {
        _ = profile;
        return Fraction(frame, rect, pixel => Luminance(pixel) > 90);
    }

    /// <summary>Cell center of the warehouse / agent disc grid (same geometry as tile clicks).</summary>
    public static int[] CellCenter(ScanProfile profile, int row, int column)
    {
        var offset = profile.Points["driveDiscOffset"];
        var step = profile.Points["driveDiscStep"];
        var center = profile.Points.GetValueOrDefault("selectionTileCenterOffset", [-49, -53]);
        return
        [
            offset[0] + step[0] + center[0] + (column * step[0]),
            offset[1] + step[1] + center[1] + (row * step[1])
        ];
    }

    /// <summary>
    /// True when the grid cell holds a disc tile. An occupied tile shows the bright/colourful disc
    /// icon around its center; an empty cell is a dark box with a faint grey X and "EMPTY".
    /// </summary>
    public static bool IsCellOccupied(Bitmap frame, ScanProfile profile, int row, int column)
    {
        var center = CellCenter(profile, row, column);
        var rect = RectAround(center, OccupancyHalfSize, OccupancyHalfSize);
        return BrightFraction(frame, profile, rect) >= OccupiedMinimumBrightFraction;
    }

    /// <summary>
    /// Finds the grey text lines inside a standard-coordinate rectangle (used for two-line set
    /// names on Filter Sets tiles). Returns standard-coordinate line rectangles, top to bottom.
    /// </summary>
    public static IReadOnlyList<Rectangle> FindTextLineBands(Bitmap frame, ScanProfile profile, Rectangle standardRect)
    {
        var scaled = ScaleRect(profile, frame.Size, standardRect);
        if (scaled.Width <= 0 || scaled.Height <= 0)
        {
            return Array.Empty<Rectangle>();
        }

        var rowHasText = new bool[scaled.Height];
        for (var y = 0; y < scaled.Height; y++)
        {
            var count = 0;
            for (var x = 0; x < scaled.Width; x++)
            {
                var pixel = frame.GetPixel(scaled.Left + x, scaled.Top + y);
                if (IsGreyText(pixel))
                {
                    count++;
                }
            }

            rowHasText[y] = count >= 12;
        }

        var bands = new List<Rectangle>();
        var start = -1;
        var gap = 0;
        for (var y = 0; y <= rowHasText.Length; y++)
        {
            var hit = y < rowHasText.Length && rowHasText[y];
            if (hit)
            {
                if (start < 0)
                {
                    start = y;
                }

                gap = 0;
                continue;
            }

            if (start < 0)
            {
                continue;
            }

            gap++;
            if (y == rowHasText.Length || gap >= 2)
            {
                var end = y - gap;
                if (end - start + 1 >= 6)
                {
                    var top = Math.Max(0, start - 2);
                    var bottom = Math.Min(scaled.Height - 1, end + 2);
                    bands.Add(new Rectangle(
                        standardRect.Left,
                        standardRect.Top + top,
                        standardRect.Width,
                        bottom - top + 1));
                }

                start = -1;
                gap = 0;
            }
        }

        return bands;
    }

    /// <summary>
    /// Finds bright (white) text line bands inside a standard-coordinate rectangle, used for the
    /// customization screen's white two-line set name card and titles. Rows are grouped when at
    /// least <paramref name="minimumRowPixels"/> pixels reach <paramref name="minimumLuminance"/>.
    /// </summary>
    public static IReadOnlyList<Rectangle> FindBrightTextLineBands(
        Bitmap frame,
        ScanProfile profile,
        Rectangle standardRect,
        int minimumLuminance = 170,
        int minimumRowPixels = 8)
    {
        var scaled = ScaleRect(profile, frame.Size, standardRect);
        if (scaled.Width <= 0 || scaled.Height <= 0)
        {
            return Array.Empty<Rectangle>();
        }

        var rowHasText = new bool[scaled.Height];
        for (var y = 0; y < scaled.Height; y++)
        {
            var count = 0;
            for (var x = 0; x < scaled.Width; x++)
            {
                var pixel = frame.GetPixel(scaled.Left + x, scaled.Top + y);
                if (Luminance(pixel) >= minimumLuminance)
                {
                    count++;
                }
            }

            rowHasText[y] = count >= minimumRowPixels;
        }

        var bands = new List<Rectangle>();
        var start = -1;
        var gap = 0;
        for (var y = 0; y <= rowHasText.Length; y++)
        {
            var hit = y < rowHasText.Length && rowHasText[y];
            if (hit)
            {
                if (start < 0)
                {
                    start = y;
                }

                gap = 0;
                continue;
            }

            if (start < 0)
            {
                continue;
            }

            gap++;
            if (y == rowHasText.Length || gap >= 2)
            {
                var end = y - gap;
                if (end - start + 1 >= 6)
                {
                    var top = Math.Max(0, start - 2);
                    var bottom = Math.Min(scaled.Height - 1, end + 2);
                    bands.Add(new Rectangle(
                        standardRect.Left,
                        standardRect.Top + top,
                        standardRect.Width,
                        bottom - top + 1));
                }

                start = -1;
                gap = 0;
            }
        }

        return bands;
    }

    public static Rectangle ScaleRect(ScanProfile profile, Size frameSize, Rectangle standardRect)
    {
        var sx = frameSize.Width / (double)profile.StandardScreen[0];
        var sy = frameSize.Height / (double)profile.StandardScreen[1];
        var left = Math.Clamp((int)Math.Floor(standardRect.Left * sx), 0, Math.Max(0, frameSize.Width - 1));
        var top = Math.Clamp((int)Math.Floor(standardRect.Top * sy), 0, Math.Max(0, frameSize.Height - 1));
        var right = Math.Clamp((int)Math.Ceiling(standardRect.Right * sx), left + 1, frameSize.Width);
        var bottom = Math.Clamp((int)Math.Ceiling(standardRect.Bottom * sy), top + 1, frameSize.Height);
        return Rectangle.FromLTRB(left, top, right, bottom);
    }

    private static double Fraction(ProbeFrame frame, int[] rect, Func<Color, bool> predicate)
    {
        var local = frame.MapRect(rect);
        if (local.Width <= 0 || local.Height <= 0)
        {
            return 0;
        }

        var hits = 0;
        var total = 0;
        for (var y = local.Top; y < local.Bottom; y += 2)
        {
            for (var x = local.Left; x < local.Right; x += 2)
            {
                total++;
                if (predicate(frame.GetPixel(x, y)))
                {
                    hits++;
                }
            }
        }

        return total == 0 ? 0 : hits / (double)total;
    }

    private static bool Matches(Color pixel, Color expected)
    {
        if (IsBlue(expected))
        {
            return IsBlue(pixel);
        }

        if (IsYellow(expected))
        {
            return IsYellow(pixel);
        }

        return IsRed(expected) ? IsRed(pixel) : pixel.IsCloseTo(expected, 26);
    }

    private static bool IsBlue(Color color)
    {
        return color.B >= 100 && (color.B - color.R) >= 50 && (color.B - color.G) >= 25;
    }

    private static bool IsYellow(Color color)
    {
        return color.R >= 170 && color.G >= 130 && color.B <= 110;
    }

    private static bool IsRed(Color color)
    {
        return color.R >= 150 && color.G <= 110 && color.B <= 110;
    }

    private static bool IsGreyText(Color pixel)
    {
        var maximum = Math.Max(pixel.R, Math.Max(pixel.G, pixel.B));
        var minimum = Math.Min(pixel.R, Math.Min(pixel.G, pixel.B));
        return minimum >= 90 && maximum <= 205 && (maximum - minimum) <= 22;
    }

    private static double Luminance(Color color)
    {
        return ((color.R * 299) + (color.G * 587) + (color.B * 114)) / 1000.0;
    }
}
