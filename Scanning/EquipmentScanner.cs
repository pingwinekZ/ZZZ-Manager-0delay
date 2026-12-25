using System.Drawing;
using ZZZManager.Calibration;
using ZZZManager.Core;
using ZZZManager.Ocr;

namespace ZZZManager.Scanning;

/// <summary>Outcome of an /equip recognition scan (dry-run safe, no equip actions).</summary>
public enum EquipRecognitionResult
{
    None,
    Found,
    NotFound,
    OcrError,
    UiError,
}

/// <summary>Result of scanning the Equipment tab for a target disc.</summary>
public sealed record EquipRecognitionReport(
    EquipRecognitionResult Result,
    string? Message,
    ObservedDisc? Disc)
{
    public bool Found => Result == EquipRecognitionResult.Found;
}

/// <summary>Result of scanning an open agent slot list, plus whether a filter was left active.</summary>
public sealed record EquipListScanResult(EquipRecognitionReport Report, bool FilterActive);

/// <summary>
/// Verify-only Equipment tab scanner (M4 recognition). Navigates Details → Equipment, selects a
/// slot, pages the slot's disc list, reads each disc's detail panel via <see
/// cref="DiscPanelInterpreter"/>, and matches against a target <see cref="DiscDto"/> fingerprint.
/// No equip/unequip/replace actions are performed; fail closed on any unreadable panel or UI
/// change it cannot explain.
/// </summary>
public sealed class EquipmentScanner
{
    private const int MaxPages = 100;
    private const int MaxFilterApplyAttempts = 5;
    private const int MaxOpenAttempts = 4;
    private const int MaxTileClickAttempts = 2;

    private readonly GameWindow _window;
    private readonly ScanProfile _profile;
    private readonly GameCatalogs _catalogs;
    private readonly PaddleOcrRecognizer _recognizer;
    private readonly Action<string>? _log;
    private readonly DriveDiscFilterController? _filter;

    public EquipmentScanner(
        GameWindow window,
        ScanProfile profile,
        GameCatalogs catalogs,
        PaddleOcrRecognizer recognizer,
        Action<string>? log = null,
        DriveDiscFilterController? filter = null)
    {
        _window = window;
        _profile = profile;
        _catalogs = catalogs;
        _recognizer = recognizer;
        _log = log;
        _filter = filter;
    }

    /// <summary>Opt-in in-game set filter for the agent slot list (disabled by default until calibrated live).</summary>
    public bool UseInGameFilters { get; set; }

