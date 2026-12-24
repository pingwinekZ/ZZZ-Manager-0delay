using ZZZManager.Core;

namespace ZZZManager.Scanning;

/// <summary>Screen that owns a Drive Disc filter drawer (the Filter Sets dialog is shared).</summary>
public enum FilterContext
{
    Warehouse,
    Agent,
}

public sealed record FilterApplyResult(bool Applied, bool EmptyFilterVerified, string Message)
{
    public static FilterApplyResult Success(string message) => new(true, true, message);

    public static FilterApplyResult Failed(string message, bool emptyFilterVerified) =>
        new(false, emptyFilterVerified, message);
}

/// <summary>The only component that clicks in-game Drive Disc filter controls.</summary>
public interface IDriveDiscFilterController
{
    Task<FilterApplyResult> ApplyAsync(
        FilterContext context,
        IReadOnlyCollection<string> sets,
        IReadOnlyCollection<int> partitions,
        CancellationToken cancellationToken);

    Task<bool> ResetAsync(FilterContext context, CancellationToken cancellationToken);
}

/// <summary>Primitive UI operations used by <see cref="DriveDiscFilterController"/> (fake in tests).</summary>
public interface IFilterDevice
{
    Bitmap Capture();

    /// <summary>
    /// Captures only a standard-coordinate region of the client (clamped to the client area) for
    /// pixel probes, instead of the whole frame.
    /// </summary>
    ProbeFrame CaptureRegion(int[] standardRect);

    /// <summary>Left-clicks a point in standard 1920x1080 profile coordinates.</summary>
    void Click(int[] standardPoint);

    /// <summary>Moves to a standard point and sends one wheel event.</summary>
    void Wheel(int[] standardPoint, int delta);

    /// <summary>Finds OCR text lines inside a standard-coordinate rectangle of the frame.</summary>
    IReadOnlyList<Rectangle> FindNameLines(Bitmap frame, Rectangle standardNameRect);

    /// <summary>Recognizes text in standard-coordinate rectangles of the frame (one result per rectangle).</summary>
    IReadOnlyList<string> Recognize(Bitmap frame, IReadOnlyList<Rectangle> standardRects);

    /// <summary>
    /// True when the Agent Guides button is visible at the agent filter-button position. The agent
    /// Equipment filter button shares that position, so a click must be refused while this is true.
    /// </summary>
    bool IsAgentGuidesVisible();
}

/// <summary>Filter request built from job instructions or an equip target.</summary>
public sealed record DriveDiscFilterRequest(string[] Sets, int[] Partitions)
{
    public bool IsEmpty => Sets.Length == 0 && Partitions.Length == 0;
}

/// <summary>
/// Contiguous group of warehouse job instructions (StartIndex..EndIndex) that share one filter.
/// Partitions are always applied before sets.
/// </summary>
public sealed record WarehouseFilterBatch(
    int StartIndex,
    int EndIndex,
    string[] Sets,
    int[] Partitions,
    bool SkipFilter)
{
    public bool Contains(int instructionIndex) => instructionIndex >= StartIndex && instructionIndex <= EndIndex;

    public bool HasFilter => !SkipFilter && (Sets.Length > 0 || Partitions.Length > 0);
}

/// <summary>
/// Pure filter planning for warehouse jobs and agent equips. Warehouse batches are contiguous
/// chunks of the instruction list: their sets are the union of the batch's sets (capped at the
/// calibrated selected-set limit) and their partitions the union of the batch's slot numbers.
/// </summary>
public static class DriveDiscFilterPlanner
{
    public const int DefaultMaxSelectedSets = 4;

