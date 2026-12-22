using System.Drawing;
using ZZZManager.Core;

namespace ZZZManager.Scanning;

/// <summary>On-screen state read from the warehouse detail panel.</summary>
public readonly record struct DiscPanelState(bool? Locked, bool? Discarded, string? Rarity);

/// <summary>
/// Reads the lock and discard state (and the rarity badge) of the selected warehouse disc from
/// the detail panel pixels. The profile points <c>lockButton</c>, <c>trashButton</c> and
/// <c>rarityBadge</c> mark the button / badge centers at 1920×1080.
/// <para>
/// A button is "active" (disc locked / marked as discarded) when it is drawn highlighted: its
/// circle background turns light gray and the glyph dark. The median luminance inside a square
/// around the button center separates the two states (inactive ≈ 0–15, active ≈ 89+), so a
/// threshold of 50 is safe. A missing point or an unreadable badge returns null (fail closed).
/// </para>
/// </summary>
public static class DiscStateProbe
{
    public const int ButtonBoxHalfSize = 20;
    public const int RarityBoxHalfSize = 21;
    public const int ActiveMedianLuminance = 80;
    public const int MinimumRaritySamples = 30;

    /// <summary>
    /// Distance in profile pixels from the top of the level pill (the row anchor) down to the
    /// center of the rarity badge beside it. Independent of how many lines the disc title wraps to.
    /// </summary>
    public const int RarityBadgeCenterOffsetFromPillTop = 22;

    public static DiscPanelState Read(Bitmap frame, ScanProfile profile)
    {
        var anchorTop = ResolveAnchorTop(frame, profile);
        var offsetY = ResolveRowOffsetY(anchorTop, profile);
        var locked = ReadButtonActive(frame, profile, "lockButton", offsetY);
        var discarded = ReadButtonActive(frame, profile, "trashButton", offsetY);
        var rarity = ReadRarity(frame, profile, offsetY, anchorTop);
        return new DiscPanelState(locked, discarded, rarity);
    }

    public static bool? ReadButtonActive(Bitmap frame, ScanProfile profile, string pointKey)
    {
        var anchorTop = ResolveAnchorTop(frame, profile);
        return ReadButtonActive(frame, profile, pointKey, ResolveRowOffsetY(anchorTop, profile));
    }

    private static bool? ReadButtonActive(Bitmap frame, ScanProfile profile, string pointKey, int offsetY)
    {
        if (!profile.Points.TryGetValue(pointKey, out var point) || point.Length != 2)
        {
            return null;
        }

        var center = ToPixel(point, frame.Size, profile, offsetY);
        var halfX = ScaleDistance(ButtonBoxHalfSize, frame.Width, profile.StandardScreen[0]);
        var halfY = ScaleDistance(ButtonBoxHalfSize, frame.Height, profile.StandardScreen[1]);
        var luminances = new List<int>((halfX * 2) * (halfY * 2));
        for (var y = center.Y - halfY; y < center.Y + halfY; y++)
        {
            for (var x = center.X - halfX; x < center.X + halfX; x++)
            {
                if ((uint)x >= (uint)frame.Width || (uint)y >= (uint)frame.Height)
                {
                    continue;
                }

                luminances.Add(Luminance(frame.GetPixel(x, y)));
            }
        }

        if (luminances.Count < 64)
        {
            return null;
        }

        luminances.Sort();
        var median = luminances[luminances.Count / 2];
        return median >= ActiveMedianLuminance;
    }

    public static string? ReadRarity(Bitmap frame, ScanProfile profile)
    {
        var anchorTop = ResolveAnchorTop(frame, profile);
        return ReadRarity(frame, profile, ResolveRowOffsetY(anchorTop, profile), anchorTop);
    }

