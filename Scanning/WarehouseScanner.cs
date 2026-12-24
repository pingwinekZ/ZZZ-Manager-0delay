using System.Diagnostics;
using System.Drawing;
using ZZZManager.Calibration;
using ZZZManager.Core;
using ZZZManager.Ocr;

namespace ZZZManager.Scanning;

public enum WarehouseScanFailure
{
    None,
    UiError,
    OcrError,
    Cancelled,
}

/// <summary>One warehouse tile as read by the scan walk.</summary>
public sealed record ScannedDisc(
    int Index,
    int Row,
    int Column,
    ObservedDisc? Observation,
    string Rarity,
    bool? Locked,
    bool? Discarded,
    IReadOnlyList<string> Problems,
    string RawTitle,
    string RawPanel)
{
    public bool IsReadable => Observation is not null;
}

/// <summary>Result of a verify-only warehouse walk. <see cref="Discs"/> holds every tile read.</summary>
public sealed record WarehouseScanReport(
    WarehouseScanFailure Failure,
    string? FailureMessage,
    int? InventoryCount,
    int? InventoryCapacity,
    IReadOnlyList<ScannedDisc> Discs)
{
    public bool Complete => Failure == WarehouseScanFailure.None;

    public int ReadableCount
    {
        get
        {
            var count = 0;
            foreach (var disc in Discs)
            {
                if (disc.IsReadable)
                {
                    count++;
                }
            }

            return count;
        }
    }

    public int FailedCount => Discs.Count - ReadableCount;

    public static WarehouseScanReport Failed(WarehouseScanFailure failure, string message, int? inventoryCount = null, int? capacity = null, IReadOnlyList<ScannedDisc>? discs = null)
    {
        return new WarehouseScanReport(failure, message, inventoryCount, capacity, discs ?? Array.Empty<ScannedDisc>());
    }
}

/// <summary>
/// Verify-only English warehouse scanner (M2). Opens no menus and presses no action keys: it
/// requires the Drive Disc Storage screen to be visible, scrolls to the top, clicks tiles, reads
/// the detail panel with PP-OCRv5 plus the lock/discard/rarity pixel probes, and scrolls down two
/// rows at a time until the inventory ends. The game auto-scrolls the list when a disc in the top
/// or bottom visible row is clicked while the list is not at that end, so the walk skips those
/// edge rows: top rows at the top, inner rows (2nd and 3rd) while scrolling, and the bottom row
/// at the list end. Any unreadable panel is recorded with its problems instead of being guessed;
/// ambiguous scrolling stops the walk (fail closed).
/// </summary>
public sealed class WarehouseScanner
{
    private const int TopBatchWheelTicks = 4;
    private const int TopStableBatches = 2;
    private const double TopStablePixels = 0.5;
    private const double TopTrackTolerancePixels = 2.0;
    private const double ScrollSettleTolerancePixels = 0.5;
    private const int ScrollSettlePollMs = 40;
    private const int ScrollSettleMaxPolls = 8;
    private const int DefaultMaxDiscs = 4000;

    // Only the detail-panel text ROIs belong to a disc read. OrderedRoiKeys() also includes
    // layout rectangles (grid, header, probe areas); OCR'ing those huge regions on every cell
    // makes one disc scan take seconds instead of a few hundred milliseconds.
    private static readonly string[] DetailRoiKeys =
    [
        "name",
        "level",
        "mainStat",
        "mainStatValue",
        "subStat1",
        "subStatValue1",
        "subStat2",
        "subStatValue2",
        "subStat3",
        "subStatValue3",
        "subStat4",
        "subStatValue4",
    ];

    private readonly GameWindow _window;
    private readonly ScanProfile _profile;
    private readonly GameCatalogs _catalogs;
    private readonly PaddleOcrRecognizer _recognizer;
    private readonly Action<string>? _log;

    private int? _lastInventoryCount;
    private int? _lastTotalRows;
    private int _lastColumns = 9;
    private int _lastVisibleRows = 4;
    private int _lastFirstRowIndex = -1;
    private bool _filteredMode;

    private enum FilteredTopResult
    {
        Ok,
        OnePage,
        Failed,
    }

    private readonly record struct CellTiming(long PanelWaitMs, int PanelPolls, bool PanelTimedOut, long OcrMs);

    public WarehouseScanner(
        GameWindow window,
        ScanProfile profile,
        GameCatalogs catalogs,
        PaddleOcrRecognizer recognizer,
        Action<string>? log = null)
    {
        _window = window;
        _profile = profile;
        _catalogs = catalogs;
        _recognizer = recognizer;
        _log = log;
    }

