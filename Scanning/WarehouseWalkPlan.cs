namespace ZZZManager.Scanning;

public enum WalkScrollKind
{
    NoMove,
    Moved,
    Ambiguous,
}

public readonly record struct WalkScrollOutcome(
    WalkScrollKind Kind,
    int ShiftRows,
    bool BottomReached,
    string Reason)
{
    public bool Ambiguous => Kind == WalkScrollKind.Ambiguous;

    public bool Moved => Kind == WalkScrollKind.Moved;
}

/// <summary>
/// Pure walk plan for the warehouse grid. The game auto-scrolls the list when a disc in the top
/// visible row or the bottom visible row is clicked while the list is not at that end. The plan
/// never clicks those edge rows: at the top it scans the top rows but not the bottom row, in the
/// middle it scans only the inner rows (2nd and 3rd of 4), and at the bottom it scans the inner
/// rows plus the bottom row. Each scroll step targets two rows: one notch that moves two rows, or
/// two notches that each move one row.
/// </summary>
public static class WarehouseWalkPlan
{
    public const int TargetScrollRows = 2;

    public static int TotalRows(int inventoryCount, int columns)
    {
        var safeColumns = Math.Max(1, columns);
        return inventoryCount <= 0 ? 0 : (inventoryCount + safeColumns - 1) / safeColumns;
    }

    public static bool IsAtBottom(int firstRowIndex, int visibleRows, int totalRows) =>
        firstRowIndex + Math.Max(1, visibleRows) >= totalRows;

    /// <summary>
    /// True when the scanned tile indices contain every inventory index exactly once (or are
    /// unique and non-negative when the inventory count is unknown). The scanner uses this as a
    /// final fail-closed check before reporting a complete scan.
    /// </summary>
    public static bool CoversInventory(IReadOnlyList<int> indices, int? inventoryCount)
    {
        if (indices.Count == 0)
        {
            return inventoryCount is null or 0;
        }

        if (inventoryCount is { } count)
        {
            if (count <= 0 || indices.Count != count)
            {
                return false;
            }
        }

        var seen = new HashSet<int>();
        foreach (var index in indices)
        {
            if (index < 0)
            {
                return false;
            }

            if (inventoryCount is { } total && index >= total)
            {
                return false;
            }

            if (!seen.Add(index))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Visible row indices (0-based, top of the grid first) to scan in the current view. Visible
    /// row 0 is only scanned at the top, visible row 3 is only scanned at the bottom, and rows
    /// before <paramref name="nextRowIndex"/> or past <paramref name="totalRows"/> are skipped.
    /// </summary>
    public static IReadOnlyList<int> VisibleRowsToScan(
        int visibleRows,
        int firstRowIndex,
        int nextRowIndex,
        bool atTop,
        bool atBottom,
        int? totalRows = null)
    {
        if (visibleRows <= 0)
        {
            return Array.Empty<int>();
        }

        var first = atTop ? 0 : 1;
        var last = atBottom ? visibleRows - 1 : visibleRows - 2;
        var rows = new List<int>();
        for (var visibleRow = Math.Max(0, first); visibleRow <= Math.Min(visibleRows - 1, last); visibleRow++)
        {
            var globalRow = firstRowIndex + visibleRow;
            if (globalRow < nextRowIndex)
            {
                continue;
            }

            if (totalRows is { } total && globalRow >= total)
            {
                continue;
            }

            rows.Add(visibleRow);
        }

        return rows;
    }

    public static bool NeedsSecondNotch(RowShiftDecision first) =>
        first.Kind == RowShiftKind.OneRow;

    public static WalkScrollOutcome ResolveScroll(RowShiftDecision first, RowShiftDecision? second)
    {
        switch (first.Kind)
        {
            case RowShiftKind.NoMove:
                return new WalkScrollOutcome(WalkScrollKind.NoMove, 0, true, first.Reason);
            case RowShiftKind.Ambiguous:
                return new WalkScrollOutcome(WalkScrollKind.Ambiguous, 0, false, first.Reason);
            case RowShiftKind.TwoRows:
                return new WalkScrollOutcome(WalkScrollKind.Moved, TargetScrollRows, false, first.Reason);
            case RowShiftKind.OneRow:
                if (second is null)
                {
                    return new WalkScrollOutcome(WalkScrollKind.Moved, 1, false, first.Reason);
                }

                return second.Value.Kind switch
                {
                    RowShiftKind.OneRow => new WalkScrollOutcome(WalkScrollKind.Moved, TargetScrollRows, false, "two one-row notches"),
                    RowShiftKind.NoMove => new WalkScrollOutcome(WalkScrollKind.Moved, 1, true, "one row then list end"),
                    RowShiftKind.Ambiguous => new WalkScrollOutcome(WalkScrollKind.Ambiguous, 0, false, second.Value.Reason),
                    RowShiftKind.TwoRows => new WalkScrollOutcome(WalkScrollKind.Ambiguous, 0, false, "scroll shift exceeded two rows"),
                    _ => new WalkScrollOutcome(WalkScrollKind.Ambiguous, 0, false, "unknown scroll shift"),
                };
            default:
                return new WalkScrollOutcome(WalkScrollKind.Ambiguous, 0, false, "unknown scroll shift");
        }
    }
}
