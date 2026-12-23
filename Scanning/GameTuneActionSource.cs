using System.Drawing;
using ZZZManager.Calibration;
using ZZZManager.Core;
using ZZZManager.Ocr;

namespace ZZZManager.Scanning;

/// <summary>
/// Live <see cref="ITuneActionSource"/> for Drive Disc Customization (tuning). Reuses the game
/// screen navigator for the base screens, reads the tuning screens with PP-OCRv5 and clicks only
/// calibrated profile controls. Every step re-reads the screen and fails closed on a mismatch.
/// </summary>
public sealed class GameTuneActionSource : ITuneActionSource, IDisposable
{
    private const int MaxNavigationAttempts = 26;
    private const int MaxDialogPages = 14;
    private const double SelectedBlueThreshold = 0.30;

    // After the Tuning Results screen appears, the in-game result animation keeps Return and
    // Tune Again inactive for about 2 seconds; clicks sent earlier are ignored.
    private const int ResultsButtonsEnableDelayMs = 2400;

    private sealed record VisibleTile(int Row, int Column, int[] TopLeft, string? SetKey, string RawText);

    private sealed record GridCell(int Index, int Row, int Column, int[] Rect, string RawText, string? Key, double Blue);

    private readonly ScanOptions _options;
    private readonly GameCatalogs _catalogs;
    private readonly Action<string>? _log;
    private readonly object _gate = new();
    private GameWindow? _window;
    private PaddleOcrRecognizer? _recognizer;
    private ScanProfile? _profile;
    private GameFilterDevice? _device;
    private GameScreenNavigator? _navigator;
    private bool _disposed;

    public GameTuneActionSource(ScanOptions options, GameCatalogs catalogs, Action<string>? log = null)
    {
        _options = options;
        _catalogs = catalogs;
        _log = log;
    }

    public async Task<TuneScreenKind> DetectScreenAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureInit();
        var tune = Tune;
        using (var frame = _device!.Capture())
        {
            var rects = new List<Rectangle>
            {
                Rect(tune.Results.Title),
                Rect(tune.Results.SkipRect),
                Rect(tune.TrackDialog.Title),
                Rect(tune.Stats.Title),
            };
            var hasConfirm = tune.Confirm.Title.Length >= 4;
            if (hasConfirm)
            {
                rects.Add(Rect(tune.Confirm.Title));
            }

            var texts = _device.Recognize(frame, rects);
            if (texts.Count >= 4)
            {
                if (TuneUiText.LooksLikeTuningResults(texts[0]))
                {
                    return TuneScreenKind.TuneResults;
                }

                if (TuneUiText.LooksLikeSkip(texts[1]))
                {
                    return TuneScreenKind.TuneAnimation;
                }

                if (TuneUiText.LooksLikeTrackSettings(texts[2]))
                {
                    return TuneScreenKind.TrackSettings;
                }

                if (TuneUiText.LooksLikeStatsSelection(texts[3]))
                {
                    return TuneScreenKind.StatsSelection;
                }
            }

            if (hasConfirm && texts.Count > 4 && TuneUiText.LooksLikeMainStatConfirm(texts[4]))
            {
                return TuneScreenKind.TuneConfirm;
            }

            var mainText = RecognizeMultilineText(frame, tune.MainTitle);
            var descText = tune.PartitionDescription.Length >= 4
                ? RecognizeMultilineText(frame, tune.PartitionDescription)
                : string.Empty;
            if (TuneUiText.LooksLikeCustomizationMain(mainText)
                || TuneUiText.LooksLikeCustomizationMain(descText))
            {
                return TuneScreenKind.CustomizationMain;
            }
        }

