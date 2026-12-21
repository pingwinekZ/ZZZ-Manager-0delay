using System.Drawing.Drawing2D;
using ZZZManager.Scanning;

namespace ZZZManager.Calibration;

/// <summary>
/// Draws the layout profile (grid cells, OCR rectangles and navigation points) over a captured
/// client-area screenshot so calibration can confirm that the coordinates still match the game UI.
/// Profile coordinates are 1920×1080 client pixels and are scaled into the destination rectangle.
/// Selected targets are highlighted; a single selected rectangle gets resize handles, while a
/// multi-selection is marked with '+' labels so it can be moved as a group.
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
    private static readonly Color SelectionColor = Color.FromArgb(255, 255, 255, 255);
    private static readonly Color SelectionBorderColor = Color.FromArgb(255, 0, 140, 200);
    private static readonly Color GroupSelectionColor = Color.FromArgb(255, 120, 255, 140);
    private const float GridHandleHitSize = 9f;

    public const float HandleSize = 8f;

    public static void Draw(
        Graphics graphics,
        Rectangle destination,
        ScanProfile profile,
        IReadOnlyList<ProfileTarget>? selection = null,
        ProfileTarget? primary = null,
        IReadOnlyDictionary<string, int[]>? displayRectangles = null,
        string? layoutNote = null)
    {
        var originX = destination.X;
        var originY = destination.Y;
        var scaleX = destination.Width / (float)profile.StandardScreen[0];
        var scaleY = destination.Height / (float)profile.StandardScreen[1];

        float X(float profileX) => originX + (profileX * scaleX);
        float Y(float profileY) => originY + (profileY * scaleY);
        float SX(float width) => width * scaleX;
        float SY(float height) => height * scaleY;

        var selected = new HashSet<ProfileTarget>();
        if (selection is not null)
        {
            foreach (var target in selection)
            {
                selected.Add(target);
            }
        }

        if (primary is { } primaryTarget && selected.Contains(primaryTarget))
        {
            // The primary is drawn with '*' and owns the resize handles for single selections.
        }
        else
        {
            primary = null;
        }

        var multiple = selected.Count > 1;
        var primaryRectBounds = (RectangleF?)null;

        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var labelFont = new Font("Segoe UI", 8f, FontStyle.Bold, GraphicsUnit.Point);

        // Grid cells: center of every visible tile (1-based row/column). The spacing handles sit
        // halfway between the first two cells of the first row/column.
        var grid = GridGeometry.FromProfile(profile);
        if (grid is { } geometry)
        {
            using var cellPen = new Pen(CellColor, 1.5f);
            using var cellBrush = new SolidBrush(Color.FromArgb(210, CellColor));
            var offsetSelected = selected.Contains(new ProfileTarget("driveDiscOffset", true));
            var stepSelected = selected.Contains(new ProfileTarget("driveDiscStep", true));
            var radius = Math.Max(2f, 5f * Math.Max(scaleX, scaleY));

            using var guidePen = new Pen(Color.FromArgb(150, CellColor), 1f)
            {
                DashStyle = DashStyle.Dash
            };
            if (geometry.ColumnSpacingHandle is { } columnHandle)
            {
                var first = geometry.CellCenter(1, 1);
                var second = geometry.CellCenter(1, 2);
                graphics.DrawLine(guidePen, X(first.X), Y(first.Y), X(second.X), Y(second.Y));
            }

            if (geometry.RowSpacingHandle is { } rowHandle)
            {
                var first = geometry.CellCenter(1, 1);
                var second = geometry.CellCenter(2, 1);
                graphics.DrawLine(guidePen, X(first.X), Y(first.Y), X(second.X), Y(second.Y));
            }

            for (var row = 1; row <= geometry.Rows; row++)
            {
                for (var column = 1; column <= geometry.Columns; column++)
                {
                    var (cx, cy) = geometry.CellCenter(row, column);
                    var px = X(cx);
                    var py = Y(cy);
                    graphics.DrawEllipse(cellPen, px - radius, py - radius, radius * 2, radius * 2);
                    graphics.FillEllipse(cellBrush, px - 1.5f, py - 1.5f, 3f, 3f);

                    if (offsetSelected && row == 1 && column == 1)
                    {
                        // Highlight the first tile center so the grid driver (offset) is visible.
                        using var highlightPen = new Pen(SelectionColor, 2f);
                        graphics.DrawEllipse(highlightPen, px - radius - 3, py - radius - 3, (radius + 3) * 2, (radius + 3) * 2);
                    }
                }
            }

            // Spacing handles: squares between the first two cells of the first row and column.
            if (geometry.ColumnSpacingHandle is { } columnPoint)
            {
                DrawGridHandle(graphics, X((float)columnPoint.X), Y((float)columnPoint.Y), stepSelected, horizontal: true);
            }

            if (geometry.RowSpacingHandle is { } rowPoint)
            {
                DrawGridHandle(graphics, X((float)rowPoint.X), Y((float)rowPoint.Y), stepSelected, horizontal: false);
            }
        }

        // Profile rectangles (x1, y1, x2, y2 in 1920×1080 client pixels). When the profile has a
        // row anchor, the preview passes the resolved (image-specific) rectangles so the overlay
        // matches what OCR actually reads on a one-line or two-line title capture.
        foreach (var (key, storedRect) in profile.Rectangles)
        {
            var rect = displayRectangles is not null && displayRectangles.TryGetValue(key, out var resolvedRect)
                ? resolvedRect
                : storedRect;
            var target = new ProfileTarget(key, false);
            var isSelected = selected.Contains(target);
            var isPrimary = primary == target;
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
                "inventoryCount" or "warehouseTitle" => (InventoryColor, 2f, false),
                _ => (RoiColor, 1.5f, false)
            };
            if (isSelected)
            {
                // Halo so selected rectangles stand out over the normal palette. Group members
                // (non-primary) use a green halo so the primary remains distinguishable.
                using var halo = new Pen(isPrimary ? SelectionColor : GroupSelectionColor, 1.25f)
                {
                    DashStyle = DashStyle.Dot
                };
                graphics.DrawRectangle(halo, x - 2f, y - 2f, width + 4f, height + 4f);
            }

            using var pen = new Pen(color, isSelected ? thickness + 0.75f : thickness);
            if (dashed)
            {
                pen.DashStyle = DashStyle.Dash;
            }

            graphics.DrawRectangle(pen, x, y, width, height);
            if (isPrimary)
            {
                primaryRectBounds = new RectangleF(x, y, width, height);
            }

            if (isSelected || key is not ("rowAlignProbeRect" or "panelChangeProbeRect" or "detailPanel"))
            {
                var suffix = isPrimary ? " *" : isSelected ? " +" : "";
                DrawLabel(graphics, labelFont, key + suffix, x, y);
            }
        }

        // Navigation points.
        using var pointPen = new Pen(PointColor, 2f);
        var cross = Math.Max(4f, 7f * Math.Max(scaleX, scaleY));
        foreach (var (key, point) in profile.Points)
        {
            // The grid offset/step drivers are represented by the yellow cell dots and the spacing
            // handles instead of crosshairs.
            if (key is "driveDiscOffset" or "driveDiscStep")
            {
                continue;
            }

            if (GridGeometry.IsDriverKey(key) && !selected.Contains(new ProfileTarget(key, true)))
            {
                continue;
            }

            var target = new ProfileTarget(key, true);
            var isSelected = selected.Contains(target);
            var isPrimary = primary == target;
            var px = X(point[0]);
            var py = Y(point[1]);
            pointPen.Width = isPrimary ? 3f : isSelected ? 2.5f : 2f;
            pointPen.Color = isPrimary ? SelectionColor : isSelected ? GroupSelectionColor : PointColor;
            graphics.DrawLine(pointPen, px - cross, py, px + cross, py);
            graphics.DrawLine(pointPen, px, py - cross, px, py + cross);
            graphics.DrawEllipse(pointPen, px - cross * 0.6f, py - cross * 0.6f, cross * 1.2f, cross * 1.2f);
            if (isSelected)
            {
                using var highlightPen = new Pen(isPrimary ? SelectionBorderColor : GroupSelectionColor, 2f);
                graphics.DrawEllipse(highlightPen, px - cross - 2f, py - cross - 2f, (cross + 2f) * 2, (cross + 2f) * 2);
            }

            var suffix = isPrimary ? " *" : isSelected ? " +" : "";
            DrawLabel(graphics, labelFont, key + suffix, px + cross + 3, py - cross - 3);
        }

        // Resize handles are only offered for a single selected rectangle; drawn last so they sit
        // above every other overlay element.
        if (!multiple && primaryRectBounds is { } handleBounds)
        {
            DrawHandles(graphics, handleBounds.X, handleBounds.Y, handleBounds.Width, handleBounds.Height);
        }

        // Header legend.
        var legend = $"Overlay: profile '{profile.Name}' ({profile.StandardScreen[0]}x{profile.StandardScreen[1]})";
        if (!string.IsNullOrEmpty(layoutNote))
        {
            legend += $" | {layoutNote}";
        }
        if (primary is { } selectedTarget)
        {
            if (selectedTarget.IsPoint && profile.Points.TryGetValue(selectedTarget.Key, out var selectedPoint))
            {
                legend += $" | point '{selectedTarget.Key}' = ({selectedPoint[0]}, {selectedPoint[1]})";
            }
            else if (!selectedTarget.IsPoint && profile.Rectangles.TryGetValue(selectedTarget.Key, out var selectedRect))
            {
                legend += $" | rect '{selectedTarget.Key}' = ({selectedRect[0]}, {selectedRect[1]})-({selectedRect[2]}, {selectedRect[3]})";
            }
        }

        if (grid is { } gridInfo
            && primary is { IsPoint: true } gridTarget
            && gridTarget.Key is "driveDiscOffset" or "driveDiscStep" or "selectionTileCenterOffset")
        {
            legend += $" | grid first=({gridInfo.FirstCenterX},{gridInfo.FirstCenterY}) step=({gridInfo.StepX},{gridInfo.StepY})";
        }

        if (multiple)
        {
            legend += $" | {selected.Count} targets selected (drag or arrow keys moves all)";
        }

        var legendSize = graphics.MeasureString(legend, labelFont);
        using var legendBrush = new SolidBrush(Color.FromArgb(180, 0, 0, 0));
        using var legendText = new SolidBrush(Color.White);
        var legendRect = new RectangleF(originX + 6, originY + Math.Max(6, destination.Height - legendSize.Height - 8),
            legendSize.Width + 10, legendSize.Height + 4);
        graphics.FillRectangle(legendBrush, legendRect);
        graphics.DrawString(legend, labelFont, legendText, legendRect.X + 5, legendRect.Y + 2);
    }

    private static void DrawGridHandle(Graphics graphics, float x, float y, bool selected, bool horizontal)
    {
        var size = GridHandleHitSize;
        var half = size / 2f;
        var rectangle = new RectangleF(x - half, y - half, size, size);
        using var fill = new SolidBrush(CellColor);
        using var border = new Pen(Color.FromArgb(40, 32, 0), 1.5f);
        graphics.FillRectangle(fill, rectangle);
        graphics.DrawRectangle(border, rectangle.X, rectangle.Y, rectangle.Width, rectangle.Height);
        if (selected)
        {
            using var halo = new Pen(SelectionColor, 2f);
            graphics.DrawRectangle(halo, rectangle.X - 2f, rectangle.Y - 2f, rectangle.Width + 4f, rectangle.Height + 4f);
        }

        // Small tick showing the axis the handle controls.
        using var tick = new Pen(Color.FromArgb(50, 40, 0), 1.5f);
        if (horizontal)
        {
            graphics.DrawLine(tick, x - 3f, y, x + 3f, y);
        }
        else
        {
            graphics.DrawLine(tick, x, y - 3f, x, y + 3f);
        }
    }

    public static void DrawHandles(Graphics graphics, float x, float y, float width, float height)
    {
        var handleSize = HandleSize;
        var midX = x + (width / 2f);
        var midY = y + (height / 2f);
        (float X, float Y)[] handles =
        [
            (x, y), (midX, y), (x + width, y), (x + width, midY),
            (x + width, y + height), (midX, y + height), (x, y + height), (x, midY)
        ];
        using var fill = new SolidBrush(SelectionColor);
        using var border = new Pen(SelectionBorderColor, 1.5f);
        foreach (var (hx, hy) in handles)
        {
            var rectangle = new RectangleF(hx - (handleSize / 2f), hy - (handleSize / 2f), handleSize, handleSize);
            graphics.FillRectangle(fill, rectangle);
            graphics.DrawRectangle(border, rectangle.X, rectangle.Y, rectangle.Width, rectangle.Height);
        }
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
