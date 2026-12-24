using System.Diagnostics;
using System.Drawing;
using System.Globalization;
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

    /// <summary>Consecutive matching probes required before a state change is trusted.</summary>
    private const int StableProbes = 2;

    /// <summary>Maximum click bursts per selection (initial burst plus verify-and-repair retries).</summary>
    private const int MaxSelectionAttempts = 4;

    /// <summary>Maximum click attempts for one navigation/button action when the click is dropped.</summary>
    private const int MaxClickAttempts = 4;

    /// <summary>
    /// How long an accepted click has to show its state change before the click is treated as dropped
    /// and re-sent. Still well below <see cref="ActionTimeoutMs"/>-scale animations.
    /// </summary>
    private const int ClickResponseTimeoutMs = 2000;

    private const int DialogScrollTimeoutMs = 700;
    private const int MaxDialogScrollSteps = 80;

    private sealed record VisibleTile(int Row, int Column, int[] TopLeft, string? SetKey, string RawText);

    private readonly IFilterDevice _device;
    private readonly ScanProfile _warehouseProfile;
    private readonly ScanProfile _agentProfile;
    private readonly GameCatalogs _catalogs;
    private readonly Action<string>? _log;
    private readonly Func<int, CancellationToken, Task> _delay;
    private readonly WaitTelemetry? _telemetry;

    public DriveDiscFilterController(
        IFilterDevice device,
        ScanProfile warehouseProfile,
        ScanProfile agentProfile,
        GameCatalogs catalogs,
        Action<string>? log = null,
        Func<int, CancellationToken, Task>? delay = null,
        WaitTelemetry? telemetry = null)
    {
        _device = device;
        _warehouseProfile = warehouseProfile;
        _agentProfile = agentProfile;
        _catalogs = catalogs;
        _log = log;
        _delay = delay ?? Task.Delay;
        _telemetry = telemetry;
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
        if (!await EnsureDrawerOpenAsync(profile, guardAgentGuides: context == FilterContext.Agent, cancellationToken).ConfigureAwait(false))
        {
            return "Filter drawer did not open.";
        }

        // 2. Reset the drawer to a known-empty state and verify it.
        if (!await ResetDrawerAsync(profile, cancellationToken).ConfigureAwait(false))
        {
            return "Filter drawer reset could not be verified (empty filter state not reached).";
        }

        // 3. Partitions are selected before sets: selected-set rows push the Partition section down.
        var partitionError = await SelectPartitionsAsync(profile, requestedPartitions, cancellationToken).ConfigureAwait(false);
        if (partitionError is not null)
        {
            return partitionError;
        }

        if (requestedPartitions.Length > 0)
        {
            for (var index = 0; index < drawer.PartitionPoints.Count; index++)
            {
                var partition = index + 1;
                var shouldBeSelected = requestedPartitions.Contains(partition);
                var point = drawer.PartitionPoints[index];
                var state = ProbePartitionSelected(profile, point);
                if (state != shouldBeSelected)
                {
                    return $"Partition {partition} state is {(state ? "selected" : "not selected")} but should be {(shouldBeSelected ? "selected" : "not selected")}.";
                }
            }
        }

        // 4. Filter Sets dialog: reset, select the requested sets by OCR name, confirm, verify.
        if (requestedSets.Length > 0)
        {
            if (!await ClickAndWaitAsync(
                    "filter.dialog.open",
                    () => _device.Click(drawer.SetSelectPoint),
                    () => ProbeDialogOpen(profile) is true,
                    profile,
                    cancellationToken).ConfigureAwait(false))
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

            if (!await ClickAndWaitAsync(
                    "filter.dialog.confirm",
                    () => _device.Click(dialog.ConfirmPoint),
                    () => ProbeDialogOpen(profile) is false,
                    profile,
                    cancellationToken).ConfigureAwait(false))
            {
                return "Filter Sets dialog did not close after Confirm Filter.";
            }

            if (!await WaitUntilAsync("filter.drawer.reopen", () => ProbeDrawerOpen(profile) is true, profile, cancellationToken).ConfigureAwait(false))
            {
                return "Filter drawer is not open after confirming the sets.";
            }

            if (SkipSelectedRowVerification)
            {
                Log($"Skipped selected-set row verification for {requestedSets.Length} set(s).");
            }
            else
            {
                // The drawer can become visible before the selected-set rows finish rendering.
                // Poll with two stable matching probes instead of checking a single frame.
                string? verifyError = null;
                var verified = await WaitUntilAsync(
                    "filter.sets.verify_rows",
                    () => (verifyError = VerifySelectedSetRows(profile, requestedSets)) is null,
                    profile,
                    cancellationToken).ConfigureAwait(false);
                if (!verified)
                {
                    return verifyError ?? "Selected set rows could not be verified in the filter drawer.";
                }
            }
        }

        // 5. Close the drawer and wait for the list to settle, then verify the active indicator.
        if (!await ClickAndWaitAsync(
                "filter.drawer.close",
                () => _device.Click(drawer.ClosePoint),
                () => ProbeDrawerOpen(profile) is false,
                profile,
                cancellationToken).ConfigureAwait(false))
        {
            return "Filter drawer did not close.";
        }

        if (!await WaitUntilAsync("filter.active.verify", () => ProbeFilterActive(profile) is true, profile, cancellationToken).ConfigureAwait(false))
        {
            return "Filter active indicator is not shown after applying the filter.";
        }

        return null;
    }

    private readonly record struct FilterUiState(bool DrawerOpen, bool DialogOpen, bool FilterActive)
    {
        public bool Empty => !DrawerOpen && !DialogOpen && !FilterActive;
    }

    /// <summary>
    /// Reads the filter UI state from ONE full-client frame. Returns null when the frame has no
    /// visible content (blank / occluded / not yet rendered capture): such a capture is never a
    /// valid observation and must not prove that no filter is active.
    /// </summary>
    private FilterUiState? ObserveFilterUi(ScanProfile profile)
    {
        using var frame = _device.Capture();
        var probe = ProbeFrame.Full(frame, profile);
        if (!probe.HasContent())
        {
            return null;
        }

        var filter = profile.Filter!;
        var drawer = filter.Drawer;
        var dialog = filter.SetDialog;
        return new FilterUiState(
            FilterProbe.IsRedButton(probe, profile, drawer.ClosePoint),
            FilterProbe.IsRedButton(probe, profile, dialog.ClosePoint),
            FilterProbe.IsFilterButtonActive(probe, profile, drawer.ActiveProbeRect));
    }

    /// <summary>
    /// Polls <see cref="ObserveFilterUi"/> until two consecutive sane captures agree on the same
    /// state, or the action timeout elapses. Returns null when only blank/unreadable frames were
    /// seen, so callers fail closed instead of trusting a stale frame as "filter empty".
    /// </summary>
    private async Task<FilterUiState?> ObserveFilterUiAsync(string action, ScanProfile profile, CancellationToken cancellationToken)
    {
        var timeout = ActionTimeoutMs(profile);
        var watch = Stopwatch.StartNew();
        var waited = 0;
        var polls = 0;
        FilterUiState? previous = null;
        var stable = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            polls++;
            var current = ObserveFilterUi(profile);
            if (current is { } state)
            {
                if (previous == state)
                {
                    stable++;
                    if (stable >= StableProbes)
                    {
                        RecordWait(action, watch.ElapsedMilliseconds, polls, timedOut: false);
                        return state;
                    }
                }
                else
                {
                    previous = state;
                    stable = 1;
                }
            }
            else
            {
                previous = null;
                stable = 0;
            }

            if (waited >= timeout)
            {
                RecordWait(action, watch.ElapsedMilliseconds, polls, timedOut: true);
                return null;
            }

            await _delay(PollMs, cancellationToken).ConfigureAwait(false);
            waited += PollMs;
        }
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

        // Fast path: drawer closed, dialog closed, no active filter indicator. It is accepted only
        // after consecutive sane captures agree; a blank or stale frame never proves it.
        var observed = await ObserveFilterUiAsync("filter.reset.observe", profile, cancellationToken).ConfigureAwait(false);
        if (observed is null)
        {
            Log("Filter reset: the game capture is blank or unreadable; the empty filter state was not verified.");
            return false;
        }

        if (observed.Value.Empty)
        {
            return true;
        }

        if (observed.Value.DialogOpen)
        {
            // The dialog covers the drawer; close it first so the drawer controls are visible.
            if (!await ClickAndWaitAsync(
                    "filter.reset.dialog_close",
                    () => _device.Click(dialog.ClosePoint),
                    () => ProbeDialogOpen(profile) is false,
                    profile,
                    cancellationToken).ConfigureAwait(false))
            {
                return false;
            }
        }

        if (!observed.Value.DrawerOpen)
        {
            if (!await EnsureDrawerOpenAsync(profile, guardAgentGuides: context == FilterContext.Agent, cancellationToken).ConfigureAwait(false))
            {
                return false;
            }
        }

        var drawerEmpty = false;
        for (var attempt = 0; attempt < 3 && !drawerEmpty; attempt++)
        {
            drawerEmpty = await ClickAndWaitAsync(
                "filter.drawer.reset",
                () => _device.Click(drawer.ResetPoint),
                () => ProbeDrawerEmpty(profile),
                profile,
                cancellationToken).ConfigureAwait(false);
        }

        if (!drawerEmpty)
        {
            return false;
        }

        if (!await ClickAndWaitAsync(
                "filter.reset.drawer_close",
                () => _device.Click(drawer.ClosePoint),
                () => ProbeDrawerOpen(profile) is false,
                profile,
                cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        // The funnel/Filter button turns blue when any filter is active; it must be inactive now.
        if (!await WaitUntilAsync("filter.reset.active_verify", () => ProbeFilterActive(profile) is false, profile, cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        // Final proof: two consecutive sane full-frame observations show the empty state.
        var verified = await ObserveFilterUiAsync("filter.reset.verify_empty", profile, cancellationToken).ConfigureAwait(false);
        if (verified is not { } final || !final.Empty)
        {
            Log("Filter reset: the empty filter state could not be confirmed on stable frames.");
            return false;
        }

        return true;
    }

    private async Task<bool> EnsureDrawerOpenAsync(
        ScanProfile profile,
        bool guardAgentGuides,
        CancellationToken cancellationToken)
    {
        var drawer = profile.Filter!.Drawer;
        if (ProbeDrawerOpen(profile) is true)
        {
            return true;
        }

        // The agent Equipment filter button shares its position with the Agent Guides button on
        // the Equipment overview screen. If Agent Guides is detected, never click that position.
        if (guardAgentGuides && _device.IsAgentGuidesVisible())
        {
            Log("Agent Guides button detected at the agent filter-button position; refusing to click it.");
            return false;
        }

        return await ClickAndWaitAsync(
            "filter.drawer.open",
            () =>
            {
                if (guardAgentGuides && _device.IsAgentGuidesVisible())
                {
                    Log("Agent Guides button detected before filter click; click refused.");
                    return;
                }

                _device.Click(drawer.OpenPoint);
            },
            () => ProbeDrawerOpen(profile) is true,
            profile,
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<bool> ResetDrawerAsync(ScanProfile profile, CancellationToken cancellationToken)
    {
        var drawer = profile.Filter!.Drawer;
        return await ClickAndWaitAsync(
            "filter.drawer.reset",
            () => _device.Click(drawer.ResetPoint),
            () => ProbeDrawerEmpty(profile),
            profile,
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Selects the requested warehouse partition buttons as one burst, then verifies the whole
    /// set. Partition buttons are independent toggles with their own observable state: a button
    /// that is already selected is skipped so it is never toggled off, and only unselected
    /// buttons are re-clicked on repair attempts (capped by <see cref="MaxSelectionAttempts"/>).
    /// </summary>
    private async Task<string?> SelectPartitionsAsync(
        ScanProfile profile,
        int[] requestedPartitions,
        CancellationToken cancellationToken)
    {
        if (requestedPartitions.Length == 0)
        {
            return null;
        }

        var drawer = profile.Filter!.Drawer;
        var targets = requestedPartitions
            .Select(partition => (Partition: partition, Point: drawer.PartitionPoints[partition - 1]))
            .ToList();

        for (var attempt = 0; attempt < MaxSelectionAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var clicked = 0;
            foreach (var (_, point) in targets)
            {
                if (ProbePartitionSelected(profile, point))
                {
                    continue;
                }

                _device.Click(point);
                clicked++;
            }

            if (clicked == 0)
            {
                break;
            }

            if (await WaitUntilAsync(
                    "filter.partitions.select",
                    () => targets.All(target => ProbePartitionSelected(profile, target.Point)),
                    profile,
                    cancellationToken).ConfigureAwait(false))
            {
                break;
            }
        }

        foreach (var (partition, point) in targets)
        {
            if (!ProbePartitionSelected(profile, point))
            {
                return $"Partition {partition} button did not turn selected.";
            }
        }

        return null;
    }

    /// <summary>
    /// Selects all requested tiles visible on the current dialog page as one burst, then verifies
    /// the whole page and repairs only tiles that are still unmarked. Tiles are toggles, so each
    /// click (including repairs) is preceded by an immediate "still unmarked" probe; a tile that
    /// already shows its check mark is never clicked again. Attempts are capped by
    /// <see cref="MaxSelectionAttempts"/>.
    /// </summary>
    private async Task<string?> SelectSetTilesAsync(
        ScanProfile profile,
        IReadOnlyList<VisibleTile> targets,
        HashSet<string> remaining,
        CancellationToken cancellationToken)
    {
        var dialog = profile.Filter!.SetDialog;

        for (var attempt = 0; attempt < MaxSelectionAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var clicked = 0;
            foreach (var tile in targets)
            {
                if (ProbeTileMarked(profile, tile.TopLeft))
                {
                    continue;
                }

                var center = new[]
                {
                    tile.TopLeft[0] + (dialog.CellWidth / 2),
                    tile.TopLeft[1] + (dialog.CellHeight / 2)
                };
                _device.Click(center);
                clicked++;
            }

            if (clicked == 0)
            {
                break;
            }

            if (await WaitUntilAsync(
                    "filter.sets.select",
                    () => targets.All(tile => ProbeTileMarked(profile, tile.TopLeft)),
                    profile,
                    cancellationToken).ConfigureAwait(false))
            {
                break;
            }
        }

        foreach (var tile in targets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!ProbeTileMarked(profile, tile.TopLeft))
            {
                return $"Set '{tile.SetKey}' tile did not show the selected check mark.";
            }

            Log($"Filter set selected: {tile.SetKey}.");
            if (tile.SetKey is not null)
            {
                remaining.Remove(tile.SetKey);
            }
        }

        // The next click or wheel must not land while the selection animation is still running.
        await WaitForGridStableAsync("filter.sets.settle", profile, cancellationToken).ConfigureAwait(false);
        return null;
    }

    private async Task<bool> ResetDialogAsync(ScanProfile profile, CancellationToken cancellationToken)
    {
        var dialog = profile.Filter!.SetDialog;
        return await ClickAndWaitAsync(
            "filter.dialog.reset",
            () => _device.Click(dialog.ResetPoint),
            () => ProbeDialogEmpty(profile),
            profile,
            cancellationToken).ConfigureAwait(false);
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

            var pageTargets = tiles
                .Where(tile => tile.SetKey is not null && remaining.Contains(tile.SetKey))
                .ToList();
            if (pageTargets.Count > 0)
            {
                var selectError = await SelectSetTilesAsync(profile, pageTargets, remaining, cancellationToken).ConfigureAwait(false);
                if (selectError is not null)
                {
                    return selectError;
                }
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
    /// Sends a wheel notch, waits for the grid to start moving, sends the remaining notches of the
    /// burst, then waits until the grid pixels settle. Reports whether the settled grid differs
    /// from <paramref name="before"/>. A wheel at the list bottom can bounce and return to the same
    /// content: that reports false. No motion at all reports false as well.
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
        var timeout = Math.Max(DialogScrollTimeoutMs, profile.WheelDelayMs);

        _device.Wheel(gridCenter, delta);
        var started = await WaitForGridChangeAsync("filter.dialog.scroll_start", profile, before, timeout, cancellationToken).ConfigureAwait(false);
        if (started is null)
        {
            return false;
        }

        for (var notch = 1; notch < count; notch++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _device.Wheel(gridCenter, delta);
        }

        // Wait for the burst's own motion to show up before looking for the settled frame;
        // otherwise a fast poll could see two equal frames before the remaining notches land.
        var burst = count > 1
            ? await WaitForGridChangeAsync("filter.dialog.scroll_burst", profile, started, timeout, cancellationToken).ConfigureAwait(false)
            : null;
        // Still animating at the timeout: use the last observed frame.
        var settled = await WaitForGridStableAsync("filter.dialog.scroll_settle", profile, cancellationToken, timeout, burst ?? started).ConfigureAwait(false);
        return GridSignaturesDiffer(before, settled);
    }

    private async Task<int[]?> WaitForGridChangeAsync(
        string action,
        ScanProfile profile,
        int[] baseline,
        int timeoutMs,
        CancellationToken cancellationToken)
    {
        var waited = 0;
        var polls = 0;
        var watch = Stopwatch.StartNew();
        while (waited <= timeoutMs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            polls++;
            var current = CaptureGridSignature(profile);
            if (GridSignaturesDiffer(baseline, current))
            {
                RecordWait(action, watch.ElapsedMilliseconds, polls, timedOut: false);
                return current;
            }

            await _delay(PollMs, cancellationToken).ConfigureAwait(false);
            waited += PollMs;
        }

        RecordWait(action, watch.ElapsedMilliseconds, polls, timedOut: true);
        return null;
    }

    /// <summary>
    /// Polls the dialog grid signature until it stops changing (two equal consecutive captures)
    /// or <paramref name="timeoutMs"/> elapses, and returns the last observed signature.
    /// </summary>
    private async Task<int[]> WaitForGridStableAsync(
        string action,
        ScanProfile profile,
        CancellationToken cancellationToken,
        int? timeoutMs = null,
        int[]? initial = null)
    {
        var timeout = timeoutMs ?? ActionTimeoutMs(profile);
        var previous = initial ?? CaptureGridSignature(profile);
        var waited = 0;
        var polls = 0;
        var watch = Stopwatch.StartNew();
        while (waited < timeout)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await _delay(PollMs, cancellationToken).ConfigureAwait(false);
            waited += PollMs;
            polls++;
            var current = CaptureGridSignature(profile);
            if (!GridSignaturesDiffer(previous, current))
            {
                RecordWait(action, watch.ElapsedMilliseconds, polls, timedOut: false);
                return current;
            }

            previous = current;
        }

        RecordWait(action, watch.ElapsedMilliseconds, polls, timedOut: true);
        return previous;
    }

    /// <summary>Luminance samples over the set tile grid, used to detect dialog scroll motion.</summary>
    private int[] CaptureGridSignature(ScanProfile profile)
    {
        const int columns = 16;
        const int rows = 16;
        var dialog = profile.Filter!.SetDialog;
        using var frame = _device.CaptureRegion(dialog.GridRect);
        var width = frame.Width;
        var height = frame.Height;
        var signature = new int[columns * rows];
        for (var row = 0; row < rows; row++)
        {
            var y = (((row * 2) + 1) * height) / (rows * 2);
            for (var column = 0; column < columns; column++)
            {
                var x = (((column * 2) + 1) * width) / (columns * 2);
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
        var rowHeight = Math.Max(1, rowRect[3] - rowRect[1]);
        var rects = new int[requestedSets.Length][];
        var regions = new List<Rectangle>(requestedSets.Length);
        for (var index = 0; index < requestedSets.Length; index++)
        {
            var top = rowRect[1] + (index * drawer.SelectedRowPitch);
            rects[index] = [rowRect[0], top, rowRect[2], top + rowHeight];
            regions.Add(new Rectangle(rects[index][0], rects[index][1], rects[index][2] - rects[index][0], rowHeight));
        }

        // One capture and one recognition call for all requested rows per poll.
        using var frame = _device.Capture();
        if (!ProbeFrame.Full(frame, profile).HasContent())
        {
            return "The captured frame is blank; selected set rows cannot be verified.";
        }

        var blue = new double[rects.Length];
        for (var index = 0; index < rects.Length; index++)
        {
            blue[index] = FilterProbe.BlueFraction(frame, profile, rects[index]);
        }

        var texts = _device.Recognize(frame, regions);
        var remaining = new HashSet<string>(requestedSets, StringComparer.OrdinalIgnoreCase);
        string? error = null;
        for (var index = 0; index < requestedSets.Length; index++)
        {
            if (blue[index] < FilterProbe.SelectedRowMinimumBlueFraction)
            {
                error ??= $"Selected set row {index + 1} is not shown in the filter drawer.";
                continue;
            }

            var text = index < texts.Count ? texts[index] : string.Empty;
            var key = DriveDiscFilterMatcher.MatchSetName(_catalogs, text);
            if (key is null)
            {
                error ??= $"Selected set row {index + 1} could not be identified (OCR '{text}').";
                continue;
            }

            if (!remaining.Remove(key))
            {
                error ??= $"Selected set row {index + 1} shows unexpected or duplicate set {key}.";
            }
        }

        if (error is null && remaining.Count == 0)
        {
            return null;
        }

        error ??= $"Filter drawer is missing selected set(s): {string.Join(", ", remaining)}.";
        var blueText = string.Join(", ", blue.Select(fraction => fraction.ToString("F2", CultureInfo.InvariantCulture)));
        var ocrText = string.Join(" | ", texts.Select(text => string.IsNullOrWhiteSpace(text) ? "(empty)" : text));
        Log($"Selected-set row verification failed: {error} blue=[{blueText}] ocr=[{ocrText}].");
        return error;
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

    private bool ProbeDrawerEmpty(ScanProfile profile)
    {
        var drawer = profile.Filter!.Drawer;
        int[]? region = HasArea(drawer.SetSelectedRowsRect) ? drawer.SetSelectedRowsRect : null;
        foreach (var point in drawer.PartitionPoints)
        {
            var rect = FilterProbe.RectAround(point, FilterProbe.SelectedButtonHalfWidth, FilterProbe.SelectedButtonHalfHeight);
            region = region is null ? rect : UnionRects(region, rect);
        }

        using var frame = _device.CaptureRegion(region ?? drawer.SetSelectedRowsRect);
        if (!frame.HasContent())
        {
            return false;
        }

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

    private bool ProbeDialogEmpty(ScanProfile profile)
    {
        var dialog = profile.Filter!.SetDialog;
        int[]? region = null;
        for (var row = 0; row < dialog.VisibleRows; row++)
        {
            for (var column = 0; column < dialog.Columns; column++)
            {
                var rect = TileRect(CellTopLeft(dialog, row, column), dialog.SelectedMarkRectOffset);
                region = region is null ? rect : UnionRects(region, rect);
            }
        }

        if (region is null)
        {
            return true;
        }

        using var frame = _device.CaptureRegion(region);
        if (!frame.HasContent())
        {
            return false;
        }

        for (var row = 0; row < dialog.VisibleRows; row++)
        {
            for (var column = 0; column < dialog.Columns; column++)
            {
                var rect = TileRect(CellTopLeft(dialog, row, column), dialog.SelectedMarkRectOffset);
                if (FilterProbe.IsSetMarkSelected(frame, profile, rect))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static bool HasArea(int[] rect)
    {
        return rect.Length >= 4 && rect[2] > rect[0] && rect[3] > rect[1];
    }

    private static int[] UnionRects(int[] first, int[] second)
    {
        if (!HasArea(second))
        {
            return first;
        }

        if (!HasArea(first))
        {
            return second;
        }

        return
        [
            Math.Min(Math.Min(first[0], first[2]), Math.Min(second[0], second[2])),
            Math.Min(Math.Min(first[1], first[3]), Math.Min(second[1], second[3])),
            Math.Max(Math.Max(first[0], first[2]), Math.Max(second[0], second[2])),
            Math.Max(Math.Max(first[1], first[3]), Math.Max(second[1], second[3]))
        ];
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

    private bool? ProbeDrawerOpen(ScanProfile profile)
    {
        return ProbeRedButton(profile, profile.Filter!.Drawer.ClosePoint);
    }

    private bool? ProbeDialogOpen(ScanProfile profile)
    {
        return ProbeRedButton(profile, profile.Filter!.SetDialog.ClosePoint);
    }

    /// <summary>
    /// Probes the red close button. Returns null when the captured region has no content, so a
    /// blank frame never counts as either "open" or "closed".
    /// </summary>
    private bool? ProbeRedButton(ScanProfile profile, int[] point)
    {
        var rect = FilterProbe.RectAround(point, FilterProbe.CloseButtonHalfWidth, FilterProbe.CloseButtonHalfHeight);
        using var frame = _device.CaptureRegion(rect);
        if (!frame.HasContent())
        {
            return null;
        }

        return FilterProbe.IsRedButton(frame, profile, point);
    }

    private bool? ProbeFilterActive(ScanProfile profile)
    {
        var rect = profile.Filter!.Drawer.ActiveProbeRect;
        using var frame = _device.CaptureRegion(rect);
        if (!frame.HasContent())
        {
            return null;
        }

        return FilterProbe.IsFilterButtonActive(frame, profile, rect);
    }

    private bool ProbePartitionSelected(ScanProfile profile, int[] point)
    {
        var rect = FilterProbe.RectAround(point, FilterProbe.SelectedButtonHalfWidth, FilterProbe.SelectedButtonHalfHeight);
        using var frame = _device.CaptureRegion(rect);
        if (!frame.HasContent())
        {
            return false;
        }

        return FilterProbe.IsButtonSelected(frame, profile, point);
    }

    private bool ProbeTileMarked(ScanProfile profile, int[] tileTopLeft)
    {
        var rect = TileRect(tileTopLeft, profile.Filter!.SetDialog.SelectedMarkRectOffset);
        using var frame = _device.CaptureRegion(rect);
        if (!frame.HasContent())
        {
            return false;
        }

        return FilterProbe.IsSetMarkSelected(frame, profile, rect);
    }

    /// <summary>
    /// Clicks and immediately polls <paramref name="predicate"/> until it has matched
    /// <see cref="StableProbes"/> consecutive probes or the response timeout elapses. If the click
    /// was dropped (the state did not change), the click is re-sent up to
    /// <see cref="MaxClickAttempts"/> times. There is no leading settle sleep: the wait ends as
    /// soon as the UI reaches and holds the expected state.
    /// </summary>
    private async Task<bool> ClickAndWaitAsync(
        string action,
        Action click,
        Func<bool> predicate,
        ScanProfile profile,
        CancellationToken cancellationToken)
    {
        var responseTimeout = Math.Min(ActionTimeoutMs(profile), ClickResponseTimeoutMs);
        for (var attempt = 1; attempt <= MaxClickAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            click();
            if (await WaitUntilAsync(action, predicate, profile, cancellationToken, responseTimeout).ConfigureAwait(false))
            {
                return true;
            }

            if (attempt < MaxClickAttempts)
            {
                Log($"Filter action {action}: state change was not observed within {responseTimeout} ms; retrying the click.");
            }
        }

        return false;
    }

    private async Task<bool> WaitUntilAsync(
        string action,
        Func<bool> predicate,
        ScanProfile profile,
        CancellationToken cancellationToken,
        int? timeoutMs = null)
    {
        var timeout = timeoutMs ?? ActionTimeoutMs(profile);
        var waited = 0;
        var stable = 0;
        var polls = 0;
        var watch = Stopwatch.StartNew();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            polls++;
            if (predicate())
            {
                stable++;
                if (stable >= StableProbes)
                {
                    RecordWait(action, watch.ElapsedMilliseconds, polls, timedOut: false);
                    return true;
                }
            }
            else
            {
                stable = 0;
            }

            if (waited >= timeout)
            {
                RecordWait(action, watch.ElapsedMilliseconds, polls, timedOut: true);
                return false;
            }

            await _delay(PollMs, cancellationToken).ConfigureAwait(false);
            waited += PollMs;
        }
    }

    private void RecordWait(string action, long elapsedMs, int polls, bool timedOut)
    {
        _telemetry?.Record(action, elapsedMs, polls, timedOut);
    }

    private static int ActionTimeoutMs(ScanProfile profile)
    {
        return Math.Max(DialogTimeoutMs, Math.Max(DrawerTimeoutMs, profile.LoadTimeoutMs * 2));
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

        // Selecting all 6 partition buttons matches every disc, same as selecting none.
        if (result.Count >= 6)
        {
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

    public ProbeFrame CaptureRegion(int[] standardRect)
    {
        var client = _window.ClientScreenRect;
        var clientSize = client.Size;
        var standard = new Rectangle(0, 0, _profile.StandardScreen[0], _profile.StandardScreen[1]);
        var bounds = standardRect.Length >= 4
            ? Rectangle.FromLTRB(
                Math.Min(standardRect[0], standardRect[2]),
                Math.Min(standardRect[1], standardRect[3]),
                Math.Max(standardRect[0], standardRect[2]),
                Math.Max(standardRect[1], standardRect[3]))
            : standard;
        bounds = Rectangle.Intersect(bounds, standard);
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            bounds = new Rectangle(0, 0, 1, 1);
        }

        var relative = FilterProbe.ScaleRect(_profile, clientSize, bounds);
        var screenRect = new Rectangle(client.Left + relative.Left, client.Top + relative.Top, relative.Width, relative.Height);
        var bitmap = _window.Capture(screenRect);
        return new ProbeFrame(bitmap, relative, clientSize, _profile.StandardScreen);
    }

    public void Click(int[] standardPoint)
    {
        if (_profile.Rectangles.TryGetValue("agentGuidesButton", out var coords)
            && coords.Length >= 4
            && standardPoint.Length >= 2
            && standardPoint[0] >= coords[0] && standardPoint[0] <= coords[2]
            && standardPoint[1] >= coords[1] && standardPoint[1] <= coords[3]
            && IsAgentGuidesVisible())
        {
            throw new InvalidOperationException(
                $"Agent Guides button detected at ({standardPoint[0]},{standardPoint[1]}); refusing to click it.");
        }

        _window.LeftClick(ToScreenPoint(standardPoint), Math.Max(0, _profile.ClickDelayMs));
    }

    public bool IsAgentGuidesVisible()
    {
        if (!_profile.Rectangles.TryGetValue("agentGuidesButton", out var coords) || coords.Length < 4)
        {
            return false;
        }

        using var frame = Capture();
        if (!ProbeFrame.Full(frame, _profile).HasContent())
        {
            // A blank capture cannot prove Agent Guides is absent; fail closed.
            return true;
        }

        var rect = new Rectangle(coords[0], coords[1], coords[2] - coords[0], coords[3] - coords[1]);
        var pixelRect = FilterProbe.ScaleRect(_profile, frame.Size, rect);
        var results = _recognizer.Recognize(frame, new[] { pixelRect });
        var normalized = new string(
            string.Concat(results.Select(result => result.Text ?? string.Empty))
                .Where(char.IsLetter)
                .ToArray()).ToLowerInvariant();
        if (normalized.Contains("agent")
            && (normalized.Contains("guid") || normalized.Contains("guld")))
        {
            return true;
        }

        return false;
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