    /// <summary>
    /// Recognizes the target disc on the agent Equipment screen. When the in-game filter is enabled
    /// the target set filter is applied after the slot list opens and is cleared in a finally block
    /// unless <paramref name="keepFilterActive"/> is true (M5 equip execution keeps it active
    /// through Equip/Replace and clears it afterwards by calling the filter controller's ResetAsync).
    /// </summary>
    public async Task<EquipRecognitionReport> ScanForDiscAsync(
        string agentKey,
        DiscDto target,
        int slotNumber,
        CancellationToken cancellationToken,
        bool keepFilterActive = false)
    {
        _log?.Invoke($"equip-recognize: agent={agentKey} slot={slotNumber} target={target.SetKey}[{target.SlotKey}] {target.Rarity} Lv.{target.Level} {target.MainStatKey}");

        // 1. Confirm we are on the expected agent by OCR'ing the name header.
        using var frame0 = _window.CaptureFrame(_window.ClientScreenRect);
        using var bitmap0 = frame0.ToBitmap();
        var headerRect = ScaleRectangle(_profile.Rectangle("agentNameHeader"), bitmap0.Size);
        var nameResult = AgentNameRecognizer.Recognize(bitmap0, headerRect, _catalogs, _recognizer);
        if (!nameResult.Recognized)
        {
            return new EquipRecognitionReport(EquipRecognitionResult.UiError,
                $"agent name not readable on current screen: {nameResult.Problem}", null);
        }
        if (!string.Equals(nameResult.AgentKey, agentKey, StringComparison.OrdinalIgnoreCase))
        {
            return new EquipRecognitionReport(EquipRecognitionResult.UiError,
                $"expected agent {agentKey}, screen shows {nameResult.AgentKey}", null);
        }

        // 2. Open the Equipment tab.
        if (!_profile.Points.TryGetValue("equipmentTab", out var tabPoint) || tabPoint.Length != 2)
        {
            return new EquipRecognitionReport(EquipRecognitionResult.UiError,
                "profile is missing equipmentTab point", null);
        }
        var tabChanged = false;
        for (var attempt = 0; attempt < MaxOpenAttempts && !tabChanged; attempt++)
        {
            if (attempt > 0)
            {
                _log?.Invoke($"equip-recognize: Equipment tab did not open, retrying click ({attempt + 1}/{MaxOpenAttempts})");
                await Task.Delay(200, cancellationToken).ConfigureAwait(false);
            }

            _log?.Invoke("equip-recognize: clicking Equipment tab");
            tabChanged = await UiPanelWaits.ClickAndWaitForPanelChangeAsync(
                _window, _profile, ToScreenPoint(tabPoint), UiPanelWaits.EquipmentTabProbe, cancellationToken);
        }
        if (!tabChanged)
        {
            return new EquipRecognitionReport(EquipRecognitionResult.UiError,
                $"Equipment tab did not open after {MaxOpenAttempts} attempts (panel did not change)", null);
        }

        // 3. Select the target slot. Entering the Equipment tab does not show the disc list by
        //    itself: a disc slot must be clicked first to open the list on the left.
        var slotKey = $"discSlot{slotNumber}";
        if (!_profile.Points.TryGetValue(slotKey, out var slotPoint) || slotPoint.Length != 2)
        {
            return new EquipRecognitionReport(EquipRecognitionResult.UiError,
                $"profile is missing {slotKey} point", null);
        }
        if (!_profile.Rectangles.TryGetValue("discGridRect", out var gridCoords) || gridCoords.Length != 4)
        {
            return new EquipRecognitionReport(EquipRecognitionResult.UiError,
                "profile is missing discGridRect rectangle", null);
        }
        var gridProbe = Rectangle.FromLTRB(gridCoords[0], gridCoords[1], gridCoords[2], gridCoords[3]);
        var listOpened = false;
        for (var attempt = 0; attempt < MaxOpenAttempts && !listOpened; attempt++)
        {
            if (attempt > 0)
            {
                _log?.Invoke($"equip-recognize: slot {slotNumber} disc list still closed, retrying slot click ({attempt + 1}/{MaxOpenAttempts})");
                await Task.Delay(300, cancellationToken).ConfigureAwait(false);
            }

            _log?.Invoke($"equip-recognize: clicking slot {slotNumber}");
            listOpened = await UiPanelWaits.ClickAndWaitForPanelChangeAsync(
                _window, _profile, ToScreenPoint(slotPoint), gridProbe, cancellationToken);
        }
        if (!listOpened)
        {
            return new EquipRecognitionReport(EquipRecognitionResult.UiError,
                $"slot {slotNumber} disc list did not open after {MaxOpenAttempts} attempts", null);
        }
        _log?.Invoke($"equip-recognize: slot {slotNumber} disc list opened");

        // 4-5. Optional filter and list scan (shared with M5 equip execution).
        var scan = await FindDiscInOpenSlotListAsync(
            target,
            slotNumber,
            applyFilter: UseInGameFilters && _filter is not null,
            keepFilterActive,
            cancellationToken).ConfigureAwait(false);
        return scan.Report;
    }

