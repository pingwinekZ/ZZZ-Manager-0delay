using System.Diagnostics;
using System.Drawing;
using ZZZManager.Calibration;
using ZZZManager.Core;
using ZZZManager.Ocr;

namespace ZZZManager.Scanning;

/// <summary>
/// Live <see cref="IEquipmentActionSource"/> for M5 equip execution. Drives the character screen
/// with hardcoded keys (C = open character screen, ESC = back), cycles the agent bar with the
/// right arrow while reading the agent name header, reuses <see cref="EquipmentScanner"/> for the
/// slot list scan, reads the bottom Equip/Replace/Remove button and the owner-switch prompt, and
/// keeps no hidden state outside the tracked UI session.
/// </summary>
public sealed class GameEquipmentActionSource : IEquipmentActionSource, IUpgradeActionSource, IDisposable
{
    private const int MaxAgentArrowSteps = 80;
    private const int UpgradeMenuTimeoutMs = 4000;
    private const int UpgradeMenuPollMs = 60;
    private const int UpgradeMenuCloseTimeoutMs = 3000;
    private const int ScreenResponseTimeoutMs = 3500;
    private const int MaxOpenAttempts = 4;
    private const int ScreenPollMs = 120;
    private const int UpgradeProbeStridePixels = 4;
    private const int UpgradeSettlePollMs = 20;
    private const int UpgradeSettleStableSamples = 2;
    private const int UpgradeSettleMaxMs = 2500;
    private const int UpgradeClosedProbeTtlMs = 500;

    private readonly ScanOptions _options;
    private readonly GameCatalogs _catalogs;
    private readonly Action<string>? _log;
    private readonly WaitTelemetry? _telemetry;
    private readonly object _gate = new();
    private GameWindow? _window;
    private ScanProfile? _profile;
    private PaddleOcrRecognizer? _recognizer;
    private EquipmentScanner? _scanner;
    private DriveDiscFilterController? _filterController;
    private GameScreenNavigator? _navigator;
    private bool _disposed;
    private string? _sessionAgent;
    private int _sessionSlot;
    private bool _slotListOpen;
    private bool _filterActive;
    private bool _addButtonVerified;
    private bool _upgradeButtonVerified;
    private bool _enhanceButtonVerified;
    private WarehousePanelSignature? _upgradeProbeSignature;
    private WarehousePanelSignature? _upgradeClosedProbe;
    private long _upgradeClosedProbeAt;
    private UpgradeMenuSnapshot? _upgradeSnapshot;
    private bool _upgradeStaticVerified;
    private string _upgradeTitleText = string.Empty;
    private string? _upgradeSetKey;
    private int? _upgradeSlotNumber;
    private string _upgradeAddText = string.Empty;
    private string _upgradeUpgradeText = string.Empty;

    public GameEquipmentActionSource(
        ScanOptions options,
        GameCatalogs catalogs,
        Action<string>? log = null,
        WaitTelemetry? telemetry = null)
    {
        _options = options;
        _catalogs = catalogs;
        _log = log;
        _telemetry = telemetry;
    }

    public Task<EquipTargetResult> FindTargetAsync(
        string agentKey,
        int slotNumber,
        DiscDto target,
        bool applyFilter,
        CancellationToken cancellationToken)
    {
        return FindTargetCoreAsync(agentKey, slotNumber, target, applyFilter, cancellationToken, null, null);
    }