    private static string? ReadRarity(Bitmap frame, ScanProfile profile, int offsetY, int? anchorTop)
    {
        if (!profile.Points.TryGetValue("rarityBadge", out var point) || point.Length != 2)
        {
            return null;
        }

        // With a dynamic row anchor the badge always sits beside the level pill, whatever the
        // calibrated point Y was (a one-line capture calibrates it ~33 px higher than a two-line
        // one). Follow the detected level pill vertically and use the calibrated X only; fall
        // back to the seeded point + measured offset when the anchor is not detected.
        var standardCenter = anchorTop is { } pillTop && profile.RowAnchor is { IsEnabled: true }
            ? new[] { point[0], pillTop + RarityBadgeCenterOffsetFromPillTop }
            : new[] { point[0], point[1] + offsetY };
        var center = ToPixel(standardCenter, frame.Size, profile);
        var halfX = ScaleDistance(RarityBoxHalfSize, frame.Width, profile.StandardScreen[0]);
        var halfY = ScaleDistance(RarityBoxHalfSize, frame.Height, profile.StandardScreen[1]);
        var red = 0;
        var green = 0;
        var blue = 0;
        var count = 0;
        for (var y = center.Y - halfY; y < center.Y + halfY; y++)
        {
            for (var x = center.X - halfX; x < center.X + halfX; x++)
            {
                if ((uint)x >= (uint)frame.Width || (uint)y >= (uint)frame.Height)
                {
                    continue;
                }

                var color = frame.GetPixel(x, y);
                var maximum = Math.Max(color.R, Math.Max(color.G, color.B));
                var minimum = Math.Min(color.R, Math.Min(color.G, color.B));
                if (maximum < 128 || maximum == 0 || (maximum - minimum) / (double)maximum < 0.6)
                {
                    continue;
                }

                red += color.R;
                green += color.G;
                blue += color.B;
                count++;
            }
        }

        if (count < MinimumRaritySamples)
        {
            return null;
        }

        var average = Color.FromArgb(red / count, green / count, blue / count);
        return profile.MatchRarity(average);
    }

    public static int Luminance(Color color) => ((color.R * 299) + (color.G * 587) + (color.B * 114)) / 1000;

    private static int? ResolveAnchorTop(Bitmap frame, ScanProfile profile)
    {
        var layout = profile.RowAnchor;
        if (layout is not { IsEnabled: true })
        {
            return null;
        }

        using var pixels = ProfileRoiResolver.PixelMap.Create(frame);
        return ProfileRoiResolver.TryDetectAnchorTop(
            pixels, profile.StandardScreen, frame.Size, layout, out var anchorTop)
            ? anchorTop
            : null;
    }

    /// <summary>
    /// Vertical shift (in profile pixels) of the detail panel content when the profile uses a
    /// <see cref="RowAnchorLayout"/>: a one-line disc title moves the level pill and the rarity
    /// badge next to it upward compared with the seeded two-line layout.
    /// </summary>
    private static int ResolveRowOffsetY(int? anchorTop, ScanProfile profile)
    {
        var layout = profile.RowAnchor;
        if (anchorTop is not { } top || layout is not { IsEnabled: true })
        {
            return 0;
        }

        return top - layout.SeedAnchorTop;
    }

    private static Point ToPixel(int[] profilePoint, Size frameSize, ScanProfile profile, int offsetY = 0)
    {
        var x = (int)Math.Round(profilePoint[0] * frameSize.Width / (double)profile.StandardScreen[0]);
        var y = (int)Math.Round((profilePoint[1] + offsetY) * frameSize.Height / (double)profile.StandardScreen[1]);
        return new Point(
            Math.Clamp(x, 0, Math.Max(0, frameSize.Width - 1)),
            Math.Clamp(y, 0, Math.Max(0, frameSize.Height - 1)));
    }

    private static int ScaleDistance(int profileDistance, int framePixels, int standardPixels)
    {
        return Math.Max(1, (int)Math.Round(profileDistance * framePixels / (double)standardPixels));
    }
}
