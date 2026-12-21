using System.Drawing;

namespace ZZZManager.Scanning;

/// <summary>
/// Scrollbar thumb geometry in captured-frame pixels. <see cref="Top"/> and <see cref="Bottom"/> are
/// sub-pixel edges estimated from the thumb's anti-aliased luminance profile. The thumb height is
/// proportional to the visible rows and the thumb travel per row is proportional to the thumb
/// height divided by the visible row count, independent of how many discs are in storage.
/// </summary>
public readonly record struct WarehouseScrollbarThumb(double Top, double Bottom)
{
    public double Height => Bottom - Top;

    public double Center => (Top + Bottom) / 2.0;
}

/// <summary>
/// Locates the warehouse list scrollbar thumb (light-gray vertical bar in the gutter between the
/// disc grid and the detail panel). The profile's <c>scrollBarTop</c>/<c>scrollBarBottom</c> points
/// mark the track; the up/down arrow buttons sit just outside those points and are excluded by the
/// sampling margin. Missing points, missing thumb, multiple bright runs or a too-small thumb are
/// reported as errors (fail closed).
/// </summary>
public static class WarehouseScrollbarProbe
{
    private const double BrightnessFraction = 0.45;
    private const double TrackMarginPixels = 10;
    private const int HorizontalHalfWidthPixels = 2;
    private const double MinimumThumbHeightPixels = 3;

    public static bool TryRead(
        Bitmap frame,
        ScanProfile profile,
        out WarehouseScrollbarThumb thumb,
        out string error)
    {
        thumb = default;
        if (!profile.Points.TryGetValue("scrollBarTop", out var topPoint) || topPoint.Length < 2
            || !profile.Points.TryGetValue("scrollBarBottom", out var bottomPoint) || bottomPoint.Length < 2)
        {
            error = "profile is missing scrollBarTop/scrollBarBottom points";
            return false;
        }

        if (profile.StandardScreen.Length < 2
            || profile.StandardScreen[0] <= 0
            || profile.StandardScreen[1] <= 0)
        {
            error = "profile standard screen is invalid";
            return false;
        }

        var sx = frame.Width / (double)profile.StandardScreen[0];
        var sy = frame.Height / (double)profile.StandardScreen[1];
        if (sx <= 0 || sy <= 0)
        {
            error = "frame size is invalid";
            return false;
        }

        var centerX = (int)Math.Round(topPoint[0] * sx);
        var topY = Math.Min(topPoint[1], bottomPoint[1]) * sy;
        var bottomY = Math.Max(topPoint[1], bottomPoint[1]) * sy;
        var margin = TrackMarginPixels * sy;
        var startY = Math.Clamp((int)Math.Floor(topY - margin), 0, Math.Max(0, frame.Height - 1));
        var endY = Math.Clamp((int)Math.Ceiling(bottomY + margin), 0, Math.Max(0, frame.Height - 1));
        if (endY - startY < MinimumThumbHeightPixels * sy)
        {
            error = "scrollbar track window is too small";
            return false;
        }

        var expectedLuminance = 128.0;
        if (profile.Colors.ContainsKey("scrollBar"))
        {
            expectedLuminance = Luminance(profile.Color("scrollBar"));
        }

        if (expectedLuminance < 32)
        {
            error = "scrollBar color is too dark";
            return false;
        }

        var threshold = expectedLuminance * BrightnessFraction;
        var halfWidth = Math.Max(1, (int)Math.Round(HorizontalHalfWidthPixels * sx));
        var luminance = new double[endY - startY + 1];
        for (var y = startY; y <= endY; y++)
        {
            var max = 0.0;
            for (var x = Math.Max(0, centerX - halfWidth); x <= Math.Min(frame.Width - 1, centerX + halfWidth); x++)
            {
                var value = Luminance(frame.GetPixel(x, y));
                if (value > max)
                {
                    max = value;
                }
            }

            luminance[y - startY] = max;
        }

        var runs = new List<(int Start, int End)>();
        int? runStart = null;
        for (var index = 0; index < luminance.Length; index++)
        {
            var bright = luminance[index] >= threshold;
            if (bright && runStart is null)
            {
                runStart = index;
            }
            else if (!bright && runStart is not null)
            {
                runs.Add((runStart.Value, index - 1));
                runStart = null;
            }
        }

        if (runStart is not null)
        {
            runs.Add((runStart.Value, luminance.Length - 1));
        }

        var minimumRun = Math.Max(2, MinimumThumbHeightPixels * sy);
        runs = runs.Where(run => (run.End - run.Start + 1) >= minimumRun).ToList();
        if (runs.Count == 0)
        {
            error = "scrollbar thumb not detected";
            return false;
        }

        if (runs.Count > 1)
        {
            error = $"multiple bright runs on the scrollbar strip ({runs.Count})";
            return false;
        }

        // Weighted centroid over the detected run plus one row above/below to include anti-aliased
        // edges. Coverage (luminance / expected thumb luminance) also yields the sub-pixel height.
        var run = runs[0];
        var first = Math.Max(0, run.Start - 1);
        var last = Math.Min(luminance.Length - 1, run.End + 1);
        double weightSum = 0;
        double weightedY = 0;
        for (var index = first; index <= last; index++)
        {
            var coverage = Math.Clamp(luminance[index] / expectedLuminance, 0, 1);
            if (coverage <= 0)
            {
                continue;
            }

            weightSum += coverage;
            weightedY += (startY + index) * coverage;
        }

        if (weightSum < minimumRun)
        {
            error = "scrollbar thumb is too small to measure";
            return false;
        }

        var center = weightedY / weightSum;
        var height = weightSum;
        thumb = new WarehouseScrollbarThumb(center - (height / 2.0), center + (height / 2.0));
        error = string.Empty;
        return true;
    }