    private async Task<EquipTargetResult> FindTargetCoreAsync(
        string agentKey,
        int slotNumber,
        DiscDto target,
        bool applyFilter,
        CancellationToken cancellationToken,
        Func<DiscDto, ObservedDisc, bool>? matcher,
        Func<ObservedDisc, CancellationToken, Task<bool>>? confirm)
    {
        try
        {
            var scanner = GetScanner();
            EnsureGameForeground();
            var reuseSession = string.Equals(_sessionAgent, agentKey, StringComparison.OrdinalIgnoreCase) && _slotListOpen;
            if (reuseSession)
            {
                // The user can back out of the character screen between jobs (for example to the
                // world screen). Never act on a cached slot-list session without observing that
                // the slot list is still on screen; otherwise clicks land on whatever is shown.
                var current = await GetNavigator().DetectAsync(cancellationToken).ConfigureAwait(false);
                if (current.Kind != GameScreenKind.SlotList)
                {
                    Log($"equip: cached slot list session is stale (current screen: {current.Kind}); re-navigating");
                    ResetSession();
                    reuseSession = false;
                }
            }

            if (!reuseSession)
            {
                var navError = await EnsureAgentOnScreenAsync(agentKey, cancellationToken).ConfigureAwait(false);
                if (navError is not null)
                {
                    ResetSession();
                    return EquipTargetResult.UiError(navError);
                }

                if (!await OpenEquipmentTabAsync(cancellationToken).ConfigureAwait(false))
                {
                    ResetSession();
                    return EquipTargetResult.UiError("Equipment tab did not open (panel did not change).");
                }

                _sessionAgent = agentKey;
                _sessionSlot = 0;
                _slotListOpen = false;
                if (!await OpenSlotListAsync(slotNumber, cancellationToken).ConfigureAwait(false))
                {
                    ResetSession();
                    return EquipTargetResult.UiError($"slot {slotNumber} disc list did not open.");
                }
            }
            else if (_sessionSlot != slotNumber)
            {
                if (!await OpenSlotListAsync(slotNumber, cancellationToken).ConfigureAwait(false))
                {
                    ResetSession();
                    return EquipTargetResult.UiError($"slot {slotNumber} disc list did not open.");
                }
            }
            else
            {
                Log($"equip: slot {slotNumber} list is already open for {agentKey}; rescanning");
            }

            _sessionAgent = agentKey;
            _sessionSlot = slotNumber;
            _slotListOpen = true;

            var scan = await scanner.FindDiscInOpenSlotListAsync(target, slotNumber, applyFilter, keepFilterActive: true, cancellationToken, matcher, confirm)
                .ConfigureAwait(false);
            _filterActive = scan.FilterActive;
            var report = scan.Report;
            if (report.Found)
            {
                return EquipTargetResult.FoundResult(report.Message);
            }

            return report.Result switch
            {
                EquipRecognitionResult.NotFound => EquipTargetResult.NotFound(report.Message),
                EquipRecognitionResult.OcrError => EquipTargetResult.OcrError(report.Message),
                _ => EquipTargetResult.UiError(report.Message),
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log($"equip: target scan failed: {ex.Message}");
            ResetSession();
            return EquipTargetResult.UiError($"equip target scan failed: {ex.Message}");
        }
    }

    public async Task<EquipActionButton> ReadActionButtonAsync(CancellationToken cancellationToken)
    {
        var text = await RecognizeRectAsync("equipActionButton", cancellationToken).ConfigureAwait(false);
        var parsed = EquipUiText.ParseActionButton(text);
        if (parsed != EquipActionButton.Unknown)
        {
            return parsed;
        }

        text = await RecognizeRectAsync("equipActionButton", cancellationToken).ConfigureAwait(false);
        return EquipUiText.ParseActionButton(text);
    }

    public async Task ClickActionButtonAsync(CancellationToken cancellationToken)
    {
        var profile = GetProfile();
        if (!profile.Rectangles.TryGetValue("equipActionButton", out var rect) || rect.Length < 4)
        {
            throw new InvalidOperationException("profile is missing equipActionButton rectangle");
        }

        var center = new[] { (rect[0] + rect[2]) / 2, (rect[1] + rect[3]) / 2 };
        Log($"equip: clicking action button at ({center[0]},{center[1]})");
        ClickPoint(center);
        await Task.Delay(Math.Max(120, profile.ClickDelayMs), cancellationToken).ConfigureAwait(false);
    }

    public Task<bool> IsOwnerSwitchPromptShownAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        GetScanner();
        using var frame = _window!.CaptureFrame(_window.ClientScreenRect);
        using var bitmap = frame.ToBitmap();
        return Task.FromResult(EquipScreenProbe.IsOwnerSwitchPromptShown(bitmap, _profile!));
    }

    public async Task ConfirmOwnerSwitchAsync(CancellationToken cancellationToken)
    {
        var profile = GetProfile();
        if (!profile.Points.TryGetValue("ownerSwitchConfirm", out var point) || point.Length < 2)
        {
            throw new InvalidOperationException("profile is missing ownerSwitchConfirm point");
        }

        Log($"equip: clicking owner-switch Confirm at ({point[0]},{point[1]})");
        ClickPoint(point);
        await Task.Delay(Math.Max(150, profile.ClickDelayMs), cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> ClearFilterAsync(CancellationToken cancellationToken)
    {
        if (!_filterActive || _filterController is null)
        {
            return true;
        }

        try
        {
            var reset = await _filterController.ResetAsync(FilterContext.Agent, cancellationToken).ConfigureAwait(false);
            if (reset)
            {
                _filterActive = false;
                Log("equip: in-game set filter cleared");
            }
            else
            {
                Log("equip: in-game set filter reset returned false");
            }

            return reset;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log($"equip: in-game set filter reset failed: {ex.Message}");
            return false;
        }
    }

    // ---------------------------------------------------------------------------------------------
    // Disc upgrade (Enhance) support. Reuses the equip flow to reach and select the target disc
    // and read the action button; the Enhance menu is read and driven with the profile `upgrade` layout.

    public Task<EquipTargetResult> FindTargetDiscAsync(
        string agentKey,
        int slotNumber,
        DiscDto target,
        bool applyFilter,
        CancellationToken cancellationToken)
    {
        // Any disc of the slot can be upgraded (equipped or not). The disc is matched by set,
        // slot, rarity, main stat and (when given) substats; the Enhance menu then verifies the
        // title and shows the real current level.
        return FindTargetCoreAsync(
            agentKey,
            slotNumber,
            target,
            applyFilter,
            cancellationToken,
            DiscMatcher.MatchesForUpgrade,
            confirm: null);
    }

    public async Task<UpgradeStepResult> OpenEnhanceMenuAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var layout = GetUpgradeLayout();
        if (layout is null || layout.EnhanceButtonRect.Length < 4)
        {
            return UpgradeStepResult.UiError("profile is missing the upgrade layout (enhanceButtonRect).");
        }

        if (!_enhanceButtonVerified)
        {
            var label = await RecognizeStandardRectAsync(layout.EnhanceButtonRect, 3, cancellationToken).ConfigureAwait(false);
            if (!UpgradeUiText.LooksLikeEnhanceButton(label))
            {
                return UpgradeStepResult.UiError($"Enhance button was not found on the slot list (OCR '{label}').");
            }

            _enhanceButtonVerified = true;
        }

        Log($"upgrade: clicking Enhance at ({Center(layout.EnhanceButtonRect)[0]},{Center(layout.EnhanceButtonRect)[1]})");
        // A new menu session: verify the title/Add/Upgrade labels again before the first click.
        ResetUpgradeMenuCache();
        var probeStandardRect = UpgradeProbeStandardRect(layout);
        WarehousePanelSignature? baselineProbe = null;
        if (probeStandardRect.Width > 0 && probeStandardRect.Height > 0)
        {
            baselineProbe = CaptureUpgradeProbe(_profile!, probeStandardRect);
        }

        await ClickPointWithHoverAsync(Center(layout.EnhanceButtonRect), cancellationToken).ConfigureAwait(false);

        var deadline = Environment.TickCount64 + UpgradeMenuTimeoutMs;
        // Wait on pixels (no OCR) until the menu is visibly opening, then let ReadUpgradeMenuAsync
        // settle the animation and OCR it once.
        if (baselineProbe is not null)
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var current = CaptureUpgradeProbe(_profile!, probeStandardRect);
                if (WarehousePanelChangeProbe.Compare(baselineProbe, current).Changed)
                {
                    break;
                }

                if (Environment.TickCount64 >= deadline)
                {
                    return UpgradeStepResult.UiError("Enhance upgrade menu did not open after clicking Enhance.");
                }

                await Task.Delay(UpgradeMenuPollMs, cancellationToken).ConfigureAwait(false);
            }
        }

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var snapshot = await ReadUpgradeMenuAsync(cancellationToken).ConfigureAwait(false);
            if (snapshot is not null)
            {
                return UpgradeStepResult.Success();
            }