    public async Task<WarehouseScanReport> ScanAsync(
        CancellationToken cancellationToken,
        Func<ScannedDisc, bool>? shouldStop = null,
        bool filtered = false,
        Func<ScannedDisc, CancellationToken, Task<bool>>? onScanned = null)
    {
        _filteredMode = filtered;
        if (filtered)
        {
            return await ScanFilteredAsync(cancellationToken, shouldStop, onScanned).ConfigureAwait(false);
        }

        var discs = new List<ScannedDisc>();
        var scanWatch = Stopwatch.StartNew();
        long totalPanelWaitMs = 0;
        long maxPanelWaitMs = 0;
        long totalOcrMs = 0;
        var panelTimeouts = 0;
        var scannedCells = 0;
        int? inventoryCount = null;
        int? capacity = null;
        try
        {
            // 1. The warehouse must already be open; no navigation keys are pressed.
            var (frame, count, cap, headerError) = ReadHeader();
            if (headerError is not null)
            {
                return WarehouseScanReport.Failed(WarehouseScanFailure.UiError, headerError);
            }

            inventoryCount = count;
            capacity = cap;
            _lastFirstRowIndex = -1;
            Log($"Warehouse scan start: header OK, inventory {inventoryCount?.ToString() ?? "unknown"}/{capacity?.ToString() ?? "?"}.");

            var columns = Math.Max(1, _profile.VisibleColumns);
            var visibleRows = Math.Max(1, _profile.VisibleRows);
            var maxDiscs = inventoryCount is { } known ? Math.Min(Math.Max(known, 1), 10000) : DefaultMaxDiscs;
            var totalRows = inventoryCount is { } totalKnown
                ? WarehouseWalkPlan.TotalRows(totalKnown, columns)
                : (int?)null;
            if (totalRows == 0)
            {
                frame?.Dispose();
                Log("Warehouse scan complete: inventory is empty.");
                return new WarehouseScanReport(WarehouseScanFailure.None, null, inventoryCount, capacity, discs);
            }

            _lastInventoryCount = inventoryCount;
            _lastTotalRows = totalRows;
            _lastColumns = columns;
            _lastVisibleRows = visibleRows;

            // 2. Scroll the list to the top and verify the scrollbar thumb is at the top of its
            // track before clicking a tile. The walk never clicks a tile in the top/bottom edge
            // row while the list can still auto-scroll there.
            frame?.Dispose();
            frame = null;
            if (!await ScrollToTopAsync(totalRows, visibleRows, cancellationToken).ConfigureAwait(false))
            {
                return WarehouseScanReport.Failed(
                    WarehouseScanFailure.UiError,
                    "Could not confirm the top of the Drive Disc Storage list; scan stopped without clicking a tile.");
            }

            _lastFirstRowIndex = 0;
            frame = Capture();
            var firstRowIndex = 0;
            var nextRowIndex = 0;
            var bottomReached = false;

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var lastFrame = frame ?? Capture();
                frame = null;

                var atTop = firstRowIndex == 0;
                var atBottom = bottomReached
                    || (totalRows is { } knownRows && WarehouseWalkPlan.IsAtBottom(firstRowIndex, visibleRows, knownRows));
                var rowsToScan = WarehouseWalkPlan.VisibleRowsToScan(
                    visibleRows,
                    firstRowIndex,
                    nextRowIndex,
                    atTop,
                    atBottom,
                    totalRows);

                foreach (var visibleRow in rowsToScan)
                {
                    var globalRow = firstRowIndex + visibleRow;
                    for (var column = 0; column < columns; column++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var globalIndex = (globalRow * columns) + column;
                        if (inventoryCount is { } inventory && globalIndex >= inventory)
                        {
                            break;
                        }

                        if (globalIndex >= maxDiscs)
                        {
                            lastFrame.Dispose();
                            return new WarehouseScanReport(
                                WarehouseScanFailure.UiError,
                                $"Scan stopped at the safety limit of {maxDiscs} disc(s); the inventory count is unknown.",
                                inventoryCount,
                                capacity,
                                discs);
                        }

                        var scanned = await ScanCellAsync(
                            lastFrame,
                            visibleRow,
                            column,
                            globalIndex,
                            cancellationToken).ConfigureAwait(false);
                        if (scanned.NewFrame is not null)
                        {
                            lastFrame.Dispose();
                            lastFrame = scanned.NewFrame;
                        }

                        discs.Add(scanned.Disc);
                        scannedCells++;
                        totalPanelWaitMs += scanned.Timing.PanelWaitMs;
                        maxPanelWaitMs = Math.Max(maxPanelWaitMs, scanned.Timing.PanelWaitMs);
                        totalOcrMs += scanned.Timing.OcrMs;
                        if (scanned.Timing.PanelTimedOut)
                        {
                            panelTimeouts++;
                        }

                        // On-the-go actions run while the disc is still the selected tile, before
                        // the scan decides whether every batch target is already resolved.
                        var acted = onScanned is not null
                            && await onScanned(scanned.Disc, cancellationToken).ConfigureAwait(false);
                        if (shouldStop is not null && shouldStop(scanned.Disc))
                        {
                            lastFrame.Dispose();
                            Log($"Warehouse scan stopped early at tile #{globalIndex + 1}.");
                            return new WarehouseScanReport(WarehouseScanFailure.None, null, inventoryCount, capacity, discs);
                        }

                        if (acted)
                        {
                            // A key press changed the detail panel; the old frame is not a valid
                            // baseline for the next panel-change wait.
                            lastFrame.Dispose();
                            lastFrame = Capture();
                        }

                        if (scanned.Timing.PanelTimedOut || scanned.Timing.PanelWaitMs >= 300)
                        {
                            Log($"Warehouse cell #{globalIndex + 1} r{globalRow + 1}c{column + 1}: panel {scanned.Timing.PanelWaitMs}ms ({scanned.Timing.PanelPolls} poll(s){(scanned.Timing.PanelTimedOut ? ", timeout" : string.Empty)}), OCR {scanned.Timing.OcrMs}ms.");
                        }
                    }

                    nextRowIndex = Math.Max(nextRowIndex, globalRow + 1);
                }

                if (totalRows is { } expectedRows && nextRowIndex >= expectedRows)
                {
                    lastFrame.Dispose();
                    if (CoverageProblem(discs, inventoryCount) is { } coverageError)
                    {
                        return new WarehouseScanReport(
                            WarehouseScanFailure.UiError,
                            coverageError,
                            inventoryCount,
                            capacity,
                            discs);
                    }

                    Log($"Warehouse scan complete: {discs.Count} tile(s) read ({discs.Count(d => d.IsReadable)} readable).");
                    return new WarehouseScanReport(WarehouseScanFailure.None, null, inventoryCount, capacity, discs);
                }

                if (bottomReached)
                {
                    lastFrame.Dispose();
                    if (totalRows is { } bottomRows && nextRowIndex < bottomRows)
                    {
                        return new WarehouseScanReport(
                            WarehouseScanFailure.UiError,
                            $"List reached the bottom before every inventory row was scanned ({nextRowIndex}/{bottomRows} rows); scan stopped.",
                            inventoryCount,
                            capacity,
                            discs);
                    }

                    if (CoverageProblem(discs, inventoryCount) is { } coverageError)
                    {
                        return new WarehouseScanReport(
                            WarehouseScanFailure.UiError,
                            coverageError,
                            inventoryCount,
                            capacity,
                            discs);
                    }

                    Log($"Warehouse scan reached the end of the list after {discs.Count} tile(s).");
                    return new WarehouseScanReport(WarehouseScanFailure.None, null, inventoryCount, capacity, discs);
                }

                // 3. Scroll two rows and verify how far the thumb moved on the scrollbar.
                var pageEndFrame = lastFrame;
                var scroll = await ScrollDownAsync(visibleRows, cancellationToken).ConfigureAwait(false);
                pageEndFrame.Dispose();

                if (scroll.Outcome.Ambiguous)
                {
                    scroll.Frame?.Dispose();
                    return new WarehouseScanReport(
                        WarehouseScanFailure.UiError,
                        $"List scroll was ambiguous after {discs.Count} tile(s) ({scroll.Outcome.Reason}); scan stopped without guessing.",
                        inventoryCount,
                        capacity,
                        discs);
                }

                if (scroll.Frame is null)
                {
                    return new WarehouseScanReport(
                        WarehouseScanFailure.UiError,
                        $"List scroll did not return a frame after {discs.Count} tile(s); scan stopped without guessing.",
                        inventoryCount,
                        capacity,
                        discs);
                }

                frame = scroll.Frame;

                if (scroll.Outcome.Moved)
                {
                    var nextFirstRow = firstRowIndex + scroll.Outcome.ShiftRows;
                    if (totalRows is { } scrollMaxRows)
                    {
                        var maximumFirstRow = Math.Max(0, scrollMaxRows - visibleRows);
                        if (nextFirstRow > maximumFirstRow)
                        {
                            frame.Dispose();
                            frame = null;
                            return new WarehouseScanReport(
                                WarehouseScanFailure.UiError,
                                $"Scrollbar reported {scroll.Outcome.ShiftRows} row(s) past the known end of the list ({nextFirstRow} > {maximumFirstRow}); scan stopped without guessing.",
                                inventoryCount,
                                capacity,
                                discs);
                        }
                    }

                    firstRowIndex = nextFirstRow;
                    bottomReached = scroll.Outcome.BottomReached;
                    _lastFirstRowIndex = firstRowIndex;
                    Log($"Warehouse page: scrolled {scroll.Outcome.ShiftRows} row(s), next row index {firstRowIndex}, {discs.Count} tile(s) read.");
                    continue;
                }

                // No movement: the list is at its bottom. The next loop reads the remaining rows,
                // including the bottom row, which is safe at the end of the list.
                bottomReached = true;
                Log($"Warehouse scan reached the end of the list after {discs.Count} tile(s); reading the last rows.");
            }
        }
        catch (OperationCanceledException)
        {
            return new WarehouseScanReport(WarehouseScanFailure.Cancelled, "Scan cancelled.", inventoryCount, capacity, discs);
        }
        finally
        {
            if (scannedCells > 0)
            {
                Log($"Warehouse scan timings: {scannedCells} cell(s), panel wait avg {totalPanelWaitMs / scannedCells}ms max {maxPanelWaitMs}ms (timeouts {panelTimeouts}), OCR avg {totalOcrMs / scannedCells}ms, total {scanWatch.ElapsedMilliseconds}ms.");
            }
        }
    }

    /// <summary>
    /// Filtered warehouse walk: the header count is the filtered count but completion never
    /// depends on it. Occupied tiles are detected in the visible grid and scanned in row-major
    /// order with the filtered position as index. A list without a scrollbar thumb is a one-page
    /// list; otherwise the scrollbar thumb drives scrolling until the filtered list ends, where
    /// partial rows are handled by the occupancy map. Empty filtered lists complete with 0 discs.
    /// </summary>
    private async Task<WarehouseScanReport> ScanFilteredAsync(
        CancellationToken cancellationToken,
        Func<ScannedDisc, bool>? shouldStop,
        Func<ScannedDisc, CancellationToken, Task<bool>>? onScanned)
    {
        var discs = new List<ScannedDisc>();
        var scanWatch = Stopwatch.StartNew();
        long totalPanelWaitMs = 0;
        long maxPanelWaitMs = 0;
        long totalOcrMs = 0;
        var panelTimeouts = 0;
        int? capacity = null;
        try
        {
            var (headerFrame, headerCount, cap, headerError) = ReadHeader();
            headerFrame?.Dispose();
            if (headerError is not null)
            {
                return WarehouseScanReport.Failed(WarehouseScanFailure.UiError, headerError);
            }

            capacity = cap;
            Log($"Filtered warehouse scan start: header OK, filtered list {headerCount?.ToString() ?? "unknown"}/{capacity?.ToString() ?? "?"}.");

            var columns = Math.Max(1, _profile.VisibleColumns);
            var visibleRows = Math.Max(1, _profile.VisibleRows);
            // The header count is the full filtered list size. It is stored here so a later early
            // stop never replaces the full-list metadata with the number of tiles scanned.
            _lastFirstRowIndex = -1;
            FinishFilteredState(headerCount, columns, visibleRows);

            var top = await PrepareFilteredTopAsync(cancellationToken).ConfigureAwait(false);
            if (top == FilteredTopResult.Failed)
            {
                return WarehouseScanReport.Failed(
                    WarehouseScanFailure.UiError,
                    "Could not confirm the top of the filtered Drive Disc Storage list; scan stopped without clicking a tile.");
            }

            _lastFirstRowIndex = 0;
            if (top == FilteredTopResult.OnePage)
            {
                using var pageFrame = Capture();
                var occupancy = ReadOccupancy(pageFrame, visibleRows, columns);
                var plan = FilteredWalkPlan.CellsToScan(occupancy, visibleRows, 0, 0, atTop: true, atBottom: true, 0);
                var frameForCells = Capture();
                foreach (var cell in plan.Cells)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var scanned = await ScanCellAsync(frameForCells, cell.Row, cell.Column, cell.FilteredIndex, cancellationToken)
                        .ConfigureAwait(false);
                    if (scanned.NewFrame is not null)
                    {
                        frameForCells.Dispose();
                        frameForCells = scanned.NewFrame;
                    }

                    discs.Add(scanned.Disc);
                    totalPanelWaitMs += scanned.Timing.PanelWaitMs;
                    maxPanelWaitMs = Math.Max(maxPanelWaitMs, scanned.Timing.PanelWaitMs);
                    totalOcrMs += scanned.Timing.OcrMs;
                    if (scanned.Timing.PanelTimedOut)
                    {
                        panelTimeouts++;
                    }

                    var acted = onScanned is not null
                        && await onScanned(scanned.Disc, cancellationToken).ConfigureAwait(false);
                    if (shouldStop is not null && shouldStop(scanned.Disc))
                    {
                        frameForCells.Dispose();
                        Log($"Filtered warehouse scan stopped early at filtered tile #{cell.FilteredIndex + 1}.");
                        return new WarehouseScanReport(WarehouseScanFailure.None, null, discs.Count, capacity, discs);
                    }

                    if (acted)
                    {
                        frameForCells.Dispose();
                        frameForCells = Capture();
                    }
                }

                frameForCells.Dispose();
                FinishFilteredState(headerCount ?? discs.Count, columns, visibleRows);
                if (!FilteredWalkPlan.CoversFilteredList(discs.Select(disc => disc.Index).ToList()))
                {
                    return WarehouseScanReport.Failed(
                        WarehouseScanFailure.UiError,
                        "Filtered scan read duplicate or out-of-range tile indices; scan stopped without reporting a complete result.",
                        discs.Count,
                        capacity,
                        discs);
                }

                Log($"Filtered warehouse scan complete: one-page list, {discs.Count} disc(s) read.");
                return new WarehouseScanReport(WarehouseScanFailure.None, null, discs.Count, capacity, discs);
            }

            var frame = Capture();
            var firstRowIndex = 0;
            var nextRowIndex = 0;
            var bottomReached = false;
            var nextFilteredIndex = 0;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var lastFrame = frame;
                frame = null;
                var occupancy = ReadOccupancy(lastFrame, visibleRows, columns);
                var atTop = firstRowIndex == 0;
                var atBottom = bottomReached;
                var rowsToScan = WarehouseWalkPlan.VisibleRowsToScan(
                    visibleRows, firstRowIndex, nextRowIndex, atTop, atBottom, totalRows: null);
                var plan = FilteredWalkPlan.CellsToScan(
                    occupancy, visibleRows, firstRowIndex, nextRowIndex, atTop, atBottom, nextFilteredIndex);
                foreach (var cell in plan.Cells)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var scanned = await ScanCellAsync(lastFrame, cell.Row, cell.Column, cell.FilteredIndex, cancellationToken)
                        .ConfigureAwait(false);
                    if (scanned.NewFrame is not null)
                    {
                        lastFrame.Dispose();
                        lastFrame = scanned.NewFrame;
                    }

                    discs.Add(scanned.Disc);
                    totalPanelWaitMs += scanned.Timing.PanelWaitMs;
                    maxPanelWaitMs = Math.Max(maxPanelWaitMs, scanned.Timing.PanelWaitMs);
                    totalOcrMs += scanned.Timing.OcrMs;
                    if (scanned.Timing.PanelTimedOut)
                    {
                        panelTimeouts++;
                    }

                    var acted = onScanned is not null
                        && await onScanned(scanned.Disc, cancellationToken).ConfigureAwait(false);
                    if (shouldStop is not null && shouldStop(scanned.Disc))
                    {
                        lastFrame.Dispose();
                        Log($"Filtered warehouse scan stopped early at filtered tile #{cell.FilteredIndex + 1}.");
                        return new WarehouseScanReport(WarehouseScanFailure.None, null, discs.Count, capacity, discs);
                    }

                    if (acted)
                    {
                        lastFrame.Dispose();
                        lastFrame = Capture();
                    }
                }

                nextFilteredIndex = plan.NextFilteredIndex;
                foreach (var visibleRow in rowsToScan)
                {
                    nextRowIndex = Math.Max(nextRowIndex, firstRowIndex + visibleRow + 1);
                }

                if (bottomReached)
                {
                    lastFrame.Dispose();
                    if (!FilteredWalkPlan.CoversFilteredList(discs.Select(disc => disc.Index).ToList()))
                    {
                        return WarehouseScanReport.Failed(
                            WarehouseScanFailure.UiError,
                            "Filtered scan read duplicate or out-of-range tile indices; scan stopped without reporting a complete result.",
                            discs.Count,
                            capacity,
                            discs);
                    }

                    FinishFilteredState(headerCount ?? discs.Count, columns, visibleRows);
                    Log($"Filtered warehouse scan reached the end of the list after {discs.Count} tile(s).");
                    return new WarehouseScanReport(WarehouseScanFailure.None, null, discs.Count, capacity, discs);
                }

                var scroll = await ScrollDownAsync(visibleRows, cancellationToken).ConfigureAwait(false);
                lastFrame.Dispose();
                if (scroll.Outcome.Ambiguous)
                {
                    scroll.Frame?.Dispose();
                    return WarehouseScanReport.Failed(
                        WarehouseScanFailure.UiError,
                        $"Filtered list scroll was ambiguous after {discs.Count} tile(s) ({scroll.Outcome.Reason}); scan stopped without guessing.",
                        discs.Count,
                        capacity,
                        discs);
                }

                if (scroll.Frame is null)
                {
                    return WarehouseScanReport.Failed(
                        WarehouseScanFailure.UiError,
                        $"Filtered list scroll did not return a frame after {discs.Count} tile(s); scan stopped without guessing.",
                        discs.Count,
                        capacity,
                        discs);
                }

                frame = scroll.Frame;
                if (scroll.Outcome.Moved)
                {
                    firstRowIndex += scroll.Outcome.ShiftRows;
                    bottomReached = scroll.Outcome.BottomReached;
                    _lastFirstRowIndex = firstRowIndex;
                    Log($"Filtered warehouse page: scrolled {scroll.Outcome.ShiftRows} row(s), next row index {firstRowIndex}, {discs.Count} tile(s) read.");
                    continue;
                }

                bottomReached = true;
                Log($"Filtered warehouse scan reached the end of the list after {discs.Count} tile(s); reading the last rows.");
            }
        }
        catch (OperationCanceledException)
        {
            return WarehouseScanReport.Failed(WarehouseScanFailure.Cancelled, "Scan cancelled.", null, capacity, discs);
        }
        finally
        {
            _ = scanWatch;
            _ = totalPanelWaitMs;
            _ = maxPanelWaitMs;
            _ = totalOcrMs;
            _ = panelTimeouts;
        }
    }

    private async Task<FilteredTopResult> PrepareFilteredTopAsync(CancellationToken cancellationToken)
    {
        if (!_profile.Points.TryGetValue("scrollBarTop", out var topPoint) || topPoint.Length < 2)
        {
            Log("Filtered warehouse scan: profile is missing scrollBarTop; stopping before clicking a tile.");
            return FilteredTopResult.Failed;
        }

        var initial = await ReadSettledThumbAsync(cancellationToken, keepFrame: false).ConfigureAwait(false);
        if (initial.Thumb is null)
        {
            if (initial.Error is not null && initial.Error.Contains("not detected", StringComparison.OrdinalIgnoreCase))
            {
                Log("Filtered warehouse list has no scrollbar thumb; treating it as a one-page list.");
                return FilteredTopResult.OnePage;
            }

            Log($"Filtered warehouse scan: scrollbar is not readable ({initial.Error}); stopping before clicking a tile.");
            return FilteredTopResult.Failed;
        }

        var scaleY = _window.ClientScreenRect.Height / (double)_profile.StandardScreen[1];
        var trackTopY = topPoint[1] * scaleY;
        var previous = initial.Thumb.Value;
        var requiredNotches = Math.Max(_profile.ResetToTopWheelTicks, 16);
        var maximumBatches = Math.Max(TopStableBatches, (int)Math.Ceiling(requiredNotches / (double)TopBatchWheelTicks));
        var stableBatches = 0;
        for (var batch = 0; batch < maximumBatches; batch++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await ScrollListPointAsync(120, cancellationToken).ConfigureAwait(false);
            await Task.Delay(Math.Max(1, _profile.ResetToTopWheelDelayMs), cancellationToken).ConfigureAwait(false);
            for (var tick = 1; tick < TopBatchWheelTicks; tick++)
            {
                _window.MouseWheel(120);
                await Task.Delay(Math.Max(1, _profile.ResetToTopWheelDelayMs), cancellationToken).ConfigureAwait(false);
            }

            var reading = await ReadSettledThumbAsync(cancellationToken, keepFrame: false).ConfigureAwait(false);
            if (reading.Thumb is null)
            {
                if (reading.Error is not null && reading.Error.Contains("not detected", StringComparison.OrdinalIgnoreCase))
                {
                    Log("Filtered warehouse list lost its scrollbar thumb while scrolling up; treating it as a one-page list.");
                    return FilteredTopResult.OnePage;
                }

                Log($"Filtered warehouse scan: scrollbar is not readable while scrolling to top ({reading.Error}); stopping before clicking a tile.");
                return FilteredTopResult.Failed;
            }

            var current = reading.Thumb.Value;
            var atTop = WarehouseScrollMotion.IsAtTop(current, trackTopY, TopTrackTolerancePixels * scaleY);
            var movedUp = previous.Center - current.Center;
            if (atTop && Math.Abs(movedUp) <= TopStablePixels * scaleY)
            {
                stableBatches++;
                if (stableBatches >= TopStableBatches)
                {
                    Log($"Filtered warehouse scan: list top confirmed (scrollbar thumb {current.Top:F1}-{current.Bottom:F1}).");
                    return FilteredTopResult.Ok;
                }
            }
            else
            {
                stableBatches = 0;
            }

            previous = current;
        }

        Log($"Filtered warehouse scan: list top not confirmed (scrollbar thumb {previous.Top:F1}-{previous.Bottom:F1}); stopping before clicking a tile.");
        return FilteredTopResult.Failed;
    }

    private bool[][] ReadOccupancy(Bitmap frame, int visibleRows, int columns)
    {
        var occupancy = new bool[visibleRows][];
        for (var row = 0; row < visibleRows; row++)
        {
            occupancy[row] = new bool[columns];
            for (var column = 0; column < columns; column++)
            {
                occupancy[row][column] = FilterProbe.IsCellOccupied(frame, _profile, row, column);
            }
        }

        return occupancy;
    }

    private void FinishFilteredState(int? totalCount, int columns, int visibleRows)
    {
        _lastColumns = columns;
        _lastVisibleRows = visibleRows;
        if (totalCount is { } count)
        {
            _lastInventoryCount = count;
            _lastTotalRows = WarehouseWalkPlan.TotalRows(count, columns);
        }
    }

    private static string? CoverageProblem(IReadOnlyList<ScannedDisc> discs, int? inventoryCount)
    {
        var indices = discs.Select(disc => disc.Index).ToList();
        if (WarehouseWalkPlan.CoversInventory(indices, inventoryCount))
        {
            return null;
        }

        return inventoryCount is { } count && discs.Count != count
            ? $"Scan read {discs.Count} tile(s) but the inventory count is {count}; scan stopped without reporting a complete result."
            : "Scan read duplicate or out-of-range tile indices; scan stopped without reporting a complete result.";
    }

    private (Bitmap? Frame, int? Count, int? Capacity, string? Error) ReadHeader()
    {
        var frame = Capture();
        try
        {
            var texts = Recognize(frame, ["warehouseTitle", "inventoryCount"], out var scores);
            var title = texts.GetValueOrDefault("warehouseTitle", string.Empty);
            var countText = texts.GetValueOrDefault("inventoryCount", string.Empty);
            var policy = _profile.VisualProbes.WarehousePreflight;
            var probe = WarehousePreflightEvaluator.EvaluateHeader(
                title,
                scores.GetValueOrDefault("warehouseTitle", 0f),
                countText,
                policy);
            if (!probe.HeaderDetected)
            {
                frame.Dispose();
                return (null, null, null,
                    $"Drive Disc Storage screen not detected (header '{title}' '{countText}' did not match '{policy.WarehouseTitle}'). Open Drive Disc storage and try again; no input was sent.");
            }

            return (frame, probe.InventoryCount, probe.InventoryCapacity, null);
        }
        catch
        {
            frame.Dispose();
            throw;
        }
    }

    private async Task<bool> ScrollToTopAsync(int? totalRows, int visibleRows, CancellationToken cancellationToken)
    {
        if (!_profile.Points.TryGetValue("scrollBarTop", out var topPoint) || topPoint.Length < 2)
        {
            Log("Warehouse scan: profile is missing scrollBarTop; stopping before clicking a tile.");
            return false;
        }

        var initial = await ReadSettledThumbAsync(cancellationToken, keepFrame: false).ConfigureAwait(false);
        if (initial.Thumb is null)
        {
            Log($"Warehouse scan: list scrollbar is not readable ({initial.Error}); stopping before clicking a tile.");
            return false;
        }

        var scaleY = _window.ClientScreenRect.Height / (double)_profile.StandardScreen[1];
        var trackTopY = topPoint[1] * scaleY;
        var previous = initial.Thumb.Value;
        var maxScrollRows = totalRows is { } rows
            ? Math.Max(0, rows - Math.Max(1, visibleRows))
            : Math.Max(_profile.ResetToTopWheelTicks, 120);
        var requiredNotches = Math.Max(_profile.ResetToTopWheelTicks, maxScrollRows + 16);
        var maximumBatches = Math.Max(
            TopStableBatches,
            (int)Math.Ceiling(requiredNotches / (double)TopBatchWheelTicks));
        var stableBatches = 0;
        for (var batch = 0; batch < maximumBatches; batch++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await ScrollListPointAsync(120, cancellationToken).ConfigureAwait(false);
            await Task.Delay(Math.Max(1, _profile.ResetToTopWheelDelayMs), cancellationToken).ConfigureAwait(false);
            for (var tick = 1; tick < TopBatchWheelTicks; tick++)
            {
                _window.MouseWheel(120);
                await Task.Delay(Math.Max(1, _profile.ResetToTopWheelDelayMs), cancellationToken).ConfigureAwait(false);
            }

            var reading = await ReadSettledThumbAsync(cancellationToken, keepFrame: false).ConfigureAwait(false);
            if (reading.Thumb is null)
            {
                Log($"Warehouse scan: list scrollbar is not readable while scrolling to top ({reading.Error}); stopping before clicking a tile.");
                return false;
            }

            var current = reading.Thumb.Value;
            var atTop = WarehouseScrollMotion.IsAtTop(current, trackTopY, TopTrackTolerancePixels * scaleY);
            var movedUp = previous.Center - current.Center;
            if (atTop && Math.Abs(movedUp) <= TopStablePixels * scaleY)
            {
                stableBatches++;
                if (stableBatches >= TopStableBatches)
                {
                    Log($"Warehouse scan: list top confirmed (scrollbar thumb {current.Top:F1}-{current.Bottom:F1}).");
                    return true;
                }
            }
            else
            {
                stableBatches = 0;
            }

            previous = current;
        }

        Log($"Warehouse scan: list top not confirmed (scrollbar thumb {previous.Top:F1}-{previous.Bottom:F1}); stopping before clicking a tile.");
        return false;
    }

    private async Task<(WalkScrollOutcome Outcome, Bitmap? Frame)> ScrollDownAsync(
        int visibleRows,
        CancellationToken cancellationToken)
    {
        var beforeReading = await ReadSettledThumbAsync(cancellationToken, keepFrame: false).ConfigureAwait(false);
        if (beforeReading.Thumb is null)
        {
            var reason = $"scrollbar thumb not readable before scroll ({beforeReading.Error})";
            return (new WalkScrollOutcome(WalkScrollKind.Ambiguous, 0, false, reason), null);
        }

        var before = beforeReading.Thumb.Value;

        // Fast path: one wheel event carrying a two-notch delta (e.g. -240). The game may apply
        // both notches (2 rows), clamp a multi-notch event to one row, or ignore it at the list
        // end. The thumb shift after the event decides which happened; a one-row result sends a
        // single fallback notch, and anything unclear stops the scan.
        var first = await ScrollDownNotchesAsync(
            WarehouseWalkPlan.TargetScrollRows,
            before,
            visibleRows,
            cancellationToken).ConfigureAwait(false);
        LogScrollDecision("two-notch wheel", first.Decision, before, first.Thumb);
        var latest = first;
        RowShiftDecision? secondDecision = null;
        if (first.Error is null && WarehouseWalkPlan.NeedsSecondNotch(first.Decision))
        {
            var next = await ScrollDownNotchesAsync(1, first.Thumb, visibleRows, cancellationToken).ConfigureAwait(false);
            LogScrollDecision("fallback notch", next.Decision, first.Thumb, next.Thumb);
            first.Frame?.Dispose();
            secondDecision = next.Decision;
            latest = next;
        }

        var outcome = first.Error is not null
            ? new WalkScrollOutcome(WalkScrollKind.Ambiguous, 0, false, first.Error)
            : WarehouseWalkPlan.ResolveScroll(first.Decision, secondDecision);
        if (outcome.Ambiguous)
        {
            latest.Frame?.Dispose();
            return (outcome, null);
        }

        return (outcome, latest.Frame);
    }

    private async Task<(RowShiftDecision Decision, WarehouseScrollbarThumb Thumb, Bitmap? Frame, string? Error)> ScrollDownNotchesAsync(
        int notches,
        WarehouseScrollbarThumb before,
        int visibleRows,
        CancellationToken cancellationToken)
    {
        await ScrollListPointAsync(_profile.ScrollWheelDelta * Math.Max(1, notches), cancellationToken).ConfigureAwait(false);
        await Task.Delay(Math.Max(0, _profile.WheelDelayMs), cancellationToken).ConfigureAwait(false);
        var reading = await ReadSettledThumbAsync(cancellationToken, keepFrame: true).ConfigureAwait(false);
        if (reading.Thumb is null)
        {
            var reason = reading.Error ?? "scrollbar thumb not readable after scroll";
            return (new RowShiftDecision(RowShiftKind.Ambiguous, 0, 0, 0, reason), default, null, reason);
        }

        var decision = WarehouseScrollMotion.DecideShift(before, reading.Thumb.Value, visibleRows);
        return (decision, reading.Thumb.Value, reading.Frame, null);
    }

    private async Task<(WarehouseScrollbarThumb? Thumb, Bitmap? Frame, string? Error)> ReadSettledThumbAsync(
        CancellationToken cancellationToken,
        bool keepFrame)
    {
        WarehouseScrollbarThumb? previous = null;
        for (var poll = 0; poll < ScrollSettleMaxPolls; poll++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (poll > 0)
            {
                await Task.Delay(ScrollSettlePollMs, cancellationToken).ConfigureAwait(false);
            }

            var frame = Capture();
            if (!WarehouseScrollbarProbe.TryRead(frame, _profile, out var thumb, out var error))
            {
                frame.Dispose();
                return (null, null, error);
            }

            if (previous is { } prior && Math.Abs(thumb.Center - prior.Center) <= ScrollSettleTolerancePixels)
            {
                if (keepFrame)
                {
                    return (thumb, frame, null);
                }

                frame.Dispose();
                return (thumb, null, null);
            }

            previous = thumb;
            frame.Dispose();
        }

        return (null, null, "scrollbar thumb did not settle");
    }

    private void LogScrollDecision(
        string step,
        RowShiftDecision decision,
        WarehouseScrollbarThumb before,
        WarehouseScrollbarThumb after)
    {
        Log($"Warehouse scroll {step}: {decision.Kind} ({decision.Reason}); thumb center {before.Center:F1} -> {after.Center:F1}.");
    }

    private async Task<(ScannedDisc Disc, Bitmap? NewFrame, CellTiming Timing)> ScanCellAsync(
        Bitmap previousFrame,
        int row,
        int column,
        int index,
        CancellationToken cancellationToken)
    {
        var baseline = PanelProbeSignature(previousFrame);
        ClickCell(row, column);
        await Task.Delay(Math.Max(0, _profile.PanelChangedMinimumAcceptMs), cancellationToken).ConfigureAwait(false);

        var waited = await WaitForPanelAsync(baseline, cancellationToken).ConfigureAwait(false);
        var (disc, ocrMs) = await ReadCellFrameAsync(waited.Frame, index, row, column).ConfigureAwait(false);
        var timing = new CellTiming(waited.ElapsedMs, waited.Polls, waited.TimedOut, ocrMs);
        return (disc, waited.Frame, timing);
    }

    private async Task<(ScannedDisc Disc, long OcrMs)> ReadCellFrameAsync(Bitmap frame, int index, int row, int column)
    {
        var ocrWatch = Stopwatch.StartNew();
        var texts = Recognize(frame, DetailRoiKeys, out _);
        var panel = DiscPanelText.ParsePanel(key => texts.GetValueOrDefault(key));
        var state = DiscStateProbe.Read(frame, _profile);
        var interpretation = DiscPanelInterpreter.Interpret(_catalogs, panel, state.Rarity);

        var problems = new List<string>(interpretation.Problems);
        if (state.Locked is null)
        {
            problems.Add("lock state not readable");
        }

        if (state.Discarded is null)
        {
            problems.Add("discard state not readable");
        }

        ObservedDisc? observation = null;
        if (interpretation.Disc is { } disc && state.Locked is { } locked && state.Discarded is { } discarded)
        {
            observation = disc with { Locked = locked, Discarded = discarded };
        }

        var rawPanel = string.Join(" | ", DetailRoiKeys.Select(key => $"{key}={texts.GetValueOrDefault(key, string.Empty)}"));
        var result = new ScannedDisc(
            index,
            row,
            column,
            observation,
            interpretation.Rarity,
            state.Locked,
            state.Discarded,
            problems,
            panel.Title.Raw,
            rawPanel);
        return (result, ocrWatch.ElapsedMilliseconds);
    }

    /// <summary>
    /// Resolves the row/column geometry of a list index using the list state stored by the last
    /// scan (full inventory for an unfiltered walk, the header filtered count for a filtered walk).
    /// Fails when no complete list metadata is known or the index is outside the list.
    /// </summary>
    private bool TryResolveTarget(int index, out int targetRow, out int column, out int desiredFirstRow, out int visibleRow)
    {
        targetRow = 0;
        column = 0;
        desiredFirstRow = 0;
        visibleRow = 0;
        if (_lastInventoryCount is not { } inventory || _lastTotalRows is not { } totalRows)
        {
            return false;
        }

        var columns = Math.Max(1, _lastColumns);
        var visibleRows = Math.Max(1, _lastVisibleRows);
        if (index < 0 || index >= inventory)
        {
            return false;
        }

        targetRow = index / columns;
        column = index % columns;
        var maxFirstRow = Math.Max(0, totalRows - visibleRows);
        desiredFirstRow = targetRow == 0 ? 0 : targetRow >= totalRows - 1 ? maxFirstRow : Math.Min(targetRow - 1, maxFirstRow);
        visibleRow = targetRow - desiredFirstRow;
        return visibleRow >= 0 && visibleRow < visibleRows;
    }

    public async Task<ScannedDisc?> SelectTileByIndexAsync(int index, CancellationToken cancellationToken)
    {
        if (!TryResolveTarget(index, out _, out var column, out var desiredFirstRow, out var visibleRow))
        {
            Log($"Warehouse action: tile #{index + 1} cannot be positioned with the known list state; refusing to re-select a tile.");
            return null;
        }

        if (!await ScrollToFirstRowAsync(desiredFirstRow, _lastTotalRows!.Value, Math.Max(1, _lastVisibleRows), cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        var before = Capture();
        var baseline = PanelProbeSignature(before);
        before.Dispose();
        ClickCell(visibleRow, column);
        var frame = await WaitForPanelAfterClickAsync(baseline, cancellationToken).ConfigureAwait(false);
        try
        {
            var (disc, _) = await ReadCellFrameAsync(frame, index, visibleRow, column).ConfigureAwait(false);
            return disc;
        }
        finally
        {
            frame.Dispose();
        }
    }

    public async Task<ScannedDisc?> PressKeyAsync(char key, int index, CancellationToken cancellationToken)
    {
        if (!TryResolveTarget(index, out var targetRow, out var column, out var desiredFirstRow, out _))
        {
            Log($"Warehouse action: tile #{index + 1} cannot be positioned before pressing {key}; no key was sent.");
            return null;
        }

        try
        {
            // The key acts on the selected tile. During the on-the-go scan the target row is
            // already in the current view (the scan just clicked it), so the list is left
            // untouched. Only a target outside the view is scrolled into view first.
            var visibleRows = Math.Max(1, _lastVisibleRows);
            var firstRow = _lastFirstRowIndex >= 0 ? _lastFirstRowIndex : desiredFirstRow;
            var row = targetRow - firstRow;
            if (row < 0 || row >= visibleRows)
            {
                if (!await ScrollToFirstRowAsync(desiredFirstRow, _lastTotalRows!.Value, visibleRows, cancellationToken).ConfigureAwait(false))
                {
                    Log($"Warehouse action: could not bring tile #{index + 1} into view before pressing {key}; no key was sent.");
                    return null;
                }

                firstRow = _lastFirstRowIndex >= 0 ? _lastFirstRowIndex : desiredFirstRow;
                row = targetRow - firstRow;
            }

            if (row < 0 || row >= visibleRows)
            {
                Log($"Warehouse action: tile #{index + 1} is not in view before pressing {key}; no key was sent.");
                return null;
            }

            _window.PressKey(key);
            await Task.Delay(Math.Max(0, _profile.PostKeyPressDelayMs), cancellationToken).ConfigureAwait(false);
            var frame = Capture();
            try
            {
                var (disc, _) = await ReadCellFrameAsync(frame, index, row, column).ConfigureAwait(false);
                return disc;
            }
            finally
            {
                frame.Dispose();
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log($"Warehouse action: could not press {key} on tile #{index + 1}: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Presses a key on the tile that is selected right now (the disc the scan just clicked) and
    /// re-reads the detail panel. No list metadata is needed, so it also works when the filtered
    /// header count is unreadable.
    /// </summary>
    public async Task<ScannedDisc?> PressKeyOnSelectionAsync(char key, int index, CancellationToken cancellationToken)
    {
        var columns = Math.Max(1, _lastColumns);
        var targetRow = index / columns;
        var visibleRow = _lastFirstRowIndex >= 0 ? Math.Max(0, targetRow - _lastFirstRowIndex) : targetRow;
        try
        {
            _window.PressKey(key);
            await Task.Delay(Math.Max(0, _profile.PostKeyPressDelayMs), cancellationToken).ConfigureAwait(false);
            var frame = Capture();
            try
            {
                var (disc, _) = await ReadCellFrameAsync(frame, index, visibleRow, index % columns).ConfigureAwait(false);
                return disc;
            }
            finally
            {
                frame.Dispose();
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log($"Warehouse action: could not press {key} on selected tile #{index + 1}: {ex.Message}");
            return null;
        }
    }

    private async Task<bool> ScrollToFirstRowAsync(int desiredFirstRow, int totalRows, int visibleRows, CancellationToken cancellationToken)
    {
        var maxFirstRow = Math.Max(0, totalRows - visibleRows);
        desiredFirstRow = Math.Clamp(desiredFirstRow, 0, maxFirstRow);
        for (var guard = 0; guard < 2000; guard++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var reading = await ReadSettledThumbAsync(cancellationToken, keepFrame: false).ConfigureAwait(false);
            if (reading.Thumb is null)
            {
                if (desiredFirstRow == 0
                    && reading.Error is not null
                    && reading.Error.Contains("not detected", StringComparison.OrdinalIgnoreCase))
                {
                    // No scrollbar thumb: the (filtered) list fits its viewport, so row 0 is visible.
                    _lastFirstRowIndex = 0;
                    return true;
                }

                Log($"Warehouse action: scrollbar not readable while positioning ({reading.Error}); aborting.");
                return false;
            }

            // Use the row position tracked by the scan and by earlier positioning steps. The
            // scrollbar estimate is only a fallback when no position is known.
            int current;
            if (_lastFirstRowIndex >= 0)
            {
                current = Math.Clamp(_lastFirstRowIndex, 0, maxFirstRow);
            }
            else
            {
                using var frame = Capture();
                current = EstimateFirstRow(frame, reading.Thumb.Value, totalRows, visibleRows);
            }

            if (current == desiredFirstRow)
            {
                _lastFirstRowIndex = current;
                return true;
            }

            if (current < desiredFirstRow)
            {
                var notches = Math.Min(2, desiredFirstRow - current);
                var scroll = await ScrollDownNotchesAsync(notches, reading.Thumb.Value, visibleRows, cancellationToken).ConfigureAwait(false);
                scroll.Frame?.Dispose();
                if (scroll.Decision.Kind == RowShiftKind.Ambiguous)
                {
                    Log($"Warehouse action: ambiguous down scroll while positioning ({scroll.Decision.Reason}); aborting.");
                    return false;
                }

                if (scroll.Decision.Kind == RowShiftKind.NoMove)
                {
                    Log($"Warehouse action: list did not move down toward row {desiredFirstRow} (at row {current}); aborting.");
                    return false;
                }

                _lastFirstRowIndex = Math.Clamp(current + (scroll.Decision.AcceptedRows ?? 0), 0, maxFirstRow);
                continue;
            }

            var upNotches = Math.Min(2, current - desiredFirstRow);
            var up = await ScrollUpNotchesAsync(upNotches, reading.Thumb.Value, visibleRows, cancellationToken).ConfigureAwait(false);
            up.Frame?.Dispose();
            if (up.Decision.Kind == RowShiftKind.Ambiguous)
            {
                Log($"Warehouse action: ambiguous up scroll while positioning ({up.Decision.Reason}); aborting.");
                return false;
            }

            if (up.Decision.Kind == RowShiftKind.NoMove)
            {
                Log($"Warehouse action: list did not move up toward row {desiredFirstRow} (at row {current}); aborting.");
                return false;
            }

            _lastFirstRowIndex = Math.Clamp(current - (up.Decision.AcceptedRows ?? 0), 0, maxFirstRow);
        }

        Log("Warehouse action: gave up positioning the list; aborting.");
        return false;
    }

    private async Task<(RowShiftDecision Decision, WarehouseScrollbarThumb Thumb, Bitmap? Frame, string? Error)> ScrollUpNotchesAsync(
        int notches,
        WarehouseScrollbarThumb before,
        int visibleRows,
        CancellationToken cancellationToken)
    {
        await ScrollListPointAsync(-_profile.ScrollWheelDelta * Math.Max(1, notches), cancellationToken).ConfigureAwait(false);
        await Task.Delay(Math.Max(0, _profile.WheelDelayMs), cancellationToken).ConfigureAwait(false);
        var reading = await ReadSettledThumbAsync(cancellationToken, keepFrame: true).ConfigureAwait(false);
        if (reading.Thumb is null)
        {
            var reason = reading.Error ?? "scrollbar thumb not readable after scroll";
            return (new RowShiftDecision(RowShiftKind.Ambiguous, 0, 0, 0, reason), default, null, reason);
        }

        var decision = WarehouseScrollMotion.DecideShiftUp(before, reading.Thumb.Value, visibleRows);
        return (decision, reading.Thumb.Value, reading.Frame, null);
    }

    private int EstimateFirstRow(Bitmap frame, WarehouseScrollbarThumb thumb, int totalRows, int visibleRows)
    {
        if (!TryGetTrackPixels(frame, out var trackTop, out var trackBottom))
        {
            return 0;
        }

        var travel = trackBottom - trackTop;
        if (travel <= 0 || totalRows <= 0)
        {
            return 0;
        }

        if (thumb.Top <= trackTop + 2)
        {
            return 0;
        }

        if (thumb.Bottom >= trackBottom - 2)
        {
            return Math.Max(0, totalRows - Math.Max(1, visibleRows));
        }

        var perRow = travel / totalRows;
        var estimate = (thumb.Top - trackTop) / perRow;
        return Math.Clamp((int)Math.Round(estimate), 0, Math.Max(0, totalRows - Math.Max(1, visibleRows)));
    }

    private bool TryGetTrackPixels(Bitmap frame, out double top, out double bottom)
    {
        top = 0;
        bottom = 0;
        if (!(_profile.Points.TryGetValue("scrollBarTop", out var topPoint)
              && _profile.Points.TryGetValue("scrollBarBottom", out var bottomPoint))
            || topPoint.Length < 2
            || bottomPoint.Length < 2
            || _profile.StandardScreen.Length < 2)
        {
            return false;
        }

        var scaleY = frame.Height / (double)_profile.StandardScreen[1];
        var low = Math.Min(topPoint[1], bottomPoint[1]) * scaleY;
        var high = Math.Max(topPoint[1], bottomPoint[1]) * scaleY;
        top = low;
        bottom = high;
        return true;
    }

    private async Task<Bitmap> WaitForPanelAfterClickAsync(WarehousePanelSignature baseline, CancellationToken cancellationToken)
    {
        var graceMs = 50;
        var watch = Stopwatch.StartNew();
        var previous = baseline;
        var changed = false;
        while (watch.ElapsedMilliseconds < Math.Max(200, _profile.LoadTimeoutMs))
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Delay(Math.Max(1, _profile.LoadPollMs), cancellationToken).ConfigureAwait(false);
            var frame = Capture();
            var signature = PanelProbeSignature(frame);
            if (WarehousePanelChangeProbe.Compare(baseline, signature).Changed)
            {
                changed = true;
            }

            var stable = !WarehousePanelChangeProbe.Compare(previous, signature).Changed;
            previous = signature;
            if (stable && (changed || watch.ElapsedMilliseconds >= graceMs))
            {
                if (_profile.PanelSettleDelayMs > 0)
                {
                    frame.Dispose();
                    await Task.Delay(_profile.PanelSettleDelayMs, cancellationToken).ConfigureAwait(false);
                    return Capture();
                }

                return frame;
            }

            frame.Dispose();
        }

        return Capture();
    }

    private async Task<(Bitmap Frame, long ElapsedMs, int Polls, bool TimedOut)> WaitForPanelAsync(
        WarehousePanelSignature baseline,
        CancellationToken cancellationToken,
        int? timeoutMs = null)
    {
        var watch = Stopwatch.StartNew();
        var timeout = Math.Max(200, timeoutMs ?? _profile.LoadTimeoutMs);
        var poll = Math.Max(1, _profile.LoadPollMs);
        var previous = baseline;
        var changed = false;
        var polls = 0;
        Bitmap? last = null;
        while (watch.ElapsedMilliseconds < timeout)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Delay(poll, cancellationToken).ConfigureAwait(false);
            var frame = Capture();
            polls++;
            var signature = PanelProbeSignature(frame);
            if (WarehousePanelChangeProbe.Compare(baseline, signature).Changed)
            {
                changed = true;
            }

            if (changed)
            {
                var stable = !WarehousePanelChangeProbe.Compare(previous, signature).Changed;
                previous = signature;
                if (stable)
                {
                    if (_profile.PanelSettleDelayMs > 0)
                    {
                        frame.Dispose();
                        await Task.Delay(_profile.PanelSettleDelayMs, cancellationToken).ConfigureAwait(false);
                        last?.Dispose();
                        return (Capture(), watch.ElapsedMilliseconds, polls, false);
                    }

                    last?.Dispose();
                    return (frame, watch.ElapsedMilliseconds, polls, false);
                }
            }
            else
            {
                previous = signature;
            }

            last?.Dispose();
            last = frame;
        }

        // Timeout: settle delay and use the last captured frame (the OCR parse will flag it if unreadable).
        if (_profile.PanelSettleDelayMs > 0)
        {
            await Task.Delay(_profile.PanelSettleDelayMs, cancellationToken).ConfigureAwait(false);
            last?.Dispose();
            return (Capture(), watch.ElapsedMilliseconds, polls, true);
        }

        return (last ?? Capture(), watch.ElapsedMilliseconds, polls, true);
    }

    private WarehousePanelSignature PanelProbeSignature(Bitmap frame)
    {
        var rect = ScaleRectangle(ProfileRectangle("panelChangeProbeRect"), frame.Size);
        var scale = frame.Width / (double)_profile.StandardScreen[0];
        var stride = Math.Max(1, (int)Math.Round(WarehousePanelChangeProbe.DefaultStridePixels * scale));
        return WarehousePanelChangeProbe.Capture(frame, rect, stride);
    }

    private Dictionary<string, string> Recognize(Bitmap frame, IReadOnlyList<string> keys, out Dictionary<string, float> scores)
    {
        var readings = CaptureInspector.RecognizeProfileRois(frame, _profile, _recognizer, keys);
        var texts = new Dictionary<string, string>(StringComparer.Ordinal);
        scores = new Dictionary<string, float>(StringComparer.Ordinal);
        foreach (var reading in readings)
        {
            texts[reading.Key] = reading.Text;
            scores[reading.Key] = reading.Score;
        }

        return texts;
    }

    private Bitmap Capture()
    {
        return _window.Capture(_window.ClientScreenRect);
    }

    private void ClickCell(int row, int column)
    {
        var offset = _profile.Points["driveDiscOffset"];
        var step = _profile.Points["driveDiscStep"];
        var center = _profile.Points.GetValueOrDefault("selectionTileCenterOffset", [-49, -53]);
        var x = offset[0] + step[0] + center[0] + (column * step[0]);
        var y = offset[1] + step[1] + center[1] + (row * step[1]);
        var clientX = (int)Math.Round(x * _window.ClientScreenRect.Width / (double)_profile.StandardScreen[0]);
        var clientY = (int)Math.Round(y * _window.ClientScreenRect.Height / (double)_profile.StandardScreen[1]);
        var screen = new Point(_window.ClientScreenRect.X + clientX, _window.ClientScreenRect.Y + clientY);
        _window.LeftClick(screen, Math.Max(0, _profile.ClickDelayMs));
    }

    private Point WheelClientPoint()
    {
        var point = _profile.Points.GetValueOrDefault("listWheelArea", [690, 520]);
        var clientX = (int)Math.Round(point[0] * _window.ClientScreenRect.Width / (double)_profile.StandardScreen[0]);
        var clientY = (int)Math.Round(point[1] * _window.ClientScreenRect.Height / (double)_profile.StandardScreen[1]);
        return new Point(_window.ClientScreenRect.X + clientX, _window.ClientScreenRect.Y + clientY);
    }

    private async Task ScrollListPointAsync(int delta, CancellationToken cancellationToken)
    {
        _window.MoveCursor(WheelClientPoint());
        _window.MouseWheel(delta);
        await Task.Delay(Math.Max(0, _profile.MinScrollTickDelayMs), cancellationToken).ConfigureAwait(false);
    }

    private Rectangle ProfileRectangle(string key)
    {
        var raw = _profile.Rectangles[key];
        return Rectangle.FromLTRB(raw[0], raw[1], raw[2], raw[3]);
    }

    private Rectangle ScaleRectangle(Rectangle profileRect, Size frameSize)
    {
        var sx = frameSize.Width / (double)_profile.StandardScreen[0];
        var sy = frameSize.Height / (double)_profile.StandardScreen[1];
        var left = Math.Clamp((int)Math.Floor(profileRect.Left * sx), 0, Math.Max(0, frameSize.Width - 1));
        var top = Math.Clamp((int)Math.Floor(profileRect.Top * sy), 0, Math.Max(0, frameSize.Height - 1));
        var right = Math.Clamp((int)Math.Ceiling(profileRect.Right * sx), left + 1, frameSize.Width);
        var bottom = Math.Clamp((int)Math.Ceiling(profileRect.Bottom * sy), top + 1, frameSize.Height);
        return Rectangle.FromLTRB(left, top, right, bottom);
    }

    private void Log(string message)
    {
        try
        {
            _log?.Invoke(message);
        }
        catch
        {
        }
    }
}