        var baseState = await _navigator!.DetectAsync(cancellationToken).ConfigureAwait(false);
        return baseState.Kind switch
        {
            GameScreenKind.InGame => TuneScreenKind.InGame,
            GameScreenKind.Storage => TuneScreenKind.Storage,
            GameScreenKind.CharacterMenu => TuneScreenKind.CharacterMenu,
            GameScreenKind.AgentDetails => TuneScreenKind.AgentDetails,
            GameScreenKind.EquipmentOverview => TuneScreenKind.EquipmentOverview,
            GameScreenKind.SlotList => TuneScreenKind.SlotList,
            _ => TuneScreenKind.Unknown,
        };
    }

    public async Task<TuneStepResult> EnsureCustomizationMainAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureInit();
        var tune = Tune;
        var profile = GetProfile();
        EnsureGameForeground();

        var unknownReads = 0;
        for (var attempt = 0; attempt < MaxNavigationAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var kind = await DetectScreenAsync(cancellationToken).ConfigureAwait(false);
            switch (kind)
            {
                case TuneScreenKind.CustomizationMain:
                    return TuneStepResult.Success();
                case TuneScreenKind.TuneResults:
                    Log("tune: leaving Tuning Results (Return)");
                    var leave = await ClickReturnButtonAsync(cancellationToken).ConfigureAwait(false);
                    if (!leave.Ok)
                    {
                        return leave;
                    }

                    await DelayAsync(750, cancellationToken).ConfigureAwait(false);
                    unknownReads = 0;
                    break;
                case TuneScreenKind.TuneAnimation:
                    Log("tune: clicking Skip on the tuning animation");
                    await ClickRectCenterAsync(tune.Results.SkipRect, cancellationToken).ConfigureAwait(false);
                    await DelayAsync(500, cancellationToken).ConfigureAwait(false);
                    unknownReads = 0;
                    break;
                case TuneScreenKind.StatsSelection:
                    Log("tune: leaving Stats Selection (Cancel)");
                    await ClickPointAsync(tune.Stats.CancelPoint, cancellationToken).ConfigureAwait(false);
                    await DelayAsync(600, cancellationToken).ConfigureAwait(false);
                    unknownReads = 0;
                    break;
                case TuneScreenKind.TuneConfirm:
                    if (tune.Confirm.CancelButtonRect.Length < 4)
                    {
                        return TuneStepResult.UiError("profile is missing the tune confirmation cancel button.");
                    }

                    Log("tune: leaving the main stat confirmation prompt (Cancel)");
                    await ClickRectCenterAsync(tune.Confirm.CancelButtonRect, cancellationToken).ConfigureAwait(false);
                    await DelayAsync(650, cancellationToken).ConfigureAwait(false);
                    unknownReads = 0;
                    break;
                case TuneScreenKind.TrackSettings:
                    Log("tune: closing Track Settings");
                    await ClickPointAsync(tune.TrackDialog.ClosePoint, cancellationToken).ConfigureAwait(false);
                    await DelayAsync(600, cancellationToken).ConfigureAwait(false);
                    unknownReads = 0;
                    break;
                case TuneScreenKind.SlotList:
                    Log("tune: clicking Drive Disc Customization on the equipment slot list");
                    await ClickPointAsync(tune.CustomizationButton, cancellationToken).ConfigureAwait(false);
                    await DelayAsync(800, cancellationToken).ConfigureAwait(false);
                    unknownReads = 0;
                    break;
                case TuneScreenKind.EquipmentOverview:
                    Log("tune: opening the slot list from the Equipment overview");
                    await ClickProfilePointAsync(profile, "discSlot1", cancellationToken).ConfigureAwait(false);
                    await DelayAsync(800, cancellationToken).ConfigureAwait(false);
                    unknownReads = 0;
                    break;
                case TuneScreenKind.AgentDetails:
                    Log("tune: clicking the Equipment tab");
                    await ClickProfilePointAsync(profile, "equipmentTab", cancellationToken).ConfigureAwait(false);
                    await DelayAsync(900, cancellationToken).ConfigureAwait(false);
                    unknownReads = 0;
                    break;
                case TuneScreenKind.CharacterMenu:
                    Log("tune: clicking Base on the character menu");
                    await ClickProfilePointAsync(profile, "characterMenuBaseButton", cancellationToken).ConfigureAwait(false);
                    await DelayAsync(800, cancellationToken).ConfigureAwait(false);
                    unknownReads = 0;
                    break;
                case TuneScreenKind.InGame:
                    Log("tune: pressing C to open the character screen");
                    _window!.PressKey('C');
                    await DelayAsync(800, cancellationToken).ConfigureAwait(false);
                    unknownReads = 0;
                    break;
                case TuneScreenKind.Storage:
                    Log("tune: leaving Drive Disc storage (ESC)");
                    _window!.PressEscape();
                    await DelayAsync(600, cancellationToken).ConfigureAwait(false);
                    unknownReads = 0;
                    break;
                default:
                    unknownReads++;
                    if (unknownReads >= 5)
                    {
                        return TuneStepResult.UiError(
                            "current screen was not recognized (open the game and retry; no input was sent).");
                    }

                    await DelayAsync(400, cancellationToken).ConfigureAwait(false);
                    break;
            }
        }

        return TuneStepResult.UiError("could not reach Drive Disc Customization (the customization screen was not detected).");
    }

    public Task<string?> ReadCurrentSetAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureInit();
        var tune = Tune;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            using var frame = _device!.Capture();
            var key = RecognizeSetName(frame, tune.SetName);
            if (key is not null)
            {
                return Task.FromResult<string?>(key);
            }
        }

        return Task.FromResult<string?>(null);
    }

    public async Task<TuneStepResult> SelectPartitionAsync(int slotNumber, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureInit();
        var tune = Tune;
        if (slotNumber == 0)
        {
            for (var attempt = 0; attempt < 2; attempt++)
            {
                var text = await ReadPartitionTextAsync(cancellationToken).ConfigureAwait(false);
                if (TuneUiText.IsRandomPartition(text))
                {
                    Log("tune: random partition is already selected");
                    return TuneStepResult.Success();
                }

                if (tune.SlotPoints.Count == 0)
                {
                    return TuneStepResult.UiError("profile is missing tune partition slot points.");
                }

                // Clicking a selected slot clears it back to random; clicking an unselected slot
                // selects it, so two clicks on slot 1 always land on the random partition.
                await ClickPointAsync(tune.SlotPoints[0], cancellationToken).ConfigureAwait(false);
                await DelayAsync(450, cancellationToken).ConfigureAwait(false);
                text = await ReadPartitionTextAsync(cancellationToken).ConfigureAwait(false);
                if (TuneUiText.IsRandomPartition(text))
                {
                    Log("tune: random partition selected");
                    return TuneStepResult.Success();
                }

                await ClickPointAsync(tune.SlotPoints[0], cancellationToken).ConfigureAwait(false);
                await DelayAsync(450, cancellationToken).ConfigureAwait(false);
                text = await ReadPartitionTextAsync(cancellationToken).ConfigureAwait(false);
                if (TuneUiText.IsRandomPartition(text))
                {
                    Log("tune: random partition selected");
                    return TuneStepResult.Success();
                }
            }

            return TuneStepResult.UiError("could not reset the partition to random.");
        }

        if (slotNumber is < 1 or > 6 || slotNumber > tune.SlotPoints.Count)
        {
            return TuneStepResult.UiError($"profile is missing the tune partition {slotNumber} slot point.");
        }

        var point = tune.SlotPoints[slotNumber - 1];
        for (var attempt = 0; attempt < 2; attempt++)
        {
            await ClickPointAsync(point, cancellationToken).ConfigureAwait(false);
            await DelayAsync(450, cancellationToken).ConfigureAwait(false);
            var text = await ReadPartitionTextAsync(cancellationToken).ConfigureAwait(false);
            if (TuneUiText.IsRandomPartition(text))
            {
                // The slot was already selected and the click deselected it: click again.
                await ClickPointAsync(point, cancellationToken).ConfigureAwait(false);
                await DelayAsync(450, cancellationToken).ConfigureAwait(false);
                text = await ReadPartitionTextAsync(cancellationToken).ConfigureAwait(false);
            }

            if (string.IsNullOrWhiteSpace(text) || !TuneUiText.LooksLikePartitionDescription(text))
            {
                return TuneStepResult.OcrError("partition description could not be read after the slot click.");
            }

            if (!TuneUiText.IsRandomPartition(text))
            {
                Log($"tune: partition {slotNumber} selected (screen text: '{text}')");
                return TuneStepResult.Success();
            }
        }

        return TuneStepResult.UiError($"partition {slotNumber} selection could not be verified (the screen still shows random).");
    }

    public async Task<TuneStepResult> SelectSetAsync(string setKey, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureInit();
        var tune = Tune;
        var dialog = tune.TrackDialog;
        await ClickRectCenterAsync(tune.TrackSettingsButton, cancellationToken).ConfigureAwait(false);
        await DelayAsync(650, cancellationToken).ConfigureAwait(false);
        if (!await WaitForScreenKindAsync(TuneScreenKind.TrackSettings, 2500, cancellationToken).ConfigureAwait(false))
        {
            var kind = await DetectScreenAsync(cancellationToken).ConfigureAwait(false);
            return TuneStepResult.UiError($"Track Settings dialog did not open after the click (screen: {kind}).");
        }

        var gridCenter = dialog.GridCenter.Length >= 2 ? dialog.GridCenter : Center(dialog.GridRect);
        for (var page = 0; page < MaxDialogPages; page++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var tiles = ReadVisibleTiles();
            var pageNames = tiles.Count == 0
                ? "(no set names read)"
                : string.Join(", ", tiles.Select(tile => tile.SetKey ?? $"?{tile.RawText}"));
            Log($"tune: Track Settings page {page + 1}: {pageNames}");
            foreach (var tile in tiles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!string.Equals(tile.SetKey, setKey, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var center = new[]
                {
                    tile.TopLeft[0] + (dialog.CellWidth / 2),
                    tile.TopLeft[1] + (dialog.CellHeight / 2),
                };
                await ClickPointAsync(center, cancellationToken).ConfigureAwait(false);
                await DelayAsync(700, cancellationToken).ConfigureAwait(false);
                var buttonText = await OcrRegionAsync(dialog.ConfirmRect, 2, cancellationToken).ConfigureAwait(false);
                var button = TuneUiText.ParseTrackDialogButton(buttonText);
                if (button == TrackDialogButton.Unknown)
                {
                    return TuneStepResult.UiError($"Track Settings button label could not be read ('{buttonText}').");
                }

                // The dialog button needs hover time, and a click can be dropped; click it
                // again when the dialog is still open and the button label is still readable.
                var closed = false;
                for (var confirmAttempt = 0; confirmAttempt < 2 && !closed; confirmAttempt++)
                {
                    await ClickRectCenterAsync(dialog.ConfirmRect, cancellationToken).ConfigureAwait(false);
                    await DelayAsync(800, cancellationToken).ConfigureAwait(false);
                    closed = await WaitForScreenKindAsync(TuneScreenKind.CustomizationMain, 2500, cancellationToken).ConfigureAwait(false);
                    if (!closed)
                    {
                        var stillKind = await DetectScreenAsync(cancellationToken).ConfigureAwait(false);
                        if (stillKind != TuneScreenKind.TrackSettings)
                        {
                            return TuneStepResult.UiError($"Track Settings dialog did not close after {button} (screen: {stillKind}).");
                        }

                        var stillText = await OcrRegionAsync(dialog.ConfirmRect, 1, cancellationToken).ConfigureAwait(false);
                        Log($"tune: Track Settings still open after {button} click {confirmAttempt + 1} (button text '{stillText}'); clicking again");
                    }
                }

                if (!closed)
                {
                    var kind = await DetectScreenAsync(cancellationToken).ConfigureAwait(false);
                    return TuneStepResult.UiError($"Track Settings dialog did not close after clicking {button} twice (screen: {kind}).");
                }

                var verified = await ReadCurrentSetAsync(cancellationToken).ConfigureAwait(false);
                if (string.Equals(verified, setKey, StringComparison.OrdinalIgnoreCase))
                {
                    Log($"tune: orientation set {setKey} selected");
                    return TuneStepResult.Success();
                }

                return button == TrackDialogButton.Cancel
                    ? TuneStepResult.UiError(
                        $"set {setKey} was not applied (the Track Settings button read Cancel; current orientation '{verified ?? "unreadable"}').")
                    : TuneStepResult.UiError(
                        $"orientation set did not change to {setKey} (current '{verified ?? "unreadable"}').");
            }

            var before = CaptureGridSignature(dialog.GridRect);
            var moved = await ScrollGridAndWaitAsync(gridCenter, Math.Max(1, dialog.VisibleRows), before, cancellationToken)
                .ConfigureAwait(false);
            if (!moved)
            {
                moved = await ScrollGridAndWaitAsync(gridCenter, Math.Max(1, dialog.VisibleRows), before, cancellationToken)
                    .ConfigureAwait(false);
            }

            if (!moved)
            {
                Log($"tune: Track Settings reached the bottom after {page + 1} page(s).");
                break;
            }
        }

        return TuneStepResult.OcrError($"set {setKey} was not found in the Track Settings dialog.");
    }

    public async Task<TuneStepResult> OpenStatsSelectionAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureInit();
        await ClickRectCenterAsync(Tune.OrientationButton, cancellationToken).ConfigureAwait(false);
        await DelayAsync(650, cancellationToken).ConfigureAwait(false);
        if (!await WaitForScreenKindAsync(TuneScreenKind.StatsSelection, 3000, cancellationToken).ConfigureAwait(false))
        {
            var kind = await DetectScreenAsync(cancellationToken).ConfigureAwait(false);
            return TuneStepResult.UiError($"Stats Selection screen did not open after clicking Orientation (screen: {kind}).");
        }

        return TuneStepResult.Success();
    }

    public async Task<TuneStepResult> SelectMainStatAsync(string mainStatKey, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureInit();
        var stats = Tune.Stats;
        var cells = BuildGridCells(
            stats.MainFirstCellCenter,
            stats.MainColumns,
            stats.MainRows,
            stats.MainCellWidth,
            stats.MainCellHeight,
            stats.MainColumnPitch,
            stats.MainRowPitch);
        if (cells.Count == 0)
        {
            return TuneStepResult.UiError("profile is missing the tune main stat grid geometry.");
        }

        using var frame = _device!.Capture();
        var texts = ReadGridCellTexts(frame, cells);
        var target = -1;
        var rawReads = new List<string>();
        for (var i = 0; i < cells.Count && i < texts.Count; i++)
        {
            var text = texts[i] ?? string.Empty;
            var key = TuneUiText.MatchStatKey(_catalogs, text);
            if (text.Trim().Length > 0)
            {
                rawReads.Add(key ?? $"?{text.Trim()}");
            }

            if (string.Equals(key, mainStatKey, StringComparison.OrdinalIgnoreCase))
            {
                target = i;
            }
        }

        if (target < 0)
        {
            return TuneStepResult.OcrError(
                $"main stat '{mainStatKey}' was not found on the Stats Selection screen (cells: {string.Join(", ", rawReads)}).");
        }

        var targetRect = cells[target];
        if (BlueFraction(frame, targetRect) >= SelectedBlueThreshold)
        {
            Log($"tune: main stat {mainStatKey} is already selected");
            return TuneStepResult.Success();
        }

        for (var attempt = 0; attempt < 2; attempt++)
        {
            await ClickRectCenterAsync(targetRect, cancellationToken).ConfigureAwait(false);
            await DelayAsync(350, cancellationToken).ConfigureAwait(false);
            using var check = _device.Capture();
            if (BlueFraction(check, targetRect) >= SelectedBlueThreshold)
            {
                Log($"tune: main stat {mainStatKey} selected");
                return TuneStepResult.Success();
            }
        }

        return TuneStepResult.UiError($"main stat {mainStatKey} click did not show the selected highlight.");
    }

    public async Task<TuneStepResult> SetSubstatsAsync(IReadOnlyList<string> substatKeys, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureInit();
        var stats = Tune.Stats;
        var desired = substatKeys
            .Select(key => (key ?? string.Empty).Trim())
            .Where(key => key.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (desired.Count > 2)
        {
            return TuneStepResult.UiError($"at most 2 substats can be selected (got {desired.Count}).");
        }

        var cells = BuildGridCells(
            stats.SubFirstCellCenter,
            stats.SubColumns,
            stats.SubRows,
            stats.SubCellWidth,
            stats.SubCellHeight,
            stats.SubColumnPitch,
            stats.SubRowPitch);
        if (cells.Count == 0)
        {
            return TuneStepResult.UiError("profile is missing the tune substat grid geometry.");
        }

        var read = ReadGridCells(cells);
        var byKey = new Dictionary<string, GridCell>(StringComparer.OrdinalIgnoreCase);
        foreach (var cell in read)
        {
            if (cell.Key is null)
            {
                continue;
            }

            byKey.TryAdd(cell.Key, cell);
        }

        var cellForDesired = new Dictionary<string, GridCell>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in desired)
        {
            if (!byKey.TryGetValue(key, out var cell))
            {
                var raw = string.Join(", ", read.Where(c => c.RawText.Length > 0).Select(c => c.Key ?? $"?{c.RawText}"));
                return TuneStepResult.OcrError($"substat '{key}' was not found on the Stats Selection screen (cells: {raw}).");
            }

            cellForDesired[key] = cell;
        }

        var countText = await OcrRegionAsync(stats.SubstatCountRect, 2, cancellationToken).ConfigureAwait(false);
        var count = TuneUiText.ParseSubstatCount(countText);
        if (count is null)
        {
            return TuneStepResult.OcrError($"substat counter could not be read ('{countText}').");
        }

        var selectedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (count.Value > 0)
        {
            var highlighted = read
                .Where(cell => cell.Key is not null && cell.Blue >= SelectedBlueThreshold)
                .ToList();
            if (highlighted.Count != count.Value)
            {
                return TuneStepResult.OcrError(
                    $"substat selection state could not be verified (counter {count}, highlighted {highlighted.Count}).");
            }

            foreach (var cell in highlighted)
            {
                selectedKeys.Add(cell.Key!);
            }
        }

        // Remove highlighted substats that are not requested.
        foreach (var key in selectedKeys.ToList())
        {
            if (desired.Contains(key, StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            var cell = byKey[key];
            await ClickRectCenterAsync(cell.Rect, cancellationToken).ConfigureAwait(false);
            await DelayAsync(350, cancellationToken).ConfigureAwait(false);
            var updatedText = await OcrRegionAsync(stats.SubstatCountRect, 2, cancellationToken).ConfigureAwait(false);
            var updated = TuneUiText.ParseSubstatCount(updatedText);
            if (updated is null || updated.Value != count.Value - 1)
            {
                return TuneStepResult.UiError(
                    $"could not clear substat {key} (counter {updated?.ToString() ?? "?"}, was {count}).");
            }

            selectedKeys.Remove(key);
            count = updated.Value;
            Log($"tune: cleared substat {key}");
        }

        // Select the requested substats that are not highlighted yet.
        foreach (var key in desired)
        {
            if (selectedKeys.Contains(key))
            {
                continue;
            }

            var cell = cellForDesired[key];
            var verified = false;
            for (var attempt = 0; attempt < 2 && !verified; attempt++)
            {
                await ClickRectCenterAsync(cell.Rect, cancellationToken).ConfigureAwait(false);
                await DelayAsync(350, cancellationToken).ConfigureAwait(false);
                var updatedText = await OcrRegionAsync(stats.SubstatCountRect, 2, cancellationToken).ConfigureAwait(false);
                var updated = TuneUiText.ParseSubstatCount(updatedText);
                if (updated is not null && updated.Value == count.Value + 1)
                {
                    count = updated.Value;
                    verified = true;
                }
                else if (updated is not null && updated.Value == count.Value)
                {
                    // The click did not register; retry once.
                    continue;
                }
                else
                {
                    return TuneStepResult.UiError(
                        $"substat {key} click gave an unexpected counter ({updated?.ToString() ?? "unreadable"}, was {count}).");
                }
            }

            if (!verified)
            {
                return TuneStepResult.UiError($"substat {key} click was not verified (counter stayed {count}).");
            }

            selectedKeys.Add(key);
            Log($"tune: selected substat {key}");
        }

        var finalText = await OcrRegionAsync(stats.SubstatCountRect, 2, cancellationToken).ConfigureAwait(false);
        var finalCount = TuneUiText.ParseSubstatCount(finalText);
        if (finalCount != desired.Count)
        {
            return TuneStepResult.UiError(
                $"substat selection did not verify: counter {finalCount?.ToString() ?? "unreadable"}, expected {desired.Count}.");
        }

        Log($"tune: substats verified [{string.Join(",", desired)}]");
        return TuneStepResult.Success();
    }

    public async Task<TuneStepResult> ConfirmStatsAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureInit();
        var stats = Tune.Stats;
        await ClickPointAsync(stats.ConfirmPoint, cancellationToken).ConfigureAwait(false);
        await DelayAsync(700, cancellationToken).ConfigureAwait(false);
        if (await WaitForScreenKindAsync(TuneScreenKind.CustomizationMain, 4000, cancellationToken).ConfigureAwait(false))
        {
            return TuneStepResult.Success();
        }

        var kind = await DetectScreenAsync(cancellationToken).ConfigureAwait(false);
        return TuneStepResult.UiError($"Stats Selection did not close after Confirm (screen: {kind}).");
    }

    public async Task<TuneStepResult> PressTuneAsync(int count, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureInit();
        var tune = Tune;
        var buttonRect = count == 10 ? tune.TuneButton10 : tune.TuneButton01;
        Log($"tune: clicking Tune x{(count == 10 ? "10" : "01")}");
        await ClickRectCenterAsync(buttonRect, cancellationToken).ConfigureAwait(false);
        await DelayAsync(700, cancellationToken).ConfigureAwait(false);
        return await WaitForTuningResultsAsync(20000, cancellationToken).ConfigureAwait(false);
    }

    public async Task<TuneStepResult> ChooseAfterAsync(string after, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureInit();
        var tune = Tune;
        if (string.Equals(after, "again", StringComparison.OrdinalIgnoreCase))
        {
            Log("tune: clicking Tune Again on the Tuning Results screen");
            var repeat = await OcrRegionAsync(tune.Results.RepeatButtonRect, 1, cancellationToken).ConfigureAwait(false);
            Log($"tune: repeat button text '{repeat}'");
            if (!TuneUiText.LooksLikeRepeatButton(repeat))
            {
                return TuneStepResult.UiError(
                    "Tune Again button was not found on the Tuning Results screen (random partition results have only Return).");
            }

            await ClickRectCenterAsync(tune.Results.RepeatButtonRect, cancellationToken).ConfigureAwait(false);

            // A new tune must leave the current Tuning Results screen first. Without this check a
            // dropped Tune Again click would re-detect the old results screen and report success.
            var leaveDeadline = Environment.TickCount64 + 5000;
            var left = false;
            while (Environment.TickCount64 < leaveDeadline)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var kindAfterRepeat = await DetectScreenAsync(cancellationToken).ConfigureAwait(false);
                if (kindAfterRepeat != TuneScreenKind.TuneResults)
                {
                    left = true;
                    break;
                }

                await DelayAsync(150, cancellationToken).ConfigureAwait(false);
            }

            if (!left)
            {
                return TuneStepResult.UiError("Tune Again click was not accepted; still on the Tuning Results screen.");
            }

            return await WaitForTuningResultsAsync(20000, cancellationToken).ConfigureAwait(false);
        }

        Log("tune: clicking Return on the Tuning Results screen");
        var clickReturn = await ClickReturnButtonAsync(cancellationToken).ConfigureAwait(false);
        if (!clickReturn.Ok)
        {
            return clickReturn;
        }

        await DelayAsync(750, cancellationToken).ConfigureAwait(false);
        var deadline = Environment.TickCount64 + 5000;
        var last = TuneScreenKind.Unknown;
        while (Environment.TickCount64 < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var kind = await DetectScreenAsync(cancellationToken).ConfigureAwait(false);
            last = kind;
            if (kind == TuneScreenKind.CustomizationMain)
            {
                return TuneStepResult.Success();
            }

            if (kind is TuneScreenKind.InGame or TuneScreenKind.Storage or TuneScreenKind.CharacterMenu
                or TuneScreenKind.AgentDetails or TuneScreenKind.EquipmentOverview or TuneScreenKind.SlotList)
            {
                return TuneStepResult.Success();
            }

            await DelayAsync(200, cancellationToken).ConfigureAwait(false);
        }

        return TuneStepResult.UiError($"Return did not leave the Tuning Results screen (screen: {last}).");
    }

    /// <summary>
    /// Clicks the Return button on the Tuning Results screen. The button is bottom-right when
    /// the Tune Again button is shown (selected partition) and centered when it is not (random
    /// partition / Tune x10 results). OCRs each candidate rectangle and clicks the one that reads
    /// "Return"; fails closed when neither reads it.
    /// </summary>
    private async Task<TuneStepResult> ClickReturnButtonAsync(CancellationToken cancellationToken)
    {
        var results = Tune.Results;
        var candidates = new List<int[]>();
        if (results.ReturnButtonRect.Length >= 4)
        {
            candidates.Add(results.ReturnButtonRect);
        }

        if (results.ReturnCenteredButtonRect.Length >= 4)
        {
            candidates.Add(results.ReturnCenteredButtonRect);
        }

        if (candidates.Count == 0)
        {
            return TuneStepResult.UiError("profile is missing the tune Return button rectangle.");
        }

        foreach (var candidate in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var text = await OcrRegionAsync(candidate, 1, cancellationToken).ConfigureAwait(false);
            Log($"tune: Return candidate [{string.Join(",", candidate)}] text '{text}'");
            if (TuneUiText.LooksLikeReturnButton(text))
            {
                Log("tune: clicking Return on the Tuning Results screen");
                await ClickPointAsync(Center(candidate), cancellationToken).ConfigureAwait(false);
                return TuneStepResult.Success();
            }
        }

        return TuneStepResult.UiError("Return button was not found on the Tuning Results screen.");
    }

    private async Task<TuneStepResult> WaitForTuningResultsAsync(int timeoutMs, CancellationToken cancellationToken)
    {
        var tune = Tune;
        var deadline = Environment.TickCount64 + timeoutMs;
        var last = TuneScreenKind.Unknown;
        while (Environment.TickCount64 < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var kind = await DetectScreenAsync(cancellationToken).ConfigureAwait(false);
            last = kind;
            if (kind == TuneScreenKind.TuneResults)
            {
                Log($"tune: Tuning Results screen verified; waiting {ResultsButtonsEnableDelayMs} ms for the result buttons to become active");
                await DelayAsync(ResultsButtonsEnableDelayMs, cancellationToken).ConfigureAwait(false);
                return TuneStepResult.Success();
            }

            if (kind == TuneScreenKind.TuneConfirm)
            {
                if (tune.Confirm.ConfirmButtonRect.Length < 4)
                {
                    return TuneStepResult.UiError("profile is missing the tune confirmation confirm button.");
                }

                Log("tune: main stat confirmation prompt: clicking Confirm");
                await ClickRectCenterAsync(tune.Confirm.ConfirmButtonRect, cancellationToken).ConfigureAwait(false);
                await DelayAsync(700, cancellationToken).ConfigureAwait(false);
                continue;
            }

            if (kind == TuneScreenKind.TuneAnimation)
            {
                Log("tune: clicking Skip on the tuning animation");
                await ClickRectCenterAsync(tune.Results.SkipRect, cancellationToken).ConfigureAwait(false);
                await DelayAsync(650, cancellationToken).ConfigureAwait(false);
                continue;
            }

            await DelayAsync(200, cancellationToken).ConfigureAwait(false);
        }

        return TuneStepResult.UiError($"Tuning Results screen did not appear (last screen: {last}).");
    }

    private async Task<bool> WaitForScreenKindAsync(TuneScreenKind expected, int timeoutMs, CancellationToken cancellationToken)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var kind = await DetectScreenAsync(cancellationToken).ConfigureAwait(false);
            if (kind == expected)
            {
                return true;
            }

            await DelayAsync(150, cancellationToken).ConfigureAwait(false);
        }

        return await DetectScreenAsync(cancellationToken).ConfigureAwait(false) == expected;
    }

    private async Task<string> ReadPartitionTextAsync(CancellationToken cancellationToken)
    {
        if (Tune.PartitionDescription.Length < 4)
        {
            return string.Empty;
        }

        for (var attempt = 0; attempt < 2; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var frame = _device!.Capture();
            // The description is dim two-line text; read each line separately.
            var text = RecognizeMultilineText(frame, Tune.PartitionDescription);
            if (!string.IsNullOrWhiteSpace(text))
            {
                return text;
            }

            await DelayAsync(150, cancellationToken).ConfigureAwait(false);
        }

        return string.Empty;
    }

    private async Task<string> OcrRegionAsync(int[] rect, int attempts, CancellationToken cancellationToken)
    {
        var text = string.Empty;
        for (var attempt = 0; attempt < Math.Max(1, attempts); attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var frame = _device!.Capture();
            text = string.Join(" ", _device.Recognize(frame, new[] { Rect(rect) })
                .Where(part => !string.IsNullOrWhiteSpace(part))).Trim();
            if (text.Length > 0)
            {
                return text;
            }

            await DelayAsync(150, cancellationToken).ConfigureAwait(false);
        }

        return text;
    }

    private IReadOnlyList<VisibleTile> ReadVisibleTiles()
    {
        var dialog = Tune.TrackDialog;
        using var frame = _device!.Capture();
        var tiles = new List<VisibleTile>();
        for (var row = 0; row < dialog.VisibleRows; row++)
        {
            for (var column = 0; column < dialog.Columns; column++)
            {
                var topLeft = new[]
                {
                    dialog.FirstCellCenter[0] - (dialog.CellWidth / 2) + (column * dialog.ColumnPitch),
                    dialog.FirstCellCenter[1] - (dialog.CellHeight / 2) + (row * dialog.RowPitch),
                };
                var nameRect = new[]
                {
                    topLeft[0] + dialog.NameRectOffset[0],
                    topLeft[1] + dialog.NameRectOffset[1],
                    topLeft[0] + dialog.NameRectOffset[2],
                    topLeft[1] + dialog.NameRectOffset[3],
                };
                var nameStandard = Rect(nameRect);
                var lines = _device.FindNameLines(frame, nameStandard);
                IReadOnlyList<Rectangle> regions = lines.Count > 0 ? lines : new[] { nameStandard };
                var texts = _device.Recognize(frame, regions);
                var raw = string.Join(" ", texts.Where(text => !string.IsNullOrWhiteSpace(text))).Trim();
                var key = DriveDiscFilterMatcher.MatchSetName(_catalogs, raw);
                if (key is not null || raw.Length > 0)
                {
                    tiles.Add(new VisibleTile(row, column, topLeft, key, raw));
                }
            }
        }

        return tiles;
    }

    private async Task<bool> ScrollGridAndWaitAsync(
        int[] gridCenter,
        int notches,
        int[] before,
        CancellationToken cancellationToken)
    {
        var profile = GetProfile();
        var count = Math.Max(1, notches);
        for (var notch = 0; notch < count; notch++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _device!.Wheel(gridCenter, profile.ScrollWheelDelta);
            await DelayAsync(120, cancellationToken).ConfigureAwait(false);
        }

        await DelayAsync(90, cancellationToken).ConfigureAwait(false);
        var timeout = 800;
        var waited = 0;
        var previous = CaptureGridSignature(Tune.TrackDialog.GridRect);
        while (waited <= timeout)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await DelayAsync(50, cancellationToken).ConfigureAwait(false);
            waited += 50;
            var current = CaptureGridSignature(Tune.TrackDialog.GridRect);
            if (!GridSignaturesDiffer(previous, current))
            {
                return GridSignaturesDiffer(before, current);
            }

            previous = current;
        }

        return GridSignaturesDiffer(before, previous);
    }

    private int[] CaptureGridSignature(int[] gridRect)
    {
        const int columns = 16;
        const int rows = 16;
        var profile = GetProfile();
        using var frame = _device!.Capture();
        var rect = FilterProbe.ScaleRect(profile, frame.Size, Rect(gridRect));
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

    private List<GridCell> ReadGridCells(IReadOnlyList<int[]> cells)
    {
        using var frame = _device!.Capture();
        var texts = ReadGridCellTexts(frame, cells);
        var result = new List<GridCell>(cells.Count);
        for (var i = 0; i < cells.Count; i++)
        {
            var text = i < texts.Count ? texts[i] ?? string.Empty : string.Empty;
            var key = TuneUiText.MatchStatKey(_catalogs, text);
            var blue = BlueFraction(frame, cells[i]);
            result.Add(new GridCell(i, 0, 0, cells[i], text.Trim(), key, blue));
        }

        return result;
    }

    /// <summary>
    /// OCRs the stat button cells. Cells whose single-line OCR does not resolve to a stat key
    /// (wrapped labels such as "Anomaly Proficiency") are split into bright text lines and OCR'd
    /// per line.
    /// </summary>
    private List<string> ReadGridCellTexts(Bitmap frame, IReadOnlyList<int[]> cells)
    {
        var texts = _device!.Recognize(frame, cells.Select(rect => Rect(rect)).ToList());
        var result = new List<string>(cells.Count);
        for (var i = 0; i < cells.Count; i++)
        {
            var text = i < texts.Count ? texts[i] ?? string.Empty : string.Empty;
            if (TuneUiText.MatchStatKey(_catalogs, text) is null)
            {
                var standard = Rect(cells[i]);
                var lines = FilterProbe.FindBrightTextLineBands(frame, GetProfile(), standard, 170);
                if (lines.Count > 1)
                {
                    var lineTexts = _device.Recognize(frame, lines);
                    var joined = string.Join(" ", lineTexts.Where(part => !string.IsNullOrWhiteSpace(part))).Trim();
                    if (joined.Length > 0)
                    {
                        text = joined;
                    }
                }
            }

            result.Add(text);
        }

        return result;
    }

    private static List<int[]> BuildGridCells(
        int[] firstCenter,
        int columns,
        int rows,
        int cellWidth,
        int cellHeight,
        int columnPitch,
        int rowPitch)
    {
        var cells = new List<int[]>();
        if (firstCenter.Length < 2 || columns <= 0 || rows <= 0)
        {
            return cells;
        }

        for (var row = 0; row < rows; row++)
        {
            for (var column = 0; column < columns; column++)
            {
                var cx = firstCenter[0] + (column * columnPitch);
                var cy = firstCenter[1] + (row * rowPitch);
                cells.Add(
                [
                    cx - (cellWidth / 2),
                    cy - (cellHeight / 2),
                    cx + (cellWidth / 2),
                    cy + (cellHeight / 2),
                ]);
            }
        }

        return cells;
    }

    private double BlueFraction(Bitmap frame, int[] standardRect)
    {
        var profile = GetProfile();
        var rect = FilterProbe.ScaleRect(profile, frame.Size, Rect(standardRect));
        var bounds = Rectangle.Intersect(rect, new Rectangle(Point.Empty, frame.Size));
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            return 0;
        }

        var matched = 0;
        var total = 0;
        for (var y = bounds.Top; y < bounds.Bottom; y++)
        {
            for (var x = bounds.Left; x < bounds.Right; x++)
            {
                var pixel = frame.GetPixel(x, y);
                total++;
                if (pixel.B >= 120 && pixel.B - pixel.R >= 30 && pixel.B - pixel.G >= 10 && pixel.R < 180)
                {
                    matched++;
                }
            }
        }

        return total == 0 ? 0 : matched / (double)total;
    }

    private string? RecognizeSetName(Bitmap frame, int[] rect)
    {
        if (rect.Length < 4)
        {
            return null;
        }

        var standard = Rect(rect);
        foreach (var bands in new[]
                 {
                     FilterProbe.FindBrightTextLineBands(frame, GetProfile(), standard, 170),
                     _device!.FindNameLines(frame, standard),
                 })
        {
            if (bands.Count == 0)
            {
                continue;
            }

            var texts = _device!.Recognize(frame, bands);
            var raw = string.Join(" ", texts.Where(text => !string.IsNullOrWhiteSpace(text))).Trim();
            var key = DriveDiscFilterMatcher.MatchSetName(_catalogs, raw);
            if (key is not null)
            {
                return key;
            }
        }

        var whole = _device!.Recognize(frame, new[] { standard });
        var wholeRaw = string.Join(" ", whole.Where(text => !string.IsNullOrWhiteSpace(text))).Trim();
        return DriveDiscFilterMatcher.MatchSetName(_catalogs, wholeRaw);
    }

    /// <summary>
    /// OCRs a rectangle that can hold stacked text lines (two-line titles, descriptions and set
    /// name cards): splits bright rows into line bands first, then OCRs each line separately.
    /// Falls back to one OCR over the whole rectangle when no lines are found.
    /// </summary>
    private string RecognizeMultilineText(Bitmap frame, int[] rect)
    {
        var standard = Rect(rect);
        var lines = _device!.FindNameLines(frame, standard);
        IReadOnlyList<Rectangle> regions = lines.Count > 0 ? lines : new[] { standard };
        var texts = _device.Recognize(frame, regions);
        var raw = string.Join(" ", texts.Where(text => !string.IsNullOrWhiteSpace(text))).Trim();
        if (raw.Length > 0 && lines.Count > 0)
        {
            return raw;
        }

        var whole = _device.Recognize(frame, new[] { standard });
        return string.Join(" ", whole.Where(text => !string.IsNullOrWhiteSpace(text))).Trim();
    }

    private async Task ClickProfilePointAsync(ScanProfile profile, string key, CancellationToken cancellationToken)
    {
        if (profile.Points.TryGetValue(key, out var point) && point.Length >= 2)
        {
            await ClickPointAsync(point, cancellationToken).ConfigureAwait(false);
        }
    }

    private Task ClickRectCenterAsync(int[] rect, CancellationToken cancellationToken)
    {
        return ClickPointAsync(Center(rect), cancellationToken);
    }

    /// <summary>
    /// Moves the cursor onto the target, lets the game process the hover for a few frames, then
    /// presses and releases the left button with a hold long enough for the game UI to register
    /// it. Clicks sent in the same frame as the cursor jump can be dropped (for example on the
    /// Track Settings Replace button).
    /// </summary>
    private async Task ClickPointAsync(int[] standardPoint, CancellationToken cancellationToken)
    {
        var profile = GetProfile();
        var screen = ToScreenPoint(standardPoint, profile);
        _window!.MoveCursor(screen);
        await DelayAsync(120, cancellationToken).ConfigureAwait(false);
        _window.LeftClickCurrent(Math.Max(140, profile.ClickDelayMs));
        await DelayAsync(80, cancellationToken).ConfigureAwait(false);
    }

    private Point ToScreenPoint(int[] standardPoint, ScanProfile profile)
    {
        var rect = _window!.ClientScreenRect;
        var x = (int)Math.Round(standardPoint[0] * rect.Width / (double)profile.StandardScreen[0]);
        var y = (int)Math.Round(standardPoint[1] * rect.Height / (double)profile.StandardScreen[1]);
        return new Point(
            Math.Clamp(rect.X + x, rect.X, rect.Right - 1),
            Math.Clamp(rect.Y + y, rect.Y, rect.Bottom - 1));
    }

    private static int[] Center(int[] rect)
    {
        return [(rect[0] + rect[2]) / 2, (rect[1] + rect[3]) / 2];
    }

    private static Rectangle Rect(int[] rect)
    {
        return Rectangle.FromLTRB(rect[0], rect[1], rect[2], rect[3]);
    }

    private async Task DelayAsync(int milliseconds, CancellationToken cancellationToken)
    {
        await Task.Delay(milliseconds, cancellationToken).ConfigureAwait(false);
    }

    private void EnsureInit()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(GameTuneActionSource));
            }

            if (_window is not null && _device is not null && _navigator is not null && _profile is not null)
            {
                return;
            }

            var preflight = OcrModelPreflight.Check(loadSession: false);
            if (!preflight.Ok)
            {
                throw new InvalidOperationException($"OCR model not ready: {preflight.Summary} {preflight.Detail}".Trim());
            }

            var window = GameWindow.Find(_options.ProcessName);
            window.ConfigureCaptureMode(_options.CaptureMode, _log);
            if (_options.BringToFront)
            {
                window.BringToFront();
            }

            var recognizer = new PaddleOcrRecognizer(AppPaths.ModelFile, AppPaths.CharacterDictFile, intraOpThreads: 2);
            var profiles = ScanProfileFile.Load();
            var profile = profiles.Find("agent-en-1920x1080")
                ?? throw new InvalidOperationException("Layout profile agent-en-1920x1080 is required for disc tuning.");
            if (profile.Tune is null)
            {
                throw new InvalidOperationException("Layout profile agent-en-1920x1080 has no tune layout.");
            }

            var warehouseProfile = profiles.Find(ScanOptions.DefaultProfileName) ?? profile;
            _recognizer = recognizer;
            _profile = profile;
            _device = new GameFilterDevice(window, profile, recognizer);
            _navigator = new GameScreenNavigator(window, profile, warehouseProfile, _catalogs, recognizer, _log);
            _window = window;
        }
    }

    private void EnsureGameForeground()
    {
        if (!_options.BringToFront || _window is null)
        {
            return;
        }

        if (!_window.BringToFront())
        {
            Log("tune: warning: the game window did not come to the foreground; input may not reach the game");
        }
    }

    private ScanProfile GetProfile()
    {
        EnsureInit();
        return _profile!;
    }

    private TuneLayout Tune => GetProfile().Tune
        ?? throw new InvalidOperationException("Layout profile has no tune layout.");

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

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _device = null;
            _navigator = null;
            _recognizer?.Dispose();
            _recognizer = null;
            _window?.Dispose();
            _window = null;
            _profile = null;
        }
    }
}