            if (Environment.TickCount64 >= deadline)
            {
                return UpgradeStepResult.UiError("Enhance upgrade menu did not open after clicking Enhance.");
            }

            await Task.Delay(UpgradeMenuPollMs, cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task<UpgradeMenuSnapshot?> ReadUpgradeMenuAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        GetScanner();
        var profile = _profile!;
        var layout = profile.Upgrade;
        if (layout is null
            || layout.MenuTitleRect.Length < 4
            || layout.LevelRect.Length < 4
            || layout.XpRect.Length < 4
            || layout.PreviewLevelRect.Length < 4
            || layout.StatusRect.Length < 4
            || layout.AddButtonRect.Length < 4
            || layout.UpgradeButtonRect.Length < 4)
        {
            return null;
        }

        // Fast path: the pixel probe says the menu area did not change since the last OCR read,
        // so the cached snapshot is still exact. This turns the executor's polling loops into
        // cheap captures instead of re-running OCR on every poll.
        var probeStandardRect = UpgradeProbeStandardRect(layout);
        if (probeStandardRect.Width > 0 && probeStandardRect.Height > 0)
        {
            var probe = CaptureUpgradeProbe(profile, probeStandardRect);
            if (_upgradeProbeSignature is not null
                && !WarehousePanelChangeProbe.Compare(_upgradeProbeSignature, probe).Changed)
            {
                return _upgradeSnapshot;
            }

            if (_upgradeSnapshot is null
                && _upgradeClosedProbe is not null
                && Environment.TickCount64 - _upgradeClosedProbeAt < UpgradeClosedProbeTtlMs
                && !WarehousePanelChangeProbe.Compare(_upgradeClosedProbe, probe).Changed)
            {
                return null;
            }

            var settled = await WaitForUpgradeProbeStableAsync(profile, probeStandardRect, probe, cancellationToken)
                .ConfigureAwait(false);
            var watch = Stopwatch.StartNew();
            var fresh = RecognizeUpgradeMenu(layout);
            Log($"upgrade: menu OCR {watch.ElapsedMilliseconds} ms ({(fresh is null ? "closed" : "open")})");
            if (fresh is null)
            {
                _upgradeSnapshot = null;
                _upgradeProbeSignature = null;
                _upgradeClosedProbe = settled;
                _upgradeClosedProbeAt = Environment.TickCount64;
                return null;
            }

            _upgradeSnapshot = fresh;
            _upgradeProbeSignature = settled;
            _upgradeClosedProbe = null;
            return fresh;
        }

        return RecognizeUpgradeMenu(layout);
    }

    private void ResetUpgradeMenuCache()
    {
        _upgradeSnapshot = null;
        _upgradeProbeSignature = null;
        _upgradeClosedProbe = null;
        _upgradeClosedProbeAt = 0;
        ResetUpgradeMenuState();
    }

    /// <summary>Clears the per-menu-session static OCR cache and button-label verifications.</summary>
    private void ResetUpgradeMenuState()
    {
        _addButtonVerified = false;
        _upgradeButtonVerified = false;
        _upgradeStaticVerified = false;
        _upgradeTitleText = string.Empty;
        _upgradeSetKey = null;
        _upgradeSlotNumber = null;
        _upgradeAddText = string.Empty;
        _upgradeUpgradeText = string.Empty;
    }

    private static Rectangle UpgradeProbeStandardRect(UpgradeLayout layout)
    {
        var rects = new List<int[]> { layout.LevelRect, layout.XpRect, layout.PreviewLevelRect, layout.StatusRect };
        if (layout.MaterialRects is not null)
        {
            rects.AddRange(layout.MaterialRects.Where(rect => rect is not null && rect.Length >= 4).Take(3));
        }

        if (layout.CreditsRect.Length >= 4)
        {
            rects.Add(layout.CreditsRect);
        }

        var left = int.MaxValue;
        var top = int.MaxValue;
        var right = int.MinValue;
        var bottom = int.MinValue;
        foreach (var rect in rects)
        {
            if (rect.Length < 4)
            {
                continue;
            }

            left = Math.Min(left, Math.Min(rect[0], rect[2]));
            top = Math.Min(top, Math.Min(rect[1], rect[3]));
            right = Math.Max(right, Math.Max(rect[0], rect[2]));
            bottom = Math.Max(bottom, Math.Max(rect[1], rect[3]));
        }

        return left >= right || top >= bottom
            ? Rectangle.Empty
            : Rectangle.FromLTRB(left, top, right, bottom);
    }