    /// <summary>
    /// Scans the already-open agent slot list for the target disc. Used by both M4 recognition and
    /// M5 equip execution. When a filter is applied and the target is found with
    /// <paramref name="keepFilterActive"/> set, the filter stays active and the caller must reset it
    /// (the returned result has <see cref="EquipListScanResult.FilterActive"/> true). In every
    /// other case the filter is reset here.
    /// </summary>
    public async Task<EquipListScanResult> FindDiscInOpenSlotListAsync(
        DiscDto target,
        int slotNumber,
        bool applyFilter,
        bool keepFilterActive,
        CancellationToken cancellationToken,
        Func<DiscDto, ObservedDisc, bool>? matcher = null,
        Func<ObservedDisc, CancellationToken, Task<bool>>? confirm = null)
    {
        var filterActive = false;
        var leaveActive = false;
        try
        {
            if (applyFilter && _filter is not null)
            {
                var request = DriveDiscFilterPlanner.ForAgentSet(target.SetKey);
                FilterApplyResult applied = FilterApplyResult.Failed("not attempted", false);
                for (var attempt = 1; attempt <= MaxFilterApplyAttempts; attempt++)
                {
                    applied = await _filter.ApplyAsync(FilterContext.Agent, request.Sets, request.Partitions, cancellationToken)
                        .ConfigureAwait(false);
                    if (applied.Applied)
                    {
                        filterActive = true;
                        break;
                    }

                    if (attempt < MaxFilterApplyAttempts)
                    {
                        _log?.Invoke($"equip-recognize: set filter apply failed ({applied.Message}); retrying ({attempt}/{MaxFilterApplyAttempts})");
                    }
                }

                if (!filterActive)
                {
                    // Never scan the full unfiltered slot list as a fallback.
                    return new EquipListScanResult(
                        new EquipRecognitionReport(EquipRecognitionResult.UiError,
                            $"set filter could not be applied after {MaxFilterApplyAttempts} attempt(s): {applied.Message}", null),
                        false);
                }
            }

            var report = await ScanDiscPagesAsync(target, slotNumber, matcher, confirm, cancellationToken).ConfigureAwait(false);
            if (report.Found && filterActive && keepFilterActive)
            {
                leaveActive = true;
                return new EquipListScanResult(report, true);
            }

            return new EquipListScanResult(report, false);
        }
        finally
        {
            if (filterActive && !leaveActive && _filter is not null)
            {
                await _filter.ResetAsync(FilterContext.Agent, CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    private async Task<EquipRecognitionReport> ScanDiscPagesAsync(
        DiscDto target,
        int slotNumber,
        Func<DiscDto, ObservedDisc, bool>? matcher,
        Func<ObservedDisc, CancellationToken, Task<bool>>? confirm,
        CancellationToken cancellationToken)
    {
        // The slot list opens with one disc already selected (the equipped disc on the agent
        // Equipment screen). Read that detail panel first so no tile click is needed when it is
        // the target; clicking the already-selected tile never changes the panel.
        var preselected = await TryMatchDetailPanelAsync(target, slotNumber, matcher, confirm, cancellationToken).ConfigureAwait(false);
        if (preselected is not null)
        {
            return new EquipRecognitionReport(EquipRecognitionResult.Found,
                $"disc found on page 0: {preselected.SetKey}[{preselected.SlotKey}]", preselected);
        }

        var gridCoords = _profile.Rectangles["discGridRect"];
        var gridStandard = Rectangle.FromLTRB(gridCoords[0], gridCoords[1], gridCoords[2], gridCoords[3]);
        var rows = Math.Max(1, _profile.VisibleRows);
        var wheelArea = _profile.Points.TryGetValue("listWheelArea", out var wheelAreaPoint)
            && wheelAreaPoint.Length == 2
            ? wheelAreaPoint
            : new[] { gridCoords[0] + (gridCoords[2] - gridCoords[0]) / 2, gridCoords[1] + (gridCoords[3] - gridCoords[1]) / 2 };
        var wheelScreen = ToScreenPoint(wheelArea);

        for (var page = 0; page < MaxPages; page++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            using var frame = _window.CaptureFrame(_window.ClientScreenRect);
            using var bitmap = frame.ToBitmap();

            // OCR every visible disc tile in the grid: click each tile center, read its detail
            // panel, and match against the target fingerprint.
            var found = await ScanTilesOnPageAsync(bitmap, target, slotNumber, matcher, confirm, cancellationToken).ConfigureAwait(false);
            if (found is { } disc)
            {
                return new EquipRecognitionReport(EquipRecognitionResult.Found,
                    $"disc found on page {page}: {disc.SetKey}[{disc.SlotKey}]", disc);
            }

            if (page + 1 >= MaxPages)
            {
                break;
            }

            // The agent Equipment disc list has no game auto-scroll: one notch scrolls one row.
            // Advance one full page (5 rows => 5 notches) and stop when the list stops moving.
            var moved = await UiPanelWaits.ScrollListByNotchesAsync(
                _window, _profile, wheelScreen, gridStandard, rows, cancellationToken).ConfigureAwait(false);
            if (!moved)
            {
                return new EquipRecognitionReport(EquipRecognitionResult.NotFound,
                    $"disc not found after {page + 1} page(s) (reached end of disc list)", null);
            }
        }

        return new EquipRecognitionReport(EquipRecognitionResult.NotFound,
            $"disc not found after {MaxPages} page(s)", null);
    }

    private async Task<ObservedDisc?> ScanTilesOnPageAsync(
        Bitmap pageFrame,
        DiscDto target,
        int slotNumber,
        Func<DiscDto, ObservedDisc, bool>? matcher,
        Func<ObservedDisc, CancellationToken, Task<bool>>? confirm,
        CancellationToken cancellationToken)
    {
        var columns = Math.Max(1, _profile.VisibleColumns);
        var rows = Math.Max(1, _profile.VisibleRows);

        for (var row = 0; row < rows; row++)
        {
            for (var col = 0; col < columns; col++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                // A short filtered list leaves empty grid cells. Clicking a blank tile would read
                // the stale previous preview, so empty cells are skipped before any click.
                if (_profile.Points.ContainsKey("driveDiscOffset")
                    && _profile.Points.ContainsKey("driveDiscStep")
                    && !FilterProbe.IsCellOccupied(pageFrame, _profile, row, col))
                {
                    continue;
                }

                // Use the calibrated cell centers (same geometry as the occupancy probe) rather
                // than dividing the grid bounding box: the row gap/level label makes the box
                // divisions drift toward the bottom edge of each tile.
                var screenTile = ToScreenPoint(FilterProbe.CellCenter(_profile, row, col));
                var changed = false;
                for (var clickAttempt = 1; clickAttempt <= MaxTileClickAttempts; clickAttempt++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    changed = await UiPanelWaits.ClickAndWaitForPanelChangeAsync(
                        _window, _profile, screenTile, UiPanelWaits.DetailPanelProbe, cancellationToken).ConfigureAwait(false);
                    if (changed)
                    {
                        break;
                    }

                    if (clickAttempt < MaxTileClickAttempts)
                    {
                        _log?.Invoke($"equip-recognize: tile row {row} col {col} click did not change the detail panel; retrying ({clickAttempt + 1}/{MaxTileClickAttempts})");
                        await Task.Delay(Math.Max(60, _profile.ClickDelayMs), cancellationToken).ConfigureAwait(false);
                    }
                }

                if (!changed)
                {
                    // The tile may already be the selected one (the panel is then current), or the
                    // click was dropped. Read the panel anyway so an already-selected disc is still
                    // recognized.
                    _log?.Invoke($"equip-recognize: tile row {row} col {col} detail panel unchanged after click; reading it");
                }

                var matched = await TryMatchDetailPanelAsync(target, slotNumber, matcher, confirm, cancellationToken).ConfigureAwait(false);
                if (matched is not null)
                {
                    return matched;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Reads the selected-disc detail panel and returns the disc when it matches the target and
    /// the optional confirm step accepts it. Retries the OCR while the panel does not parse into
    /// a disc (for example while it is still refreshing).
    /// </summary>
    private async Task<ObservedDisc?> TryMatchDetailPanelAsync(
        DiscDto target,
        int slotNumber,
        Func<DiscDto, ObservedDisc, bool>? matcher,
        Func<ObservedDisc, CancellationToken, Task<bool>>? confirm,
        CancellationToken cancellationToken)
    {
        for (var readAttempt = 1; readAttempt <= 4; readAttempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (readAttempt > 1)
            {
                await Task.Delay(80, cancellationToken).ConfigureAwait(false);
            }

            using var detailFrame = _window.CaptureFrame(_window.ClientScreenRect);
            using var detailBitmap = detailFrame.ToBitmap();
            var readings = CaptureInspector.RecognizeProfileRois(
                detailBitmap, _profile, _recognizer,
                new[] { "name", "level", "mainStat", "mainStatValue",
                    "subStat1", "subStatValue1", "subStat2", "subStatValue2",
                    "subStat3", "subStatValue3", "subStat4", "subStatValue4" });
            var texts = readings.ToDictionary(r => r.Key, r => r.Text, StringComparer.Ordinal);
            var state = DiscStateProbe.Read(detailBitmap, _profile);
            var panel = DiscPanelText.ParsePanel(key => texts.GetValueOrDefault(key));
            var interpretation = DiscPanelInterpreter.Interpret(_catalogs, panel, state.Rarity, slotNumber);
            if (interpretation.Disc is not { } observed)
            {
                continue;
            }

            if (!(matcher ?? DiscMatcher.Matches)(target, observed))
            {
                return null;
            }

            // An optional confirm step can reject a match (for example a disc that is not the
            // equipped one); the scan then continues with the next tile.
            if (confirm is not null && !await confirm(observed, cancellationToken).ConfigureAwait(false))
            {
                return null;
            }

            return observed;
        }

        return null;
    }

    private Point ToScreenPoint(int[] profilePoint)
    {
        var client = _window.ClientScreenRect;
        var x = (int)Math.Round(profilePoint[0] * client.Width / (double)_profile.StandardScreen[0]);
        var y = (int)Math.Round(profilePoint[1] * client.Height / (double)_profile.StandardScreen[1]);
        return new Point(
            Math.Clamp(client.X + x, client.X, client.Right - 1),
            Math.Clamp(client.Y + y, client.Y, client.Bottom - 1));
    }

    private static Rectangle ScaleRectangle(RectangleF normalized, Size imageSize)
    {
        var x = (int)Math.Round(normalized.X * imageSize.Width);
        var y = (int)Math.Round(normalized.Y * imageSize.Height);
        var width = Math.Max(1, (int)Math.Round(normalized.Width * imageSize.Width));
        var height = Math.Max(1, (int)Math.Round(normalized.Height * imageSize.Height));
        return new Rectangle(x, y, width, height);
    }
}
