using System.Drawing;
using ZZZManager.Core;
using ZZZManager.Ocr;

namespace ZZZManager.Scanning;

/// <summary>
/// The shared in-game Drive Disc filter controller. It is the only code that clicks filter
/// controls. Warehouse order is enforced: open drawer → reset → select partitions → open Filter
/// Sets → reset dialog → select sets → confirm → close drawer. Agent equipment applies only the
/// set portion. Every failure or cancellation attempts a reset so the game is left unfiltered;
/// <see cref="FilterApplyResult.EmptyFilterVerified"/> tells the caller whether the empty state
/// was confirmed before the partially filtered list could be scanned.
/// </summary>
public sealed class DriveDiscFilterController : IDriveDiscFilterController
{
    private const int DialogTimeoutMs = 2000;
    private const int DrawerTimeoutMs = 2000;
    private const int PollMs = 25;
    private const int PostClickSettleMs = 600;
    private const int TileClickSettleMs = 700;
    private const int PostScrollSettleMs = 180;
    private const int DialogScrollPollMs = 50;
    private const int DialogScrollTimeoutMs = 700;
    private const int MaxDialogScrollSteps = 80;

    private sealed record VisibleTile(int Row, int Column, int[] TopLeft, string? SetKey, string RawText);

    private readonly IFilterDevice _device;
    private readonly ScanProfile _warehouseProfile;
    private readonly ScanProfile _agentProfile;
    private readonly GameCatalogs _catalogs;
    private readonly Action<string>? _log;
    private readonly Func<int, CancellationToken, Task> _delay;

    public DriveDiscFilterController(
        IFilterDevice device,
        ScanProfile warehouseProfile,
        ScanProfile agentProfile,
        GameCatalogs catalogs,
        Action<string>? log = null,
        Func<int, CancellationToken, Task>? delay = null)
    {
        _device = device;
        _warehouseProfile = warehouseProfile;
        _agentProfile = agentProfile;
        _catalogs = catalogs;
        _log = log;
        _delay = delay ?? Task.Delay;
    }

    /// <summary>
    /// Test-only switch: skip the drawer selected-set row check. The all-sets test selects every
    /// catalog set, and the rows can extend past the visible drawer. The active filter indicator
    /// and the tile check marks are still verified.
    /// </summary>
    public bool SkipSelectedRowVerification { get; set; }