    private WarehousePanelSignature CaptureUpgradeProbe(ScanProfile profile, Rectangle standardProbeRect)
    {
        var client = _window!.ClientScreenRect;
        var scaleX = client.Width / (double)profile.StandardScreen[0];
        var scaleY = client.Height / (double)profile.StandardScreen[1];
        var left = (int)Math.Round(standardProbeRect.Left * scaleX);
        var top = (int)Math.Round(standardProbeRect.Top * scaleY);
        var right = (int)Math.Round(standardProbeRect.Right * scaleX);
        var bottom = (int)Math.Round(standardProbeRect.Bottom * scaleY);
        var screenRect = new Rectangle(
            client.X + left,
            client.Y + top,
            Math.Max(1, right - left),
            Math.Max(1, bottom - top));
        using var bitmap = _window.Capture(screenRect);
        return WarehousePanelChangeProbe.Capture(
            bitmap,
            new Rectangle(0, 0, bitmap.Width, bitmap.Height),
            UpgradeProbeStridePixels);
    }

    private async Task<WarehousePanelSignature> WaitForUpgradeProbeStableAsync(
        ScanProfile profile,
        Rectangle standardProbeRect,
        WarehousePanelSignature initial,
        CancellationToken cancellationToken)
    {
        var current = initial;
        var stableSamples = 0;
        var watch = Stopwatch.StartNew();
        while (watch.ElapsedMilliseconds < UpgradeSettleMaxMs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Delay(UpgradeSettlePollMs, cancellationToken).ConfigureAwait(false);
            var next = CaptureUpgradeProbe(profile, standardProbeRect);
            if (!WarehousePanelChangeProbe.Compare(current, next).Changed)
            {
                stableSamples++;
                current = next;
                if (stableSamples >= UpgradeSettleStableSamples)
                {
                    return current;
                }
            }
            else
            {
                stableSamples = 0;
                current = next;
            }
        }

        return current;
    }

    private UpgradeMenuSnapshot? RecognizeUpgradeMenu(UpgradeLayout layout)
    {
        var materialRects = (layout.MaterialRects ?? new List<int[]>())
            .Where(rect => rect is not null && rect.Length >= 4)
            .Take(3)
            .ToList();
        var hasCredits = layout.CreditsRect.Length >= 4;

        string titleText;
        string levelText;
        string xpText;
        string previewText;
        string statusText;
        string addText;
        string upgradeText;
        string[] texts;
        int materialsStart;
        int creditsIndex;

        if (!_upgradeStaticVerified)
        {
            // First read of a menu session: read every field including the static title and the
            // button labels, and cache them so animation polls only re-read the changing cells.
            var regions = new List<int[]>
            {
                layout.MenuTitleRect,
                layout.LevelRect,
                layout.XpRect,
                layout.PreviewLevelRect,
                layout.StatusRect,
                layout.AddButtonRect,
                layout.UpgradeButtonRect,
            };
            regions.AddRange(materialRects);
            if (hasCredits)
            {
                regions.Add(layout.CreditsRect);
            }

            texts = RecognizeStandardRects(regions);
            titleText = texts[0];
            levelText = texts[1];
            xpText = texts[2];
            previewText = texts[3];
            statusText = texts[4];
            addText = texts[5];
            upgradeText = texts[6];
            materialsStart = 7;
            creditsIndex = hasCredits ? 7 + materialRects.Count : -1;
            if (!UpgradeUiText.LooksLikeUpgradeMenu(addText, upgradeText, statusText))
            {
                ResetUpgradeMenuState();
                return null;
            }

            var parsed = DiscPanelText.ParseTitle(titleText);
            var setKey = parsed.SetName.Length > 0 ? DriveDiscFilterMatcher.MatchSetName(_catalogs, parsed.SetName) : null;
            _upgradeTitleText = titleText;
            _upgradeSetKey = setKey;
            _upgradeSlotNumber = parsed.Slot;
            _upgradeAddText = addText;
            _upgradeUpgradeText = upgradeText;
            _upgradeStaticVerified = true;
            _addButtonVerified = UpgradeUiText.LooksLikeAddUntilNextStage(addText);
            _upgradeButtonVerified = UpgradeUiText.LooksLikeUpgradeButton(upgradeText);
        }
        else
        {
            // Cached menu session: OCR only the changing cells. Menu presence is confirmed by the
            // status/hint line; if that OCR misses, fall back to the button labels before deciding
            // the menu closed.
            var regions = new List<int[]>
            {
                layout.LevelRect,
                layout.XpRect,
                layout.PreviewLevelRect,
                layout.StatusRect,
            };
            regions.AddRange(materialRects);
            if (hasCredits)
            {
                regions.Add(layout.CreditsRect);
            }

            texts = RecognizeStandardRects(regions);
            levelText = texts[0];
            xpText = texts[1];
            previewText = texts[2];
            statusText = texts[3];
            materialsStart = 4;
            creditsIndex = hasCredits ? 4 + materialRects.Count : -1;
            if (!UpgradeUiText.LooksLikeUpgradeMenu(null, null, statusText))
            {
                var check = RecognizeStandardRects([layout.AddButtonRect, layout.UpgradeButtonRect, layout.StatusRect]);
                if (!UpgradeUiText.LooksLikeUpgradeMenu(check[0], check[1], check[2]))
                {
                    ResetUpgradeMenuState();
                    return null;
                }

                statusText = check[2];
                if (UpgradeUiText.LooksLikeAddUntilNextStage(check[0]))
                {
                    _upgradeAddText = check[0];
                    _addButtonVerified = true;
                }

                if (UpgradeUiText.LooksLikeUpgradeButton(check[1]))
                {
                    _upgradeUpgradeText = check[1];
                    _upgradeButtonVerified = true;
                }
            }

            titleText = _upgradeTitleText;
            addText = _upgradeAddText;
            upgradeText = _upgradeUpgradeText;
        }

        int? currentLevel = UpgradeUiText.TryParseLevel(levelText, out var current) ? current : null;
        int? previewLevel = UpgradeUiText.TryParseLevel(previewText, out var preview) ? preview : null;
        var atLimit = UpgradeUiText.LooksLikeUpgradeLimit(statusText) || UpgradeUiText.LooksLikeMax(xpText);
        var materials = new List<UpgradeMaterialCounter>();
        for (var i = 0; i < materialRects.Count; i++)
        {
            var text = materialsStart + i < texts.Length ? texts[materialsStart + i] : string.Empty;
            materials.Add(UpgradeUiText.TryParseCounter(text, out var selected, out var owned)
                ? new UpgradeMaterialCounter(text.Trim(), selected, owned)
                : new UpgradeMaterialCounter(text.Trim(), null, null));
        }

        var creditsText = creditsIndex >= 0 && creditsIndex < texts.Length
            ? texts[creditsIndex]
            : string.Empty;
        long? creditsOwned = null;
        long? creditsRequired = null;
        if (hasCredits && UpgradeUiText.TryParseCounter(creditsText, out var ownedCredits, out var requiredCredits))
        {
            creditsOwned = ownedCredits;
            creditsRequired = requiredCredits;
        }

        return new UpgradeMenuSnapshot(
            titleText,
            _upgradeSetKey,
            _upgradeSlotNumber,
            currentLevel,
            previewLevel,
            xpText,
            statusText,
            addText,
            upgradeText,
            atLimit,
            materials,
            creditsText.Trim(),
            creditsOwned,
            creditsRequired);
    }

