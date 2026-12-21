using ZZZManager.Scanning;

namespace ZZZManager.Calibration;

/// <summary>
/// Resolves the visible disc-grid cell centers (the yellow dots in the calibration overlay) from
/// the profile's grid driver points. Cell lookups are 1-based to match the game grid.
/// </summary>
public readonly record struct GridGeometry(
    int FirstCenterX,
    int FirstCenterY,
    int StepX,
    int StepY,
    int Rows,
    int Columns)
{
    public const int ColumnStepHandle = 1;
    public const int RowStepHandle = 2;

    public static bool IsDriverKey(string key) =>
        key is "driveDiscOffset" or "driveDiscStep" or "selectionTileCenterOffset" or "statBackgroundOffset";

    public static GridGeometry? FromProfile(ScanProfile profile)
    {
        if (!profile.Points.TryGetValue("driveDiscOffset", out var offset)
            || !profile.Points.TryGetValue("driveDiscStep", out var step)
            || offset.Length < 2
            || step.Length < 2)
        {
            return null;
        }

        var centerOffset = profile.Points.GetValueOrDefault("selectionTileCenterOffset", [-49, -53]);
        var offsetX = centerOffset is { Length: >= 2 } ? centerOffset[0] : 0;
        var offsetY = centerOffset is { Length: >= 2 } ? centerOffset[1] : 0;
        return new GridGeometry(
            offset[0] + step[0] + offsetX,
            offset[1] + step[1] + offsetY,
            step[0],
            step[1],
            Math.Max(1, profile.VisibleRows),
            Math.Max(1, profile.VisibleColumns));
    }

    public (int X, int Y) CellCenter(int row, int column) =>
        (FirstCenterX + ((column - 1) * StepX), FirstCenterY + ((row - 1) * StepY));

    /// <summary>
    /// Midpoint between the first two cells of the first row (column spacing handle). Dragging it
    /// changes the column spacing while keeping the first cell anchored.
    /// </summary>
    public (double X, double Y)? ColumnSpacingHandle =>
        Columns >= 2 ? (FirstCenterX + (StepX / 2.0), FirstCenterY) : null;

    /// <summary>
    /// Midpoint between the first two cells of the first column (row spacing handle). Dragging it
    /// changes the row spacing while keeping the first cell anchored.
    /// </summary>
    public (double X, double Y)? RowSpacingHandle =>
        Rows >= 2 ? (FirstCenterX, FirstCenterY + (StepY / 2.0)) : null;
}