    public async Task<FilterApplyResult> ApplyAsync(
        FilterContext context,
        IReadOnlyCollection<string> sets,
        IReadOnlyCollection<int> partitions,
        CancellationToken cancellationToken)
    {
        var profile = ProfileFor(context);
        if (profile?.Filter is null)
        {
            return FilterApplyResult.Failed($"Profile for {context} has no filter layout.", false);
        }

        var filter = profile.Filter;
        var requestedSets = NormalizeSets(sets, out var setError);
        if (setError is not null)
        {
            return FilterApplyResult.Failed(setError, false);
        }

        var requestedPartitions = Array.Empty<int>();
        if (context == FilterContext.Warehouse)
        {
            requestedPartitions = NormalizePartitions(partitions, filter.Drawer.PartitionPoints.Count, out var partitionError);
            if (partitionError is not null)
            {
                return FilterApplyResult.Failed(partitionError, false);
            }
        }

        if (requestedSets.Length == 0 && requestedPartitions.Length == 0)
        {
            var empty = await ResetInternalAsync(context, cancellationToken).ConfigureAwait(false);
            return empty
                ? FilterApplyResult.Success("No filter requested; filter reset and verified empty.")
                : FilterApplyResult.Failed("No filter requested but the empty filter state could not be verified.", false);
        }

        string? failure;
        try
        {
            failure = await ApplyCoreAsync(context, profile, requestedSets, requestedPartitions, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await ResetInternalAsync(context, CancellationToken.None).ConfigureAwait(false);
            throw;
        }
        catch (Exception ex)
        {
            failure = $"Filter apply threw {ex.GetType().Name}: {ex.Message}";
        }

        if (failure is null)
        {
            var description = Describe(requestedSets, requestedPartitions);
            Log($"Filter applied and verified: {description}.");
            return FilterApplyResult.Success($"Filter applied: {description}.");
        }

        Log($"Filter apply failed ({failure}); resetting the filter.");
        var verifiedEmpty = await ResetInternalAsync(context, CancellationToken.None).ConfigureAwait(false);
        return FilterApplyResult.Failed(failure, verifiedEmpty);
    }

    public async Task<bool> ResetAsync(FilterContext context, CancellationToken cancellationToken)
    {
        try
        {
            var reset = await ResetInternalAsync(context, cancellationToken).ConfigureAwait(false);
            Log(reset ? $"Filter reset and verified empty ({context})." : $"Filter reset could not be verified ({context}).");
            return reset;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log($"Filter reset failed ({context}): {ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    private async Task<string?> ApplyCoreAsync(
        FilterContext context,
        ScanProfile profile,
        string[] requestedSets,
        int[] requestedPartitions,
        CancellationToken cancellationToken)
    {
        var filter = profile.Filter!;
        var drawer = filter.Drawer;
        var dialog = filter.SetDialog;
        var steps = DriveDiscFilterPlan.StepsFor(
            context,
            requestedPartitions.Length > 0,
            requestedSets.Length > 0,
            drawerAlreadyOpen: false);
        _ = steps;

        // 1. Open the drawer if it is not already open.
        if (!await EnsureDrawerOpenAsync(profile, cancellationToken).ConfigureAwait(false))
        {
            return "Filter drawer did not open.";
        }

        // 2. Reset the drawer to a known-empty state and verify it.
        if (!await ResetDrawerAsync(profile, cancellationToken).ConfigureAwait(false))
        {
            return "Filter drawer reset could not be verified (empty filter state not reached).";
        }

        // 3. Partitions are selected before sets: selected-set rows push the Partition section down.
        foreach (var partition in requestedPartitions)
        {
            var point = drawer.PartitionPoints[partition - 1];
            _device.Click(point);
            await _delay(PostClickSettleMs, cancellationToken).ConfigureAwait(false);
            if (!await WaitUntilAsync(() => ProbeDrawer(profile, frame =>
                    FilterProbe.IsButtonSelected(frame, profile, point)), profile, cancellationToken).ConfigureAwait(false))
            {
                return $"Partition {partition} button did not turn selected.";
            }
        }

        if (requestedPartitions.Length > 0)
        {
            for (var index = 0; index < drawer.PartitionPoints.Count; index++)
            {
                var partition = index + 1;
                var shouldBeSelected = requestedPartitions.Contains(partition);
                var point = drawer.PartitionPoints[index];
                var state = ProbeDrawer(profile, frame => FilterProbe.IsButtonSelected(frame, profile, point));
                if (state != shouldBeSelected)
                {
                    return $"Partition {partition} state is {(state ? "selected" : "not selected")} but should be {(shouldBeSelected ? "selected" : "not selected")}.";
                }
            }
        }

        // 4. Filter Sets dialog: reset, select the requested sets by OCR name, confirm, verify.
        if (requestedSets.Length > 0)
        {
            _device.Click(drawer.SetSelectPoint);
            await _delay(PostClickSettleMs, cancellationToken).ConfigureAwait(false);
            if (!await WaitUntilAsync(() => ProbeDialog(profile, frame =>
                    FilterProbe.IsRedButton(frame, profile, dialog.ClosePoint)), profile, cancellationToken).ConfigureAwait(false))
            {
                return "Filter Sets dialog did not open.";
            }

            if (!await ResetDialogAsync(profile, cancellationToken).ConfigureAwait(false))
            {
                return "Filter Sets dialog reset could not be verified.";
            }

            var selectError = await SelectSetsAsync(profile, requestedSets, cancellationToken).ConfigureAwait(false);
            if (selectError is not null)
            {
                return selectError;
            }

            _device.Click(dialog.ConfirmPoint);
            await _delay(PostClickSettleMs, cancellationToken).ConfigureAwait(false);
            if (!await WaitUntilAsync(() => ProbeDialog(profile, frame =>
                    !FilterProbe.IsRedButton(frame, profile, dialog.ClosePoint)), profile, cancellationToken).ConfigureAwait(false))
            {
                return "Filter Sets dialog did not close after Confirm Filter.";
            }

            await _delay(PostScrollSettleMs, cancellationToken).ConfigureAwait(false);
            if (!ProbeDialog(profile, frame => FilterProbe.IsRedButton(frame, profile, drawer.ClosePoint)))
            {
                return "Filter drawer is not open after confirming the sets.";
            }

            if (SkipSelectedRowVerification)
            {
                Log($"Skipped selected-set row verification for {requestedSets.Length} set(s).");
            }
            else
            {
                var verifyError = VerifySelectedSetRows(profile, requestedSets);
                if (verifyError is not null)
                {
                    return verifyError;
                }
            }
        }

        // 5. Close the drawer and wait for the list to settle, then verify the active indicator.
        _device.Click(drawer.ClosePoint);
        await _delay(PostClickSettleMs, cancellationToken).ConfigureAwait(false);
        if (!await WaitUntilAsync(() => ProbeDrawer(profile, frame =>
                !FilterProbe.IsRedButton(frame, profile, drawer.ClosePoint)), profile, cancellationToken).ConfigureAwait(false))
        {
            return "Filter drawer did not close.";
        }

        await _delay((int)Math.Max(PostScrollSettleMs, profile.ListStableTimeoutMs), cancellationToken).ConfigureAwait(false);
        if (!ProbeDrawer(profile, frame => FilterProbe.IsFilterButtonActive(frame, profile, drawer.ActiveProbeRect)))
        {
            return "Filter active indicator is not shown after applying the filter.";
        }

        return null;
    }

    private async Task<bool> ResetInternalAsync(FilterContext context, CancellationToken cancellationToken)
    {
        var profile = ProfileFor(context);
        if (profile?.Filter is null)
        {
            return false;
        }

        var filter = profile.Filter;
        var drawer = filter.Drawer;
        var dialog = filter.SetDialog;

        // Fast path: drawer closed, dialog closed, no active filter indicator.
        var drawerOpen = ProbeDrawer(profile, frame => FilterProbe.IsRedButton(frame, profile, drawer.ClosePoint));
        var dialogOpen = ProbeDialog(profile, frame => FilterProbe.IsRedButton(frame, profile, dialog.ClosePoint));
        var active = ProbeDrawer(profile, frame => FilterProbe.IsFilterButtonActive(frame, profile, drawer.ActiveProbeRect), forceFullFrame: true);
        if (!drawerOpen && !dialogOpen && !active)
        {
            return true;
        }

        if (dialogOpen)
        {
            // The dialog covers the drawer; close it first so the drawer controls are visible.
            _device.Click(dialog.ClosePoint);
            await _delay(PostClickSettleMs, cancellationToken).ConfigureAwait(false);
            if (!await WaitUntilAsync(() => ProbeDialog(profile, frame =>
                    !FilterProbe.IsRedButton(frame, profile, dialog.ClosePoint)), profile, cancellationToken).ConfigureAwait(false))
            {
                return false;
            }
        }

        if (!drawerOpen)
        {
            if (!await EnsureDrawerOpenAsync(profile, cancellationToken).ConfigureAwait(false))
            {
                return false;
            }
        }

        var drawerEmpty = false;
        for (var attempt = 0; attempt < 2 && !drawerEmpty; attempt++)
        {
            _device.Click(drawer.ResetPoint);
            await _delay(PostClickSettleMs, cancellationToken).ConfigureAwait(false);
            drawerEmpty = await WaitUntilAsync(() => ProbeDrawer(profile, frame => DrawerShowsEmptyFilter(frame, profile)),
                profile, cancellationToken).ConfigureAwait(false);
        }

        if (!drawerEmpty)
        {
            return false;
        }

        _device.Click(drawer.ClosePoint);
        await _delay(PostClickSettleMs, cancellationToken).ConfigureAwait(false);
        if (!await WaitUntilAsync(() => ProbeDrawer(profile, frame =>
                !FilterProbe.IsRedButton(frame, profile, drawer.ClosePoint)), profile, cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        await _delay((int)Math.Max(PostScrollSettleMs, profile.ListStableTimeoutMs), cancellationToken).ConfigureAwait(false);
        // The funnel/Filter button turns blue when any filter is active; it must be inactive now.
        return ProbeDrawer(profile, frame => !FilterProbe.IsFilterButtonActive(frame, profile, drawer.ActiveProbeRect), forceFullFrame: true);
    }

    private async Task<bool> EnsureDrawerOpenAsync(ScanProfile profile, CancellationToken cancellationToken)
    {
        var drawer = profile.Filter!.Drawer;
        if (ProbeDrawer(profile, frame => FilterProbe.IsRedButton(frame, profile, drawer.ClosePoint)))
        {
            return true;
        }

        _device.Click(drawer.OpenPoint);
        await _delay(PostClickSettleMs, cancellationToken).ConfigureAwait(false);
        return await WaitUntilAsync(() => ProbeDrawer(profile, frame =>
            FilterProbe.IsRedButton(frame, profile, drawer.ClosePoint)), profile, cancellationToken).ConfigureAwait(false);
    }

    private async Task<bool> ResetDrawerAsync(ScanProfile profile, CancellationToken cancellationToken)
    {
        var drawer = profile.Filter!.Drawer;
        _device.Click(drawer.ResetPoint);
        await _delay(PostClickSettleMs, cancellationToken).ConfigureAwait(false);
        return await WaitUntilAsync(() => ProbeDrawer(profile, frame => DrawerShowsEmptyFilter(frame, profile)),
            profile, cancellationToken).ConfigureAwait(false);
    }

    private async Task<bool> ResetDialogAsync(ScanProfile profile, CancellationToken cancellationToken)
    {
        var dialog = profile.Filter!.SetDialog;
        _device.Click(dialog.ResetPoint);
        await _delay(PostClickSettleMs, cancellationToken).ConfigureAwait(false);
        return await WaitUntilAsync(() => ProbeDialog(profile, frame => DialogShowsEmptySelection(frame, profile)),
            profile, cancellationToken).ConfigureAwait(false);
    }

    private async Task<string?> SelectSetsAsync(
        ScanProfile profile,
        string[] requestedSets,
        CancellationToken cancellationToken)
    {
        var dialog = profile.Filter!.SetDialog;
        var remaining = new HashSet<string>(requestedSets, StringComparer.OrdinalIgnoreCase);
        var gridCenter = new[]
        {
            (dialog.GridRect[0] + dialog.GridRect[2]) / 2,
            (dialog.GridRect[1] + dialog.GridRect[3]) / 2
        };

        // The Filter Sets dialog opens at the top of the set list, so read the first page now.
        // One wheel notch can move the grid by less than a row, so scroll down in bursts and
        // stop only when the grid no longer changes (list bottom).
        var scrollNotches = Math.Max(1, dialog.VisibleRows);
        var page = 0;
        for (var step = 0; step < MaxDialogScrollSteps && remaining.Count > 0; step++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var tiles = ReadVisibleTiles(profile);
            page++;
            var pageNames = tiles.Count == 0
                ? "(no set names read)"
                : string.Join(", ", tiles.Select(tile => tile.SetKey ?? $"?{tile.RawText}"));
            Log($"Filter Sets dialog page {page}: {pageNames}");

            foreach (var tile in tiles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (tile.SetKey is null || !remaining.Contains(tile.SetKey))
                {
                    continue;
                }

                var center = new[]
                {
                    tile.TopLeft[0] + (dialog.CellWidth / 2),
                    tile.TopLeft[1] + (dialog.CellHeight / 2)
                };
                _device.Click(center);
                await _delay(TileClickSettleMs, cancellationToken).ConfigureAwait(false);
                if (!await WaitUntilAsync(() => ProbeDialog(profile, frame => IsTileMarked(frame, profile, tile.TopLeft)),
                        profile, cancellationToken).ConfigureAwait(false))
                {
                    return $"Set '{tile.SetKey}' tile did not show the selected check mark.";
                }

                // Let the game process the selection before the next tile click.
                await _delay(TileClickSettleMs, cancellationToken).ConfigureAwait(false);
                Log($"Filter set selected: {tile.SetKey}.");
                remaining.Remove(tile.SetKey);
            }

            if (remaining.Count == 0)
            {
                break;
            }

            var beforeScroll = CaptureGridSignature(profile);
            var movedDown = await ScrollDialogAndWaitAsync(profile, gridCenter, scrollNotches, up: false, beforeScroll, cancellationToken)
                .ConfigureAwait(false);
            if (!movedDown)
            {
                // A wheel notch can be dropped; retry once before assuming the list is at its bottom.
                movedDown = await ScrollDialogAndWaitAsync(profile, gridCenter, scrollNotches, up: false, beforeScroll, cancellationToken)
                    .ConfigureAwait(false);
            }

            if (!movedDown)
            {
                Log($"Filter Sets dialog reached the bottom after {page} page(s).");
                break;
            }
        }

        if (remaining.Count > 0)
        {
            return $"Set(s) not found in the Filter Sets dialog: {string.Join(", ", remaining)}.";
        }

        return null;
    }

    /// <summary>
    /// Sends wheel notches over the set tile grid, waits until the grid pixels settle, then
    /// reports whether the settled grid differs from <paramref name="before"/>. A wheel at the
    /// list bottom can bounce and return to the same content: that reports false.
    /// </summary>
    private async Task<bool> ScrollDialogAndWaitAsync(
        ScanProfile profile,
        int[] gridCenter,
        int notches,
        bool up,
        int[] before,
        CancellationToken cancellationToken)
    {
        var delta = up ? -profile.ScrollWheelDelta : profile.ScrollWheelDelta;
        var count = Math.Max(1, notches);
        for (var notch = 0; notch < count; notch++)
        {
            _device.Wheel(gridCenter, delta);
            await _delay(120, cancellationToken).ConfigureAwait(false);
        }

        // Give the game time to start the scroll animation before polling for a stable frame.
        await _delay(80, cancellationToken).ConfigureAwait(false);
        var timeout = Math.Max(DialogScrollTimeoutMs, profile.WheelDelayMs);
        var waited = 0;
        var previous = CaptureGridSignature(profile);
        while (waited <= timeout)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await _delay(DialogScrollPollMs, cancellationToken).ConfigureAwait(false);
            waited += DialogScrollPollMs;
            var current = CaptureGridSignature(profile);
            if (!GridSignaturesDiffer(previous, current))
            {
                // Two equal frames in a row: the scroll animation settled.
                return GridSignaturesDiffer(before, current);
            }

            previous = current;
        }

        // Still animating at the timeout: use the last frame.
        return GridSignaturesDiffer(before, previous);
    }

    /// <summary>Luminance samples over the set tile grid, used to detect dialog scroll motion.</summary>
    private int[] CaptureGridSignature(ScanProfile profile)
    {
        const int columns = 16;
        const int rows = 16;
        var dialog = profile.Filter!.SetDialog;
        using var frame = _device.Capture();
        var rect = FilterProbe.ScaleRect(
            profile,
            frame.Size,
            Rectangle.FromLTRB(dialog.GridRect[0], dialog.GridRect[1], dialog.GridRect[2], dialog.GridRect[3]));
        var signature = new int[columns * rows];
        for (var row = 0; row < rows; row++)
        {
            var y = rect.Top + (((row * 2) + 1) * rect.Height) / (rows * 2);
            for (var column = 0; column < columns; column++)
            {
                var x = rect.Left + (((column * 2) + 1) * rect.Width) / (columns * 2);
                var pixel = frame.GetPixel(x, y);
                signature[(row * columns) + column] = ((pixel.R * 299) + (pixel.G * 587) + (pixel.B * 114)) / 1000;
            }
        }

        return signature;
    }

    private static bool GridSignaturesDiffer(int[] first, int[] second)
    {
        var differing = 0;
        var length = Math.Min(first.Length, second.Length);
        for (var index = 0; index < length; index++)
        {
            if (Math.Abs(first[index] - second[index]) > 16)
            {
                differing++;
                if (differing >= 3)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private string? VerifySelectedSetRows(ScanProfile profile, string[] requestedSets)
    {
        var drawer = profile.Filter!.Drawer;
        var rowRect = drawer.SetSelectedRowsRect;
        var remaining = new HashSet<string>(requestedSets, StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < requestedSets.Length; index++)
        {
            var top = rowRect[1] + (index * drawer.SelectedRowPitch);
            var rect = new[] { rowRect[0], top, rowRect[2], top + Math.Max(1, rowRect[3] - rowRect[1]) };
            using var frame = _device.Capture();
            var blue = FilterProbe.BlueFraction(frame, profile, rect);
            if (blue < FilterProbe.SelectedRowMinimumBlueFraction)
            {
                return $"Selected set row {index + 1} is not shown in the filter drawer.";
            }

            var text = string.Join(" ", _device.Recognize(frame, new[] { new Rectangle(rect[0], rect[1], rect[2] - rect[0], rect[3] - rect[1]) }));
            var key = DriveDiscFilterMatcher.MatchSetName(_catalogs, text);
            if (key is null)
            {
                return $"Selected set row {index + 1} could not be identified (OCR '{text}').";
            }

            if (!remaining.Remove(key))
            {
                return $"Selected set row {index + 1} shows unexpected or duplicate set {key}.";
            }
        }

        return remaining.Count == 0
            ? null
            : $"Filter drawer is missing selected set(s): {string.Join(", ", remaining)}.";
    }

    private IReadOnlyList<VisibleTile> ReadVisibleTiles(ScanProfile profile)
    {
        var dialog = profile.Filter!.SetDialog;
        using var frame = _device.Capture();
        var tiles = new List<VisibleTile>();
        for (var row = 0; row < dialog.VisibleRows; row++)
        {
            for (var column = 0; column < dialog.Columns; column++)
            {
                var topLeft = CellTopLeft(dialog, row, column);
                var nameRect = TileRect(topLeft, dialog.NameRectOffset);
                var nameStandard = new Rectangle(
                    nameRect[0], nameRect[1], nameRect[2] - nameRect[0], nameRect[3] - nameRect[1]);
                var lines = _device.FindNameLines(frame, nameStandard);
                IReadOnlyList<Rectangle> regions = lines.Count > 0 ? lines : new[] { nameStandard };
                var texts = _device.Recognize(frame, regions);
                var raw = string.Join(" ", texts.Where(text => !string.IsNullOrWhiteSpace(text))).Trim();
                var key = DriveDiscFilterMatcher.MatchSetName(_catalogs, raw);
                if (key is not null || raw.Length > 0)
                {
                    // Unmatched cells stay in the list (key null) so the page log shows their raw OCR text.
                    tiles.Add(new VisibleTile(row, column, topLeft, key, raw));
                }
            }
        }

        return tiles;
    }

    private bool DrawerShowsEmptyFilter(Bitmap frame, ScanProfile profile)
    {
        var drawer = profile.Filter!.Drawer;
        foreach (var point in drawer.PartitionPoints)
        {
            if (FilterProbe.IsButtonSelected(frame, profile, point))
            {
                return false;
            }
        }

        return FilterProbe.BlueFraction(frame, profile, drawer.SetSelectedRowsRect)
            < FilterProbe.SelectedRowMinimumBlueFraction;
    }

    private bool DialogShowsEmptySelection(Bitmap frame, ScanProfile profile)
    {
        var dialog = profile.Filter!.SetDialog;
        for (var row = 0; row < dialog.VisibleRows; row++)
        {
            for (var column = 0; column < dialog.Columns; column++)
            {
                var tile = CellTopLeft(dialog, row, column);
                if (IsTileMarked(frame, profile, tile))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private bool IsTileMarked(Bitmap frame, ScanProfile profile, int[] tileTopLeft)
    {
        var dialog = profile.Filter!.SetDialog;
        return FilterProbe.IsSetMarkSelected(frame, profile, TileRect(tileTopLeft, dialog.SelectedMarkRectOffset));
    }

    private static int[] CellTopLeft(FilterSetDialogLayout dialog, int row, int column)
    {
        return
        [
            dialog.FirstCellCenter[0] - (dialog.CellWidth / 2) + (column * dialog.ColumnPitch),
            dialog.FirstCellCenter[1] - (dialog.CellHeight / 2) + (row * dialog.RowPitch)
        ];
    }

    private static int[] TileRect(int[] tileTopLeft, int[] offset)
    {
        return
        [
            tileTopLeft[0] + offset[0],
            tileTopLeft[1] + offset[1],
            tileTopLeft[0] + offset[2],
            tileTopLeft[1] + offset[3]
        ];
    }

    private bool ProbeDrawer(ScanProfile profile, Func<Bitmap, bool> probe, bool forceFullFrame = false)
    {
        using var frame = _device.Capture();
        return probe(frame);
    }

    private bool ProbeDialog(ScanProfile profile, Func<Bitmap, bool> probe)
    {
        using var frame = _device.Capture();
        return probe(frame);
    }

    private async Task<bool> WaitUntilAsync(Func<bool> predicate, ScanProfile profile, CancellationToken cancellationToken)
    {
        var timeout = Math.Max(DialogTimeoutMs, Math.Max(DrawerTimeoutMs, profile.LoadTimeoutMs * 2));
        for (var waited = 0; waited <= timeout; waited += PollMs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (predicate())
            {
                return true;
            }

            await _delay(PollMs, cancellationToken).ConfigureAwait(false);
        }

        return predicate();
    }

    private ScanProfile? ProfileFor(FilterContext context)
    {
        return context == FilterContext.Warehouse ? _warehouseProfile : _agentProfile;
    }

    private string[] NormalizeSets(IReadOnlyCollection<string>? sets, out string? error)
    {
        error = null;
        if (sets is null || sets.Count == 0)
        {
            return Array.Empty<string>();
        }

        var result = new List<string>();
        foreach (var raw in sets)
        {
            var key = DriveDiscFilterMatcher.CanonicalSetKey(_catalogs, raw);
            if (key is null)
            {
                error = $"Unknown disc set for in-game filter: '{raw}'.";
                return Array.Empty<string>();
            }

            if (!result.Contains(key, StringComparer.OrdinalIgnoreCase))
            {
                result.Add(key);
            }
        }

        return result.ToArray();
    }

    private static int[] NormalizePartitions(IReadOnlyCollection<int>? partitions, int available, out string? error)
    {
        error = null;
        if (partitions is null || partitions.Count == 0)
        {
            return Array.Empty<int>();
        }

        var result = new SortedSet<int>();
        foreach (var partition in partitions)
        {
            if (partition < 1 || partition > Math.Max(6, available))
            {
                error = $"Partition {partition} is outside 1..6.";
                return Array.Empty<int>();
            }

            result.Add(partition);
        }

        if (result.Max > available && available > 0)
        {
            error = $"Profile does not define a button for partition {result.Max}.";
            return Array.Empty<int>();
        }

        return result.ToArray();
    }

    private static string Describe(string[] sets, int[] partitions)
    {
        var parts = new List<string>();
        if (partitions.Length > 0)
        {
            parts.Add("partitions " + string.Join(",", partitions));
        }

        if (sets.Length > 0)
        {
            parts.Add("sets " + string.Join(",", sets));
        }

        return parts.Count == 0 ? "(none)" : string.Join("; ", parts);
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

/// <summary>Live <see cref="IFilterDevice"/> backed by the game window, profile and PP-OCRv5.</summary>
public sealed class GameFilterDevice : IFilterDevice
{
    private readonly GameWindow _window;
    private readonly ScanProfile _profile;
    private readonly PaddleOcrRecognizer _recognizer;

    public GameFilterDevice(GameWindow window, ScanProfile profile, PaddleOcrRecognizer recognizer)
    {
        _window = window;
        _profile = profile;
        _recognizer = recognizer;
    }

    public Bitmap Capture() => _window.Capture(_window.ClientScreenRect);

    public void Click(int[] standardPoint)
    {
        _window.LeftClick(ToScreenPoint(standardPoint), Math.Max(0, _profile.ClickDelayMs));
    }

    public void Wheel(int[] standardPoint, int delta)
    {
        _window.MoveCursor(ToScreenPoint(standardPoint));
        _window.MouseWheel(delta);
    }

    public IReadOnlyList<Rectangle> FindNameLines(Bitmap frame, Rectangle standardNameRect)
    {
        return FilterProbe.FindTextLineBands(frame, _profile, standardNameRect);
    }

    public IReadOnlyList<string> Recognize(Bitmap frame, IReadOnlyList<Rectangle> standardRects)
    {
        if (standardRects.Count == 0)
        {
            return Array.Empty<string>();
        }

        var pixelRects = standardRects
            .Select(rect => FilterProbe.ScaleRect(_profile, frame.Size, rect))
            .ToArray();
        var results = _recognizer.Recognize(frame, pixelRects);
        return results.Select(result => result.Text?.Trim() ?? string.Empty).ToArray();
    }

    private Point ToScreenPoint(int[] standardPoint)
    {
        var x = (int)Math.Round(standardPoint[0] * _window.ClientScreenRect.Width / (double)_profile.StandardScreen[0]);
        var y = (int)Math.Round(standardPoint[1] * _window.ClientScreenRect.Height / (double)_profile.StandardScreen[1]);
        return new Point(
            Math.Clamp(_window.ClientScreenRect.X + x, _window.ClientScreenRect.X, _window.ClientScreenRect.Right - 1),
            Math.Clamp(_window.ClientScreenRect.Y + y, _window.ClientScreenRect.Y, _window.ClientScreenRect.Bottom - 1));
    }
}