    public async Task<UpgradeStepResult> PressAddUntilNextStageAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var layout = GetUpgradeLayout();
        if (layout is null || layout.AddButtonRect.Length < 4)
        {
            return UpgradeStepResult.UiError("profile is missing the upgrade layout (addButtonRect).");
        }

        // The button label and position do not change while the menu stays open: OCR it once
        // per menu session instead of before every press.
        if (!_addButtonVerified)
        {
            var label = await RecognizeStandardRectAsync(layout.AddButtonRect, 2, cancellationToken).ConfigureAwait(false);
            if (!UpgradeUiText.LooksLikeAddUntilNextStage(label))
            {
                return UpgradeStepResult.UiError($"Add until next stage button was not found in the Enhance menu (OCR '{label}').");
            }

            _addButtonVerified = true;
        }

        await ClickPointWithHoverAsync(Center(layout.AddButtonRect), cancellationToken).ConfigureAwait(false);
        return UpgradeStepResult.Success();
    }

    public async Task<UpgradeStepResult> PressUpgradeAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var layout = GetUpgradeLayout();
        if (layout is null || layout.UpgradeButtonRect.Length < 4)
        {
            return UpgradeStepResult.UiError("profile is missing the upgrade layout (upgradeButtonRect).");
        }

        if (!_upgradeButtonVerified)
        {
            var label = await RecognizeStandardRectAsync(layout.UpgradeButtonRect, 2, cancellationToken).ConfigureAwait(false);
            if (!UpgradeUiText.LooksLikeUpgradeButton(label))
            {
                return UpgradeStepResult.UiError($"Upgrade button was not found in the Enhance menu (OCR '{label}').");
            }

            _upgradeButtonVerified = true;
        }

        await ClickPointWithHoverAsync(Center(layout.UpgradeButtonRect), cancellationToken).ConfigureAwait(false);
        return UpgradeStepResult.Success();
    }

    public async Task<UpgradeStepResult> CloseUpgradeMenuAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var layout = GetUpgradeLayout();
        if (layout is null || layout.CloseButtonRect.Length < 4)
        {
            return UpgradeStepResult.UiError("profile is missing the upgrade layout (closeButtonRect).");
        }

        for (var attempt = 1; attempt <= 2; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Log($"upgrade: closing the Enhance menu (click {attempt}/2)");
            await ClickPointWithHoverAsync(Center(layout.CloseButtonRect), cancellationToken).ConfigureAwait(false);
            var deadline = Environment.TickCount64 + UpgradeMenuCloseTimeoutMs;
            var missingPolls = 0;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var snapshot = await ReadUpgradeMenuAsync(cancellationToken).ConfigureAwait(false);
                if (snapshot is null)
                {
                    missingPolls++;
                    if (missingPolls >= 2)
                    {
                        return UpgradeStepResult.Success();
                    }
                }
                else
                {
                    missingPolls = 0;
                }

                if (Environment.TickCount64 >= deadline)
                {
                    break;
                }

                await Task.Delay(UpgradeMenuPollMs, cancellationToken).ConfigureAwait(false);
            }
        }

        return UpgradeStepResult.UiError("Enhance upgrade menu did not close after clicking its close button.");
    }

    private UpgradeLayout? GetUpgradeLayout()
    {
        GetScanner();
        return _profile!.Upgrade;
    }

    private async Task<string> RecognizeStandardRectAsync(int[] standardRect, int attempts, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        GetScanner();
        var profile = _profile!;
        var text = string.Empty;
        for (var attempt = 0; attempt < Math.Max(1, attempts); attempt++)
        {
            if (attempt > 0)
            {
                await Task.Delay(120, cancellationToken).ConfigureAwait(false);
            }

            using var frame = _window!.CaptureFrame(_window.ClientScreenRect);
            using var bitmap = frame.ToBitmap();
            var rect = Rectangle.FromLTRB(standardRect[0], standardRect[1], standardRect[2], standardRect[3]);
            var pixel = FilterProbe.ScaleRect(profile, bitmap.Size, rect);
            var results = _recognizer!.Recognize(bitmap, new[] { pixel });
            text = string.Join(" ", results.Select(result => result.Text?.Trim() ?? string.Empty).Where(t => t.Length > 0));
            if (text.Length > 0)
            {
                break;
            }
        }

        return text;
    }

    /// <summary>OCRs several standard-screen rectangles in one capture; one string per rectangle, in order.</summary>
    private string[] RecognizeStandardRects(IReadOnlyList<int[]> standardRects)
    {
        using var frame = _window!.CaptureFrame(_window.ClientScreenRect);
        using var bitmap = frame.ToBitmap();
        var profile = _profile!;
        var pixels = standardRects
            .Select(rect => FilterProbe.ScaleRect(profile, bitmap.Size, Rectangle.FromLTRB(rect[0], rect[1], rect[2], rect[3])))
            .ToArray();
        var results = _recognizer!.Recognize(bitmap, pixels);
        var texts = new string[standardRects.Count];
        for (var i = 0; i < texts.Length; i++)
        {
            texts[i] = i < results.Count ? (results[i].Text ?? string.Empty).Trim() : string.Empty;
        }

        return texts;
    }

    /// <summary>
    /// Moves the cursor onto the target, waits for the game to process the hover, then clicks with
    /// a hold long enough to register (same input pattern as the tune screens).
    /// </summary>
    private async Task ClickPointWithHoverAsync(int[] standardPoint, CancellationToken cancellationToken)
    {
        var profile = GetProfile();
        var screen = ToScreenPoint(standardPoint);
        _window!.MoveCursor(screen);
        await Task.Delay(70, cancellationToken).ConfigureAwait(false);
        _window.LeftClickCurrent(Math.Max(140, profile.ClickDelayMs));
        await Task.Delay(40, cancellationToken).ConfigureAwait(false);
    }

    private static int[] Center(int[] rect)
    {
        return [(rect[0] + rect[2]) / 2, (rect[1] + rect[3]) / 2];
    }

    private async Task<string?> EnsureAgentOnScreenAsync(string targetAgentKey, CancellationToken cancellationToken)
    {
        var navigator = GetNavigator();
        var cPresses = 0;
        var baseClicks = 0;
        var unknownReads = 0;
        for (var attempt = 0; attempt < 16; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var state = await navigator.DetectAsync(cancellationToken).ConfigureAwait(false);
            switch (state.Kind)
            {
                case GameScreenKind.AgentDetails:
                    if (string.Equals(state.AgentKey, targetAgentKey, StringComparison.OrdinalIgnoreCase))
                    {
                        return null;
                    }

                    return await CycleToAgentAsync(targetAgentKey, state.AgentKey!, cancellationToken).ConfigureAwait(false);
                case GameScreenKind.CharacterMenu:
                    if (baseClicks >= 2)
                    {
                        return "the character menu did not open the Base Stats screen after clicking Base";
                    }

                    Log("equip: clicking Base on the character menu");
                    if (!ClickProfilePoint("characterMenuBaseButton"))
                    {
                        return "profile is missing characterMenuBaseButton point";
                    }

                    baseClicks++;
                    await WaitForScreenAsync(
                        "equip.screen.base_stats",
                        screen => screen.Kind == GameScreenKind.AgentDetails,
                        cancellationToken).ConfigureAwait(false);
                    break;
                case GameScreenKind.EquipmentOverview:
                    Log("equip: clicking Base Stats tab to read the agent name");
                    if (!ClickProfilePoint("baseStatsTab"))
                    {
                        return "profile is missing baseStatsTab point";
                    }

                    await WaitForScreenAsync(
                        "equip.screen.agent_details",
                        screen => screen.Kind == GameScreenKind.AgentDetails,
                        cancellationToken).ConfigureAwait(false);
                    break;
                case GameScreenKind.SlotList:
                    Log("equip: returning from the slot list (ESC)");
                    _window!.PressEscape();
                    _slotListOpen = false;
                    await WaitForScreenAsync(
                        "equip.screen.leave_slot_list",
                        screen => screen.Kind != GameScreenKind.SlotList,
                        cancellationToken).ConfigureAwait(false);
                    break;
                case GameScreenKind.Storage:
                    Log("equip: leaving Drive Disc storage (ESC) to reach the in-game screen");
                    _window!.PressEscape();
                    await WaitForScreenAsync(
                        "equip.screen.leave_storage",
                        screen => screen.Kind != GameScreenKind.Storage,
                        cancellationToken).ConfigureAwait(false);
                    break;
                case GameScreenKind.InGame:
                    if (cPresses >= 2)
                    {
                        return "pressing C in the in-game screen did not open the character menu";
                    }

                    Log("equip: opening the character screen (C)");
                    _window!.PressKey('C');
                    cPresses++;
                    await WaitForScreenAsync(
                        "equip.screen.character_menu",
                        screen => screen.Kind is GameScreenKind.CharacterMenu or GameScreenKind.AgentDetails,
                        cancellationToken,
                        timeoutMs: 3500).ConfigureAwait(false);
                    break;
                default:
                    unknownReads++;
                    if (unknownReads >= 5)
                    {
                        return "could not recognize the current screen (open the in-game screen or the character screen and retry)";
                    }

                    await Task.Delay(400, cancellationToken).ConfigureAwait(false);
                    break;
            }
        }

        return "could not reach the agent Base Stats screen";
    }

    private async Task<string?> CycleToAgentAsync(string targetAgentKey, string startAgentKey, CancellationToken cancellationToken)
    {
        var profile = GetProfile();
        if (!profile.Points.TryGetValue("agentBarRightArrow", out var arrow) || arrow.Length < 2)
        {
            return "profile is missing agentBarRightArrow point";
        }

        var current = startAgentKey;
        var consecutiveFails = 0;
        var sameStreak = 0;
        for (var step = 1; step <= MaxAgentArrowSteps; step++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Log($"equip: switching agent (step {step}, currently {current})");
            ClickPoint(arrow);
            await Task.Delay(450, cancellationToken).ConfigureAwait(false);
            var key = await GetNavigator().ReadAgentHeaderAsync(cancellationToken).ConfigureAwait(false);
            if (key is null)
            {
                consecutiveFails++;
                if (consecutiveFails >= 12)
                {
                    return "agent name header was unreadable for 12 agent switches in a row";
                }

                continue;
            }

            consecutiveFails = 0;
            if (string.Equals(key, targetAgentKey, StringComparison.OrdinalIgnoreCase))
            {
                Log($"equip: agent {targetAgentKey} selected after {step} step(s)");
                return null;
            }

            if (string.Equals(key, current, StringComparison.OrdinalIgnoreCase))
            {
                // The name may not have refreshed yet, or the bar did not move. Re-read once.
                await Task.Delay(250, cancellationToken).ConfigureAwait(false);
                var reread = await GetNavigator().ReadAgentHeaderAsync(cancellationToken).ConfigureAwait(false);
                if (reread is not null)
                {
                    key = reread;
                    if (string.Equals(key, targetAgentKey, StringComparison.OrdinalIgnoreCase))
                    {
                        Log($"equip: agent {targetAgentKey} selected after {step} step(s)");
                        return null;
                    }
                }

                if (string.Equals(key, current, StringComparison.OrdinalIgnoreCase))
                {
                    sameStreak++;
                    if (sameStreak >= 3)
                    {
                        return $"agent '{targetAgentKey}' not found in the agent bar after {step} step(s) (stopped at '{key}'; the agent may not be owned)";
                    }

                    continue;
                }
            }
            else
            {
                sameStreak = 0;
            }

            if (string.Equals(key, startAgentKey, StringComparison.OrdinalIgnoreCase))
            {
                return $"agent '{targetAgentKey}' not found in the agent bar (walked {step} step(s) back to '{startAgentKey}'; the agent may not be owned)";
            }

            current = key;
        }

        return $"agent '{targetAgentKey}' not found after {MaxAgentArrowSteps} right-arrow steps in the agent bar";
    }

    private async Task<string> RecognizeRectAsync(string key, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_profile!.Rectangles.TryGetValue(key, out var coords) || coords.Length < 4)
        {
            return string.Empty;
        }

        var text = string.Empty;
        for (var attempt = 0; attempt < 4; attempt++)
        {
            if (attempt > 0)
            {
                await Task.Delay(120, cancellationToken).ConfigureAwait(false);
            }

            using var frame = _window!.CaptureFrame(_window.ClientScreenRect);
            using var bitmap = frame.ToBitmap();
            var rect = Rectangle.FromLTRB(coords[0], coords[1], coords[2], coords[3]);
            var pixel = FilterProbe.ScaleRect(_profile, bitmap.Size, rect);
            var results = _recognizer!.Recognize(bitmap, new[] { pixel });
            text = string.Join(" ", results.Select(result => result.Text?.Trim() ?? string.Empty).Where(t => t.Length > 0));
            if (text.Length > 0)
            {
                break;
            }
        }

        return text;
    }

    private async Task<bool> OpenEquipmentTabAsync(CancellationToken cancellationToken)
    {
        var profile = GetProfile();
        if (!profile.Points.TryGetValue("equipmentTab", out var tabPoint) || tabPoint.Length < 2)
        {
            throw new InvalidOperationException("profile is missing equipmentTab point");
        }

        for (var attempt = 1; attempt <= MaxOpenAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Log($"equip: clicking Equipment tab (attempt {attempt}/{MaxOpenAttempts})");
            if (await UiPanelWaits.ClickAndWaitForPanelChangeAsync(
                _window!, profile, ToScreenPoint(tabPoint), UiPanelWaits.EquipmentTabProbe, cancellationToken).ConfigureAwait(false))
            {
                return true;
            }

            if (attempt < MaxOpenAttempts)
            {
                Log("equip: Equipment tab did not change the panel; retrying the click");
                await Task.Delay(200, cancellationToken).ConfigureAwait(false);
            }
        }

        return false;
    }

    private async Task<GameScreenState> WaitForScreenAsync(
        string action,
        Func<GameScreenState, bool> accept,
        CancellationToken cancellationToken,
        int timeoutMs = ScreenResponseTimeoutMs)
    {
        var watch = Stopwatch.StartNew();
        var polls = 0;
        GameScreenState state;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            polls++;
            state = await GetNavigator().DetectAsync(cancellationToken).ConfigureAwait(false);
            if (accept(state))
            {
                RecordWait(action, watch.ElapsedMilliseconds, polls, timedOut: false);
                return state;
            }

            if (watch.ElapsedMilliseconds >= timeoutMs)
            {
                RecordWait(action, watch.ElapsedMilliseconds, polls, timedOut: true);
                return state;
            }

            await Task.Delay(ScreenPollMs, cancellationToken).ConfigureAwait(false);
        }
    }

    private void RecordWait(string action, long elapsedMs, int polls, bool timedOut)
    {
        try
        {
            _telemetry?.Record(action, elapsedMs, polls, timedOut);
        }
        catch
        {
        }
    }

    private async Task<bool> OpenSlotListAsync(int slotNumber, CancellationToken cancellationToken)
    {
        var profile = GetProfile();
        var slotKey = $"discSlot{slotNumber}";
        if (!profile.Points.TryGetValue(slotKey, out var slotPoint) || slotPoint.Length < 2)
        {
            throw new InvalidOperationException($"profile is missing {slotKey} point");
        }

        if (!profile.Rectangles.TryGetValue("discGridRect", out var gridCoords) || gridCoords.Length < 4)
        {
            throw new InvalidOperationException("profile is missing discGridRect rectangle");
        }

        var gridProbe = Rectangle.FromLTRB(gridCoords[0], gridCoords[1], gridCoords[2], gridCoords[3]);
        var listOpened = false;
        for (var attempt = 0; attempt < MaxOpenAttempts && !listOpened; attempt++)
        {
            if (attempt > 0)
            {
                Log($"equip: slot {slotNumber} disc list still closed, retrying slot click ({attempt + 1}/{MaxOpenAttempts})");
                await Task.Delay(300, cancellationToken).ConfigureAwait(false);
            }

            Log($"equip: clicking slot {slotNumber}");
            listOpened = await UiPanelWaits.ClickAndWaitForPanelChangeAsync(
                _window!, profile, ToScreenPoint(slotPoint), gridProbe, cancellationToken).ConfigureAwait(false);
        }

        if (listOpened)
        {
            Log($"equip: slot {slotNumber} disc list opened");
        }

        return listOpened;
    }

    private bool ClickProfilePoint(string key)
    {
        var profile = GetProfile();
        if (!profile.Points.TryGetValue(key, out var point) || point.Length < 2)
        {
            return false;
        }

        ClickPoint(point);
        return true;
    }

    private void ClickPoint(int[] standardPoint)
    {
        var profile = GetProfile();
        _window!.LeftClick(ToScreenPoint(standardPoint), Math.Max(0, profile.ClickDelayMs));
    }

    private Point ToScreenPoint(int[] profilePoint)
    {
        var profile = GetProfile();
        var x = (int)Math.Round(profilePoint[0] * _window!.ClientScreenRect.Width / (double)profile.StandardScreen[0]);
        var y = (int)Math.Round(profilePoint[1] * _window.ClientScreenRect.Height / (double)profile.StandardScreen[1]);
        return new Point(
            Math.Clamp(_window.ClientScreenRect.X + x, _window.ClientScreenRect.X, _window.ClientScreenRect.Right - 1),
            Math.Clamp(_window.ClientScreenRect.Y + y, _window.ClientScreenRect.Y, _window.ClientScreenRect.Bottom - 1));
    }

    private EquipmentScanner GetScanner()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(GameEquipmentActionSource));
            }

            if (_scanner is not null && _window is not null && _profile is not null && _recognizer is not null)
            {
                return _scanner;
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
            var agentProfile = profiles.Find("agent-en-1920x1080")
                ?? throw new InvalidOperationException("Layout profile agent-en-1920x1080 is required for equip execution.");
            var warehouseProfile = profiles.Find("warehouse-en-1920x1080") ?? agentProfile;
            var device = new GameFilterDevice(window, agentProfile, recognizer);
            var filterController = new DriveDiscFilterController(
                device,
                warehouseProfile,
                agentProfile,
                _catalogs,
                _log,
                telemetry: _telemetry);
            var scanner = new EquipmentScanner(window, agentProfile, _catalogs, recognizer, _log, filterController);
            _recognizer = recognizer;
            _profile = agentProfile;
            _filterController = filterController;
            _navigator = new GameScreenNavigator(window, agentProfile, warehouseProfile, _catalogs, recognizer, _log);
            _scanner = scanner;
            _window = window;
            return scanner;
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
            Log("equip: warning: the game window did not come to the foreground; input may not reach the game");
        }
    }

    private ScanProfile GetProfile()
    {
        GetScanner();
        return _profile!;
    }

    private GameScreenNavigator GetNavigator()
    {
        GetScanner();
        return _navigator!;
    }

    private void ResetSession()
    {
        _sessionAgent = null;
        _sessionSlot = 0;
        _slotListOpen = false;
        _enhanceButtonVerified = false;
        ResetUpgradeMenuCache();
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

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _scanner = null;
            _filterController = null;
            _navigator = null;
            _recognizer?.Dispose();
            _recognizer = null;
            _window?.Dispose();
            _window = null;
            _profile = null;
        }
    }
}
