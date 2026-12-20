using System.Drawing.Drawing2D;
using ZZZManager.Scanning;

namespace ZZZManager.Calibration;

/// <summary>
/// Draws the layout profile (grid cells, OCR rectangles and navigation points) over a captured
/// client-area screenshot so calibration can confirm that the coordinates still match the game UI.
/// Profile coordinates are 1920×1080 client pixels and are scaled into the destination rectangle.
/// </summary>
public static class LayoutOverlayRenderer
{
    private static readonly Color GridColor = Color.FromArgb(255, 255, 170, 0);
    private static readonly Color PanelColor = Color.FromArgb(255, 255, 80, 80);
    private static readonly Color RoiColor = Color.FromArgb(235, 0, 220, 255);
    private static readonly Color ProbeColor = Color.FromArgb(200, 190, 190, 190);
    private static readonly Color InventoryColor = Color.FromArgb(235, 120, 255, 120);
    private static readonly Color PointColor = Color.FromArgb(255, 255, 80, 220);
    private static readonly Color CellColor = Color.FromArgb(255, 255, 220, 64);

    public static void Draw(Graphics graphics, Rectangle destination, ScanProfile profile)
    {
        var originX = destination.X;
        var originY = destination.Y;
        var scaleX = destination.Width / (float)profile.StandardScreen[0];
        var scaleY = destination.Height / (float)profile.StandardScreen[1];

        float X(float profileX) => originX + (profileX * scaleX);
        float Y(float profileY) => originY + (profileY * scaleY);
        float SX(float width) => width * scaleX;
        float SY(float height) => height * scaleY;

        graphics.SmoothingMode = SmoothingMode.AntiAlias;

        // Grid cells: center of every visible tile (1-based row/column).
        var offset = profile.Points.GetValueOrDefault("driveDiscOffset");
        var step = profile.Points.GetValueOrDefault("driveDiscStep");
        var centerOffset = profile.Points.GetValueOrDefault("selectionTileCenterOffset", [-49, -53]);
        if (offset is not null && step is not null)
        {
            using var cellPen = new Pen(CellColor, 1.5f);
            using var cellBrush = new SolidBrush(Color.FromArgb(210, CellColor));
            for (var row = 1; row <= profile.VisibleRows; row++)
            {
                for (var column = 1; column <= profile.VisibleColumns; column++)
                {
                    var cx = offset[0] + (column * step[0]) + centerOffset[0];
                    var cy = offset[1] + (row * step[1]) + centerOffset[1];
                    var px = X(cx);
                    var py = Y(cy);
                    var radius = Math.Max(2f, 5f * Math.Max(scaleX, scaleY));
                    graphics.DrawEllipse(cellPen, px - radius, py - radius, radius * 2, radius * 2);
                    graphics.FillEllipse(cellBrush, px - 1.5f, py - 1.5f, 3f, 3f);
                }
            }
        }

        // Profile rectangles (x1, y1, x2, y2 in 1920×1080 client pixels).
        using var labelFont = new Font("Segoe UI", 8f, FontStyle.Bold, GraphicsUnit.Point);
        foreach (var (key, rect) in profile.Rectangles)
        {
            var x = X(rect[0]);
            var y = Y(rect[1]);
            var width = SX(rect[2] - rect[0]);
            var height = SY(rect[3] - rect[1]);
            var (color, thickness, dashed) = key switch
            {
                "listGridRect" => (GridColor, 2.5f, false),
                "rowAlignProbeRect" => (ProbeColor, 1.5f, true),
                "detailPanel" => (PanelColor, 2.5f, false),
                "panelChangeProbeRect" => (ProbeColor, 1.5f, true),
                "inventoryCount" => (InventoryColor, 2f, false),
                _ => (RoiColor, 1.5f, false)
            };
            using var pen = new Pen(color, thickness);
            if (dashed)
            {
                pen.DashStyle = DashStyle.Dash;
            }

            graphics.DrawRectangle(pen, x, y, width, height);
            if (key is not ("rowAlignProbeRect" or "panelChangeProbeRect" or "detailPanel"))
            {
                DrawLabel(graphics, labelFont, key, x, y);
            }
        }

        // Navigation points.
        using var pointPen = new Pen(PointColor, 2f);
        var cross = Math.Max(4f, 7f * Math.Max(scaleX, scaleY));
        foreach (var (key, point) in profile.Points)
        {
            if (key is "driveDiscOffset" or "driveDiscStep" or "selectionTileCenterOffset" or "statBackgroundOffset")
            {
                continue;
            }

            var px = X(point[0]);
            var py = Y(point[1]);
            graphics.DrawLine(pointPen, px - cross, py, px + cross, py);
            graphics.DrawLine(pointPen, px, py - cross, px, py + cross);
            graphics.DrawEllipse(pointPen, px - cross * 0.6f, py - cross * 0.6f, cross * 1.2f, cross * 1.2f);
            DrawLabel(graphics, labelFont, key, px + cross + 3, py - cross - 3);
        }

        // Header legend.
        var legend = $"Overlay: profile '{profile.Name}' ({profile.StandardScreen[0]}x{profile.StandardScreen[1]})";
        var legendSize = graphics.MeasureString(legend, labelFont);
        using var legendBrush = new SolidBrush(Color.FromArgb(170, 0, 0, 0));
        using var legendText = new SolidBrush(Color.White);
        var legendRect = new RectangleF(originX + 6, originY + 6, legendSize.Width + 10, legendSize.Height + 4);
        graphics.FillRectangle(legendBrush, legendRect);
        graphics.DrawString(legend, labelFont, legendText, legendRect.X + 5, legendRect.Y + 2);
    }

    private static void DrawLabel(Graphics graphics, Font font, string text, float x, float y)
    {
        var size = graphics.MeasureString(text, font);
        using var background = new SolidBrush(Color.FromArgb(160, 0, 0, 0));
        using var foreground = new SolidBrush(Color.White);
        var rectangle = new RectangleF(x, Math.Max(0, y - size.Height), size.Width + 4, size.Height);
        graphics.FillRectangle(background, rectangle);
        graphics.DrawString(text, font, foreground, rectangle.X + 2, rectangle.Y);
    }
}
