using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace ZZZManager.Scanning;

/// <summary>Luminance grid sampled from the detail-panel change probe rectangle.</summary>
public sealed record WarehousePanelSignature(int Width, int Height, byte[] Luminance)
{
    public int SampleCount => Luminance.Length;
}

/// <summary>Result of comparing two detail-panel change signatures.</summary>
public readonly record struct WarehousePanelDifference(
    int ChangedSamples,
    int TotalSamples,
    double MeanAbsoluteDifference,
    bool Changed);

/// <summary>
/// Dense luminance probe for the disc detail panel. The previous 4×12 sparse signature missed
/// single-digit and substat changes on similar discs, so the scanner treated changed panels as
/// unchanged and waited for the full load timeout. This probe samples the whole probe rectangle
/// on a 2 px grid and counts samples whose luminance moved by at least 28 levels: identical
/// captures have zero changed samples while even a single changed digit changes many.
/// </summary>
public static class WarehousePanelChangeProbe
{
    public const int DefaultStridePixels = 2;
    public const int ChangedLuminanceDelta = 28;
    public const int MinimumChangedSamples = 8;

    public static WarehousePanelSignature Capture(Bitmap frame, Rectangle rect, int stridePixels = DefaultStridePixels)
    {
        ArgumentNullException.ThrowIfNull(frame);
        var bounds = Rectangle.Intersect(rect, new Rectangle(Point.Empty, frame.Size));
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            return new WarehousePanelSignature(0, 0, Array.Empty<byte>());
        }

        var stride = Math.Max(1, stridePixels);
        var width = (bounds.Width + stride - 1) / stride;
        var height = (bounds.Height + stride - 1) / stride;
        var samples = new byte[width * height];
        if (frame.PixelFormat is PixelFormat.Format32bppArgb or PixelFormat.Format32bppPArgb or PixelFormat.Format32bppRgb)
        {
            var data = frame.LockBits(bounds, ImageLockMode.ReadOnly, frame.PixelFormat);
            try
            {
                var row = new byte[Math.Abs(data.Stride)];
                var index = 0;
                for (var y = 0; y < bounds.Height; y += stride)
                {
                    var rowPointer = IntPtr.Add(data.Scan0, y * data.Stride);
                    Marshal.Copy(rowPointer, row, 0, row.Length);
                    for (var x = 0; x < bounds.Width; x += stride)
                    {
                        var offset = x * 4;
                        var blue = row[offset];
                        var green = row[offset + 1];
                        var red = row[offset + 2];
                        samples[index++] = (byte)((red * 299 + green * 587 + blue * 114) / 1000);
                    }
                }

                return new WarehousePanelSignature(width, height, samples);
            }
            finally
            {
                frame.UnlockBits(data);
            }
        }

        var fallbackIndex = 0;
        for (var y = 0; y < bounds.Height; y += stride)
        {
            for (var x = 0; x < bounds.Width; x += stride)
            {
                var color = frame.GetPixel(bounds.Left + x, bounds.Top + y);
                samples[fallbackIndex++] = (byte)((color.R * 299 + color.G * 587 + color.B * 114) / 1000);
            }
        }

        return new WarehousePanelSignature(width, height, samples);
    }

    public static WarehousePanelDifference Compare(WarehousePanelSignature baseline, WarehousePanelSignature current)
    {
        if (baseline.Luminance.Length == 0
            || baseline.Width != current.Width
            || baseline.Height != current.Height
            || baseline.Luminance.Length != current.Luminance.Length)
        {
            return new WarehousePanelDifference(int.MaxValue, 1, double.PositiveInfinity, Changed: true);
        }

        var changed = 0;
        long absoluteDifference = 0;
        var before = baseline.Luminance;
        var after = current.Luminance;
        for (var i = 0; i < before.Length; i++)
        {
            var difference = Math.Abs(before[i] - after[i]);
            absoluteDifference += difference;
            if (difference >= ChangedLuminanceDelta)
            {
                changed++;
            }
        }

        var mean = absoluteDifference / (double)before.Length;
        return new WarehousePanelDifference(
            changed,
            before.Length,
            mean,
            changed >= MinimumChangedSamples);
    }
}