    public static IReadOnlyList<WarehouseFilterBatch> BuildWarehouseBatches(
        IReadOnlyList<JobInstruction> instructions,
        int maxSelectedSets,
        int totalCatalogSets)
    {
        ArgumentNullException.ThrowIfNull(instructions);
        var limit = Math.Max(1, maxSelectedSets);
        var batches = new List<WarehouseFilterBatch>();
        var start = 0;
        while (start < instructions.Count)
        {
            var sets = new List<string>();
            var partitions = new List<int>();
            var end = start;
            while (end < instructions.Count)
            {
                var instruction = instructions[end];
                var setKey = instruction.Disc.SetKey ?? string.Empty;
                var partition = int.TryParse(instruction.Disc.SlotKey, out var slot) && slot is >= 1 and <= 6 ? slot : 0;
                var isNewSet = setKey.Length > 0 && !sets.Contains(setKey, StringComparer.OrdinalIgnoreCase);
                if (isNewSet && sets.Count >= limit && end > start)
                {
                    break;
                }

                if (isNewSet)
                {
                    sets.Add(setKey);
                }

                if (partition > 0 && !partitions.Contains(partition))
                {
                    partitions.Add(partition);
                }

                end++;
            }

            sets.Sort(StringComparer.Ordinal);
            partitions.Sort();
            // Selecting all 6 partitions is the same as selecting none: drop them so the app does
            // not click every slot button for a job that needs discs of every slot.
            if (partitions.Count >= 6)
            {
                partitions.Clear();
            }

            // Selection by every set and no partition narrowing does not narrow the list at all.
            var skip = totalCatalogSets > 0 && sets.Count >= totalCatalogSets && partitions.Count == 0;
            batches.Add(new WarehouseFilterBatch(start, end - 1, sets.ToArray(), partitions.ToArray(), skip));
            start = end;
        }

        return batches;
    }

    /// <summary>Agent equipment applies only the set portion: the clicked slot already limits the list.</summary>
    public static DriveDiscFilterRequest ForAgentSet(string setKey)
    {
        return new DriveDiscFilterRequest([setKey], Array.Empty<int>());
    }

    /// <summary>Trims, de-duplicates and caps a requested set list (order preserved).</summary>
    public static string[] NormalizeSets(IEnumerable<string>? sets, int maxSelectedSets)
    {
        if (sets is null)
        {
            return Array.Empty<string>();
        }

        var limit = Math.Max(1, maxSelectedSets);
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in sets)
        {
            var trimmed = raw?.Trim() ?? string.Empty;
            if (trimmed.Length > 0 && seen.Add(trimmed) && result.Count < limit)
            {
                result.Add(trimmed);
            }
        }

        return result.ToArray();
    }
}

/// <summary>Maps OCR set text (tile names and drawer selected rows) to catalog set keys.</summary>
public static class DriveDiscFilterMatcher
{
    public static string? MatchSetName(GameCatalogs catalogs, string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var trimmed = text.Trim();
        var direct = DiscPanelInterpreter.ResolveSetKey(catalogs, trimmed);
        if (direct is not null)
        {
            return direct;
        }

        // Drawer selected row: "Monument of the Star - DEF ×17" (OCR may read × as x or X).
        foreach (var separator in new[] { " - ", " – ", " — ", " ×", " x ", " X ", "×", " x" })
        {
            var index = trimmed.IndexOf(separator, StringComparison.Ordinal);
            if (index > 0)
            {
                var key = DiscPanelInterpreter.ResolveSetKey(catalogs, trimmed[..index].Trim());
                if (key is not null)
                {
                    return key;
                }
            }
        }

        string? bestKey = null;
        var bestLength = 0;
        foreach (var (setKey, label) in catalogs.DiscSetNames)
        {
            if (label.Length > bestLength
                && trimmed.Contains(label, StringComparison.OrdinalIgnoreCase))
            {
                bestKey = setKey;
                bestLength = label.Length;
            }
        }

        if (bestKey is not null)
        {
            return bestKey;
        }

        // OCR can read only one line of a two-line tile name (e.g. "Melody" or "Blade Song").
        // A unique normalized containment resolves it; ambiguous pieces such as "Electro" fail closed.
        var normalized = DiscPanelText.NameKey(trimmed);
        if (normalized.Length >= 4)
        {
            string? partialKey = null;
            var partialCount = 0;
            foreach (var (setKey, label) in catalogs.DiscSetNames)
            {
                var normalizedLabel = DiscPanelText.NameKey(label);
                if (normalizedLabel.Length > normalized.Length
                    && normalizedLabel.Contains(normalized, StringComparison.Ordinal))
                {
                    partialKey = setKey;
                    partialCount++;
                }
            }

            if (partialCount == 1)
            {
                return partialKey;
            }
        }

        return null;
    }

    /// <summary>Returns the catalog key for a requested set key (case-insensitive), or null when unknown.</summary>
    public static string? CanonicalSetKey(GameCatalogs catalogs, string? setKey)
    {
        if (string.IsNullOrWhiteSpace(setKey))
        {
            return null;
        }

        var trimmed = setKey.Trim();
        foreach (var known in catalogs.DiscSetNames.Keys)
        {
            if (string.Equals(known, trimmed, StringComparison.OrdinalIgnoreCase))
            {
                return known;
            }
        }

        return null;
    }
}

public readonly record struct FilteredCell(int Row, int Column, int FilteredIndex);