    private static double Luminance(Color color) =>
        (color.R * 299 + color.G * 587 + color.B * 114) / 1000.0;
}

/// <summary>
/// Converts scrollbar thumb measurements into row-shift decisions. The thumb height equals
/// <c>trackHeight * visibleRows / totalRows</c>, so moving one row shifts the thumb by
/// <c>thumbHeight / visibleRows</c> pixels regardless of inventory size; the thumb height measured
/// in the frame is therefore the calibration scale. The angle/position of the row contents does
/// not matter, which keeps the decision reliable even when neighboring rows contain identical
/// discs (the failure mode of row-image signatures).
/// </summary>
public static class WarehouseScrollMotion
{
    public const double RowToleranceRows = 0.35;
    public const double NoMoveToleranceRows = 0.30;
    public const double MaximumHeightDriftRatio = 0.15;
    public const double MinimumThumbHeightPixels = 2.0;
    public const double TopContainTolerancePixels = 2.0;

    public static RowShiftDecision DecideShift(
        WarehouseScrollbarThumb before,
        WarehouseScrollbarThumb after,
        int visibleRows)
    {
        if (visibleRows <= 0)
        {
            return new RowShiftDecision(RowShiftKind.Ambiguous, 0, 0, 0, "invalid visible row count");
        }

        var height = before.Height;
        if (height < MinimumThumbHeightPixels || after.Height < MinimumThumbHeightPixels)
        {
            return new RowShiftDecision(RowShiftKind.Ambiguous, 0, 0, 0, "scrollbar thumb is too small");
        }

        if (Math.Abs(after.Height - height) > Math.Max(1.0, height * MaximumHeightDriftRatio))
        {
            return new RowShiftDecision(RowShiftKind.Ambiguous, 0, 0, 0, "scrollbar thumb height changed");
        }

        var pixelsPerRow = height / visibleRows;
        var delta = after.Center - before.Center;
        var rows = delta / pixelsPerRow;
        if (Math.Abs(rows) <= NoMoveToleranceRows)
        {
            return new RowShiftDecision(RowShiftKind.NoMove, 0, 0, 0, $"scrollbar unchanged ({delta:F2}px)");
        }

        if (Math.Abs(rows - 1) <= RowToleranceRows)
        {
            return new RowShiftDecision(RowShiftKind.OneRow, 1, 0, 0, $"scrollbar moved one row ({delta:F2}px)");
        }

        if (Math.Abs(rows - 2) <= RowToleranceRows)
        {
            return new RowShiftDecision(RowShiftKind.TwoRows, 2, 0, 0, $"scrollbar moved two rows ({delta:F2}px)");
        }

        if (rows < -NoMoveToleranceRows)
        {
            return new RowShiftDecision(RowShiftKind.Ambiguous, 0, 0, 0, $"scrollbar moved up while scrolling down ({delta:F2}px)");
        }

        return new RowShiftDecision(RowShiftKind.Ambiguous, 0, 0, 0, $"scrollbar moved {rows:F2} rows ({delta:F2}px)");
    }

    /// <summary>
    /// True when the calibrated top track point lies inside the thumb's vertical span, i.e. the
    /// thumb is parked at the top of its track. Used together with a stable thumb measurement
    /// across repeated wheel-up batches before the scan may click the top row.
    /// </summary>
    public static bool IsAtTop(
        WarehouseScrollbarThumb thumb,
        double trackTopY,
        double tolerancePixels = TopContainTolerancePixels)
    {
        return thumb.Top <= trackTopY + tolerancePixels
            && thumb.Bottom >= trackTopY - tolerancePixels;
    }

    public static RowShiftDecision DecideShiftUp(
        WarehouseScrollbarThumb before,
        WarehouseScrollbarThumb after,
        int visibleRows)
    {
        if (visibleRows <= 0)
        {
            return new RowShiftDecision(RowShiftKind.Ambiguous, 0, 0, 0, "invalid visible row count");
        }

        var height = before.Height;
        if (height < MinimumThumbHeightPixels || after.Height < MinimumThumbHeightPixels)
        {
            return new RowShiftDecision(RowShiftKind.Ambiguous, 0, 0, 0, "scrollbar thumb is too small");
        }

        if (Math.Abs(after.Height - height) > Math.Max(1.0, height * MaximumHeightDriftRatio))
        {
            return new RowShiftDecision(RowShiftKind.Ambiguous, 0, 0, 0, "scrollbar thumb height changed");
        }

        var pixelsPerRow = height / visibleRows;
        var delta = before.Center - after.Center;
        var rows = delta / pixelsPerRow;
        if (Math.Abs(rows) <= NoMoveToleranceRows)
        {
            return new RowShiftDecision(RowShiftKind.NoMove, 0, 0, 0, $"scrollbar unchanged ({delta:F2}px)");
        }

        if (Math.Abs(rows - 1) <= RowToleranceRows)
        {
            return new RowShiftDecision(RowShiftKind.OneRow, 1, 0, 0, $"scrollbar moved up one row ({delta:F2}px)");
        }

        if (Math.Abs(rows - 2) <= RowToleranceRows)
        {
            return new RowShiftDecision(RowShiftKind.TwoRows, 2, 0, 0, $"scrollbar moved up two rows ({delta:F2}px)");
        }

        if (rows > NoMoveToleranceRows)
        {
            return new RowShiftDecision(RowShiftKind.Ambiguous, 0, 0, 0, $"scrollbar moved down while scrolling up ({delta:F2}px)");
        }

        return new RowShiftDecision(RowShiftKind.Ambiguous, 0, 0, 0, $"scrollbar moved {rows:F2} rows ({delta:F2}px)");
    }
}
