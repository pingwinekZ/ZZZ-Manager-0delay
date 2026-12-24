using System.Drawing;

namespace ZZZManager.Scanning;

/// <summary>
/// A capture of the game client, optionally cropped to the region a pixel probe needs.
/// Standard 1920x1080 profile coordinates are mapped through the full client size and the
/// captured pixel region so probes can run on a small capture instead of the whole client
/// frame. <see cref="PixelBounds"/> is in client pixels; all pixels read from the frame are
/// relative to the captured bitmap.
/// </summary>
public sealed class ProbeFrame : IDisposable
{
    private readonly Bitmap _bitmap;
    private readonly bool _ownsBitmap;
    private readonly Rectangle _pixelBounds;
    private readonly Size _clientSize;
    private readonly int[] _standardScreen;

    public ProbeFrame(
        Bitmap bitmap,
        Rectangle pixelBounds,
        Size clientSize,
        int[] standardScreen,
        bool ownsBitmap = true)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        _bitmap = bitmap;
        _ownsBitmap = ownsBitmap;
        _pixelBounds = pixelBounds;
        _clientSize = clientSize;
        _standardScreen = standardScreen;
    }

    /// <summary>Wraps an existing full-client bitmap without taking ownership of it.</summary>
    public static ProbeFrame Full(Bitmap bitmap, ScanProfile profile)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        ArgumentNullException.ThrowIfNull(profile);
        return new ProbeFrame(
            bitmap,
            new Rectangle(Point.Empty, bitmap.Size),
            bitmap.Size,
            profile.StandardScreen,
            ownsBitmap: false);
    }

    public int Width => _bitmap.Width;
    public int Height => _bitmap.Height;
    public Bitmap Bitmap => _bitmap;

    /// <summary>Captured rectangle in client pixels.</summary>
    public Rectangle PixelBounds => _pixelBounds;

    /// <summary>Full client size in pixels, used to scale standard profile coordinates.</summary>
    public Size ClientSize => _clientSize;

    public Color GetPixel(int x, int y) => _bitmap.GetPixel(x, y);

    /// <summary>
    /// True when the captured pixels contain visible UI content. An all-black capture (blank,
    /// occluded or not-yet-rendered frame) returns false so callers never trust it as an observed
    /// UI state such as "drawer closed and filter inactive".
    /// </summary>
    public bool HasContent(int minimumChannel = 24)
    {
        if (Width <= 0 || Height <= 0)
        {
            return false;
        }

        var stepX = Math.Max(1, Width / 48);
        var stepY = Math.Max(1, Height / 48);
        for (var y = 0; y < Height; y += stepY)
        {
            for (var x = 0; x < Width; x += stepX)
            {
                var pixel = _bitmap.GetPixel(x, y);
                if (Math.Max(pixel.R, Math.Max(pixel.G, pixel.B)) >= minimumChannel)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Maps a standard-coordinate rectangle to this frame's local pixels, clamped to the captured
    /// region. Returns <see cref="Rectangle.Empty"/> when the rectangle does not intersect it.
    /// </summary>
    public Rectangle MapRect(int[] rect)
    {
        if (rect.Length < 4
            || Width <= 0
            || Height <= 0
            || _standardScreen.Length < 2
            || _standardScreen[0] <= 0
            || _standardScreen[1] <= 0)
        {
            return Rectangle.Empty;
        }

        var sx = _clientSize.Width / (double)_standardScreen[0];
        var sy = _clientSize.Height / (double)_standardScreen[1];
        var left = (int)Math.Floor(Math.Min(rect[0], rect[2]) * sx);
        var top = (int)Math.Floor(Math.Min(rect[1], rect[3]) * sy);
        var right = (int)Math.Ceiling(Math.Max(rect[0], rect[2]) * sx);
        var bottom = (int)Math.Ceiling(Math.Max(rect[1], rect[3]) * sy);
        var clip = Rectangle.Intersect(
            Rectangle.FromLTRB(left, top, right, bottom),
            _pixelBounds);
        if (clip.Width <= 0 || clip.Height <= 0)
        {
            return Rectangle.Empty;
        }

        return new Rectangle(
            clip.Left - _pixelBounds.Left,
            clip.Top - _pixelBounds.Top,
            clip.Width,
            clip.Height);
    }

    public void Dispose()
    {
        if (_ownsBitmap)
        {
            _bitmap.Dispose();
        }
    }
}