public sealed record FilteredPagePlan(IReadOnlyList<FilteredCell> Cells, int NextFilteredIndex);

/// <summary>
/// Pure walk helpers for a filtered warehouse list. The filtered list has no relation to the full
/// inventory count: tiles are scanned only where an occupied tile is detected, and the filtered
/// index is the position in the filtered list (row-major over occupied tiles).
/// </summary>
public static class FilteredWalkPlan
{
    public static int CountOccupied(IReadOnlyList<IReadOnlyList<bool>> occupancy)
    {
        var count = 0;
        foreach (var row in occupancy)
        {
            foreach (var occupied in row)
            {
                if (occupied)
                {
                    count++;
                }
            }
        }

        return count;
    }

    public static bool IsEmptyView(IReadOnlyList<IReadOnlyList<bool>> occupancy) =>
        CountOccupied(occupancy) == 0;

    public static bool HasOccupiedBetween(IReadOnlyList<IReadOnlyList<bool>> occupancy, int firstRow, int lastRow)
    {
        for (var row = Math.Max(0, firstRow); row <= Math.Min(occupancy.Count - 1, lastRow); row++)
        {
            foreach (var occupied in occupancy[row])
            {
                if (occupied)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>True when every occupied tile fits into one visible page (all rows are safe to click).</summary>
    public static bool IsOnePage(IReadOnlyList<IReadOnlyList<bool>> occupancy, int visibleRows)
    {
        var rows = Math.Max(1, visibleRows);
        return occupancy.Count <= rows && !HasOccupiedBetween(occupancy, rows, occupancy.Count - 1);
    }

    /// <summary>
    /// Occupied cells to scan in the current view (row-major, with sequential filtered indices),
    /// skipping already-scanned rows and the auto-scroll edge rows when the view is not at that end.
    /// </summary>
    public static FilteredPagePlan CellsToScan(
        IReadOnlyList<IReadOnlyList<bool>> occupancy,
        int visibleRows,
        int firstRowIndex,
        int nextRowIndex,
        bool atTop,
        bool atBottom,
        int nextFilteredIndex)
    {
        var rowsToScan = WarehouseWalkPlan.VisibleRowsToScan(
            visibleRows,
            firstRowIndex,
            nextRowIndex,
            atTop,
            atBottom,
            totalRows: null);
        var cells = new List<FilteredCell>();
        var index = nextFilteredIndex;
        foreach (var visibleRow in rowsToScan)
        {
            if (visibleRow < 0 || visibleRow >= occupancy.Count)
            {
                continue;
            }

            var row = occupancy[visibleRow];
            for (var column = 0; column < row.Count; column++)
            {
                if (row[column])
                {
                    cells.Add(new FilteredCell(visibleRow, column, index++));
                }
            }
        }

        return new FilteredPagePlan(cells, index);
    }

    /// <summary>Final check: filtered indices are exactly 0..N-1, each once.</summary>
    public static bool CoversFilteredList(IReadOnlyList<int> indices)
    {
        for (var i = 0; i < indices.Count; i++)
        {
            if (indices[i] != i)
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>Ordered steps of a filter apply operation (partitions always precede sets).</summary>
public enum FilterOperationStep
{
    OpenDrawer,
    ResetDrawer,
    SelectPartitions,
    OpenSetDialog,
    ResetSetDialog,
    SelectSets,
    ConfirmSetDialog,
    CloseDrawer,
    VerifyActive,
}

public static class DriveDiscFilterPlan
{
    public static IReadOnlyList<FilterOperationStep> StepsFor(
        FilterContext context,
        bool hasPartitions,
        bool hasSets,
        bool drawerAlreadyOpen)
    {
        var steps = new List<FilterOperationStep>();
        if (!drawerAlreadyOpen)
        {
            steps.Add(FilterOperationStep.OpenDrawer);
        }

        steps.Add(FilterOperationStep.ResetDrawer);
        if (context == FilterContext.Warehouse && hasPartitions)
        {
            steps.Add(FilterOperationStep.SelectPartitions);
        }

        if (hasSets)
        {
            steps.Add(FilterOperationStep.OpenSetDialog);
            steps.Add(FilterOperationStep.ResetSetDialog);
            steps.Add(FilterOperationStep.SelectSets);
            steps.Add(FilterOperationStep.ConfirmSetDialog);
        }

        steps.Add(FilterOperationStep.CloseDrawer);
        steps.Add(FilterOperationStep.VerifyActive);
        return steps;
    }
}
