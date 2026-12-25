using System.Drawing;
using ZZZManager.Core;
using ZZZManager.Ocr;

namespace ZZZManager.Scanning;

/// <summary>
/// Live <see cref="IDismantleActionSource"/> for dismantling discarded Drive Discs. Reaches the
/// Dismantle Drive Discs screen from the Dismantle button in Drive Disc Storage (warehouse) or in
/// the Drive Disc customization (creation) screen, reads the screens with PP-OCRv5 and clicks
/// only calibrated profile controls. Every button label is OCR'd before the click and every step
/// fails closed on a mismatch.
/// </summary>
public sealed class GameDismantleActionSource : IDismantleActionSource, IDisposable
{
    public const string DismantleProfileName = "dismantle-en-1920x1080";

    private const int MaxNavigationAttempts = 12;
    private const int ScreenPollMs = 150;
    private const int ScreenChangeTimeoutMs = 4500;
    private const int MaxLabelReadAttempts = 3;

    private readonly ScanOptions _options;
    private readonly GameCatalogs _catalogs;
    private readonly Action<string>? _log;
    private readonly WaitTelemetry? _telemetry;
    private readonly object _gate = new();
    private GameWindow? _window;
    private PaddleOcrRecognizer? _recognizer;
    private ScanProfile? _profile;
    private ScanProfile? _agentProfile;
    private ScanProfile? _warehouseProfile;
    private GameFilterDevice? _device;
    private GameScreenNavigator? _navigator;
    private bool _disposed;

    public GameDismantleActionSource(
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

    public async Task<DismantleScreenKind> DetectScreenAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureInit();
        var layout = Layout;
        using var frame = _device!.Capture();
        var texts = _device.Recognize(frame, new[]
        {
            Rect(layout.QuickSelectTitleRect),
            Rect(layout.ConfirmPromptLine1Rect),
            Rect(layout.ConfirmPromptLine2Rect),
            Rect(layout.ObtainedTitleRect),
            Rect(layout.TitleRect),
        });
        if (DismantleUiText.LooksLikeQuickSelectDialogTitle(texts[0]))
        {
            return DismantleScreenKind.QuickSelectDialog;
        }

        if (DismantleUiText.LooksLikeConfirmPrompt(texts[1], texts[2]))
        {
            return DismantleScreenKind.ConfirmPrompt;
        }

        if (DismantleUiText.LooksLikeObtainedTitle(texts[3]))
        {
            return DismantleScreenKind.ObtainedDialog;
        }

        if (DismantleUiText.LooksLikeDismantleScreenTitle(texts[4], out _, out _))
        {
            return DismantleScreenKind.DismantleScreen;
        }

        if (_agentProfile?.Tune is { } tune && tune.MainTitle.Length >= 4)
        {
            var mainText = RecognizeMultilineText(frame, tune.MainTitle);
            var descText = tune.PartitionDescription.Length >= 4
                ? RecognizeMultilineText(frame, tune.PartitionDescription)
                : string.Empty;
            if (TuneUiText.LooksLikeCustomizationMain(mainText) || TuneUiText.LooksLikeCustomizationMain(descText))
            {
                return DismantleScreenKind.CustomizationMain;
            }
        }

        // Storage opened on another tab (for example W-Engine Storage): the Dismantle button is
        // not there, so report Other and let navigation click the Drive Disc tab.
        if (_warehouseProfile is not null
            && _warehouseProfile.Rectangles.TryGetValue("warehouseTitle", out var stockTitleRect)
            && stockTitleRect.Length >= 4)
        {
            var stockTitles = _device.Recognize(frame, new[] { Rect(stockTitleRect) });
            var stockTitle = stockTitles.Count > 0 ? stockTitles[0] : string.Empty;
            if (DismantleUiText.LooksLikeOtherStorageTitle(stockTitle))
            {
                return DismantleScreenKind.Other;
            }
        }

        var baseState = await _navigator!.DetectAsync(cancellationToken).ConfigureAwait(false);
        return baseState.Kind switch
        {
            GameScreenKind.Storage => DismantleScreenKind.Storage,
            GameScreenKind.Unknown => DismantleScreenKind.Unknown,
            _ => DismantleScreenKind.Other,
        };
    }

    public async Task<DismantleStepResult> EnsureDismantleScreenAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureInit();
        EnsureGameForeground();
        var layout = Layout;
        var unknownReads = 0;
        for (var attempt = 0; attempt < MaxNavigationAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var kind = await DetectScreenAsync(cancellationToken).ConfigureAwait(false);
            switch (kind)
            {
                case DismantleScreenKind.DismantleScreen:
                    return DismantleStepResult.Success();
                case DismantleScreenKind.Storage:
                {
                    var click = await ClickVerifiedAsync(
                        layout.WarehouseDismantleButtonRect,
                        DismantleUiText.LooksLikeDismantleButton,
                        "Dismantle (warehouse)",
                        "Dismantle button was not found on the Drive Disc Storage screen",
                        cancellationToken).ConfigureAwait(false);
                    if (!click.Ok)
                    {
                        return click;
                    }

                    if (await WaitForScreenKindAsync(DismantleScreenKind.DismantleScreen, ScreenChangeTimeoutMs, cancellationToken).ConfigureAwait(false))
                    {
                        return DismantleStepResult.Success();
                    }

                    return DismantleStepResult.UiError(
                        "Dismantle Drive Discs screen did not open after clicking Dismantle in Drive Disc Storage.");
                }
                case DismantleScreenKind.CustomizationMain:
                {
                    var click = await ClickVerifiedAsync(
                        layout.CreationDismantleButtonRect,
                        DismantleUiText.LooksLikeDismantleButton,
                        "Dismantle (creation menu)",
                        "Dismantle button was not found on the Drive Disc creation screen",
                        cancellationToken).ConfigureAwait(false);
                    if (!click.Ok)
                    {
                        return click;
                    }

                    if (await WaitForScreenKindAsync(DismantleScreenKind.DismantleScreen, ScreenChangeTimeoutMs, cancellationToken).ConfigureAwait(false))
                    {
                        return DismantleStepResult.Success();
                    }

                    return DismantleStepResult.UiError(
                        "Dismantle Drive Discs screen did not open after clicking Dismantle on the Drive Disc creation screen.");
                }
                case DismantleScreenKind.Other:
                {
                    Log("dismantle: navigating to Drive Disc storage to open the Dismantle Drive Discs screen");
                    var navError = await _navigator!.EnsureStorageOpenAsync(cancellationToken).ConfigureAwait(false);
                    if (navError is not null)
                    {
                        return DismantleStepResult.UiError(navError);
                    }

                    unknownReads = 0;
                    break;
                }
                default:
                    unknownReads++;
                    if (unknownReads >= 5)
                    {
                        return DismantleStepResult.UiError(
                            "current screen was not recognized (open Drive Disc storage or the Drive Disc creation screen and retry; no input was sent).");
                    }

                    await DelayAsync(ScreenPollMs, cancellationToken).ConfigureAwait(false);
                    break;
            }
        }

        return DismantleStepResult.UiError("could not open the Dismantle Drive Discs screen.");
    }

    public Task<DismantleScreenSnapshot?> ReadDismantleScreenAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureInit();
        var layout = Layout;
        using var frame = _device!.Capture();
        var texts = _device.Recognize(frame, new[]
        {
            Rect(layout.TitleRect),
            Rect(layout.QuickSelectButtonRect),
            Rect(layout.DismantleButtonRect),
        });
        if (!DismantleUiText.LooksLikeDismantleScreenTitle(texts[0], out var selected, out var capacity))
        {
            return Task.FromResult<DismantleScreenSnapshot?>(null);
        }

        var snapshot = new DismantleScreenSnapshot(texts[0], selected, capacity, texts[1], texts[2]);
        return Task.FromResult<DismantleScreenSnapshot?>(snapshot);
    }

    public Task<QuickSelectSnapshot?> ReadQuickSelectAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureInit();
        var layout = Layout;
        using var frame = _device!.Capture();
        var texts = _device.Recognize(frame, new[]
        {
            Rect(layout.QuickSelectTitleRect),
            Rect(layout.SelectAllDiscardedButtonRect),
            Rect(layout.ConditionCountRect),
        });
        if (!DismantleUiText.LooksLikeQuickSelectDialogTitle(texts[0]))
        {
            return Task.FromResult<QuickSelectSnapshot?>(null);
        }

        int? count = DismantleUiText.TryParseConditionCount(texts[2], out var parsed) ? parsed : null;
        var blue = BlueFraction(frame, layout.SelectAllDiscardedButtonRect);
        var snapshot = new QuickSelectSnapshot(texts[0], texts[1], texts[2], count, blue >= layout.SelectedBlueThreshold);
        return Task.FromResult<QuickSelectSnapshot?>(snapshot);
    }

    public Task<DismantleStepResult> ClickQuickSelectAsync(CancellationToken cancellationToken)
    {
        return ClickVerifiedAsync(
            Layout.QuickSelectButtonRect,
            DismantleUiText.LooksLikeQuickSelectButton,
            "Quick Select",
            "Quick Select button was not found on the Dismantle Drive Discs screen",
            cancellationToken);
    }

    public Task<DismantleStepResult> ClickSelectAllDiscardedAsync(CancellationToken cancellationToken)
    {
        return ClickVerifiedAsync(
            Layout.SelectAllDiscardedButtonRect,
            DismantleUiText.LooksLikeSelectAllDiscarded,
            "Select all discarded",
            "Select all discarded button was not found in the Quick Select dialog",
            cancellationToken);
    }

    public Task<DismantleStepResult> ClickQuickSelectConfirmAsync(CancellationToken cancellationToken)
    {
        return ClickVerifiedAsync(
            Layout.QuickSelectConfirmButtonRect,
            DismantleUiText.LooksLikeConfirmButton,
            "Confirm (Quick Select)",
            "Confirm button was not found in the Quick Select dialog",
            cancellationToken);
    }

    public async Task<bool> CloseQuickSelectAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureInit();
        var layout = Layout;
        Log("dismantle: closing the Quick Select dialog (X)");
        await ClickRectCenterWithHoverAsync(layout.QuickSelectCloseRect, cancellationToken).ConfigureAwait(false);
        var deadline = Environment.TickCount64 + ScreenChangeTimeoutMs;
        var missing = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var snapshot = await ReadQuickSelectAsync(cancellationToken).ConfigureAwait(false);
            if (snapshot is null)
            {
                missing++;
                if (missing >= 2)
                {
                    return true;
                }
            }
            else
            {
                missing = 0;
            }

            if (Environment.TickCount64 >= deadline)
            {
                return false;
            }

            await DelayAsync(ScreenPollMs, cancellationToken).ConfigureAwait(false);
        }
    }

    public Task<DismantleStepResult> ClickDismantleAsync(CancellationToken cancellationToken)
    {
        return ClickVerifiedAsync(
            Layout.DismantleButtonRect,
            DismantleUiText.LooksLikeDismantleButton,
            "Dismantle",
            "Dismantle button was not found on the Dismantle Drive Discs screen",
            cancellationToken);
    }

    public async Task<DismantleStepResult> ClickPromptConfirmAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureInit();
        var layout = Layout;
        using (var frame = _device!.Capture())
        {
            var texts = _device.Recognize(frame, new[]
            {
                Rect(layout.ConfirmPromptLine1Rect),
                Rect(layout.ConfirmPromptLine2Rect),
                Rect(layout.PromptConfirmButtonRect),
            });
            if (!DismantleUiText.LooksLikeConfirmPrompt(texts[0], texts[1]))
            {
                return DismantleStepResult.UiError(
                    $"dismantle confirmation prompt was not found (OCR '{texts[0]}' / '{texts[1]}').");
            }

            if (!DismantleUiText.LooksLikeConfirmButton(texts[2]))
            {
                return DismantleStepResult.UiError(
                    $"Confirm button was not found on the dismantle confirmation prompt (OCR '{texts[2]}').");
            }
        }

        Log($"dismantle: clicking Confirm on the dismantle prompt at ({Center(layout.PromptConfirmButtonRect)[0]},{Center(layout.PromptConfirmButtonRect)[1]})");
        await ClickRectCenterWithHoverAsync(layout.PromptConfirmButtonRect, cancellationToken).ConfigureAwait(false);
        return DismantleStepResult.Success();
    }

    public async Task<DismantleStepResult> ClickObtainedConfirmAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureInit();
        var layout = Layout;
        using (var frame = _device!.Capture())
        {
            var texts = _device.Recognize(frame, new[]
            {
                Rect(layout.ObtainedTitleRect),
                Rect(layout.ObtainedConfirmButtonRect),
            });
            if (!DismantleUiText.LooksLikeObtainedTitle(texts[0]))
            {
                return DismantleStepResult.UiError($"Obtained screen was not found (OCR '{texts[0]}').");
            }

            if (!DismantleUiText.LooksLikeConfirmButton(texts[1]))
            {
                return DismantleStepResult.UiError(
                    $"Confirm button was not found on the Obtained screen (OCR '{texts[1]}').");
            }
        }

        Log($"dismantle: clicking Confirm on the Obtained screen at ({Center(layout.ObtainedConfirmButtonRect)[0]},{Center(layout.ObtainedConfirmButtonRect)[1]})");
        await ClickRectCenterWithHoverAsync(layout.ObtainedConfirmButtonRect, cancellationToken).ConfigureAwait(false);
        return DismantleStepResult.Success();
    }

    private async Task<DismantleStepResult> ClickVerifiedAsync(
        int[] rect,
        Func<string?, bool> looksLike,
        string buttonName,
        string notFoundMessage,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var label = await RecognizeStandardRectAsync(rect, MaxLabelReadAttempts, cancellationToken).ConfigureAwait(false);
        if (!looksLike(label))
        {
            return DismantleStepResult.UiError($"{notFoundMessage} (OCR '{label}').");
        }

        Log($"dismantle: clicking {buttonName} at ({Center(rect)[0]},{Center(rect)[1]})");
        await ClickRectCenterWithHoverAsync(rect, cancellationToken).ConfigureAwait(false);
        return DismantleStepResult.Success();
    }

    private async Task<string> RecognizeStandardRectAsync(int[] rect, int attempts, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureInit();
        var text = string.Empty;
        for (var attempt = 0; attempt < Math.Max(1, attempts); attempt++)
        {
            if (attempt > 0)
            {
                await DelayAsync(120, cancellationToken).ConfigureAwait(false);
            }

            using var frame = _device!.Capture();
            var results = _device.Recognize(frame, new[] { Rect(rect) });
            text = results.Count > 0 ? results[0] : string.Empty;
            if (text.Length > 0)
            {
                break;
            }
        }

        return text;
    }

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

    private double BlueFraction(Bitmap frame, int[] standardRect)
    {
        using var probe = ProbeFrame.Full(frame, GetProfile());
        var bounds = probe.MapRect(standardRect);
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
                var pixel = probe.GetPixel(x, y);
                total++;
                if (pixel.B >= 120 && pixel.B - pixel.R >= 30 && pixel.B - pixel.G >= 10 && pixel.R < 180)
                {
                    matched++;
                }
            }
        }

        return total == 0 ? 0 : matched / (double)total;
    }

    private async Task<bool> WaitForScreenKindAsync(
        DismantleScreenKind expected,
        int timeoutMs,
        CancellationToken cancellationToken)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var kind = await DetectScreenAsync(cancellationToken).ConfigureAwait(false);
            if (kind == expected)
            {
                RecordWait($"dismantle.screen.{expected.ToString().ToLowerInvariant()}", timeoutMs, timedOut: false);
                return true;
            }

            if (Environment.TickCount64 >= deadline)
            {
                RecordWait($"dismantle.screen.{expected.ToString().ToLowerInvariant()}", timeoutMs, timedOut: true);
                return false;
            }

            await DelayAsync(ScreenPollMs, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task ClickRectCenterWithHoverAsync(int[] rect, CancellationToken cancellationToken)
    {
        var profile = GetProfile();
        var point = Center(rect);
        var screen = ToScreenPoint(point);
        _window!.MoveCursor(screen);
        await DelayAsync(120, cancellationToken).ConfigureAwait(false);
        _window.LeftClickCurrent(Math.Max(140, profile.ClickDelayMs));
        await DelayAsync(80, cancellationToken).ConfigureAwait(false);
    }

    private Point ToScreenPoint(int[] standardPoint)
    {
        var profile = GetProfile();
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

    private Task DelayAsync(int milliseconds, CancellationToken cancellationToken)
    {
        return Task.Delay(milliseconds, cancellationToken);
    }

    private void EnsureInit()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(GameDismantleActionSource));
            }

            if (_window is not null && _device is not null && _navigator is not null && _profile is not null && _warehouseProfile is not null)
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
            var agentProfile = profiles.Find("agent-en-1920x1080")
                ?? throw new InvalidOperationException("Layout profile agent-en-1920x1080 is required for dismantling discs.");
            var warehouseProfile = profiles.Find(ScanOptions.DefaultProfileName) ?? agentProfile;
            var dismantleProfile = profiles.Find(DismantleProfileName)
                ?? throw new InvalidOperationException(
                    $"Layout profile {DismantleProfileName} is required for dismantling discs.");
            if (dismantleProfile.Dismantle is null)
            {
                throw new InvalidOperationException(
                    $"Layout profile {DismantleProfileName} has no dismantle layout.");
            }

            ValidateLayout(dismantleProfile.Dismantle);
            _recognizer = recognizer;
            _profile = dismantleProfile;
            _agentProfile = agentProfile;
            _warehouseProfile = warehouseProfile;
            _device = new GameFilterDevice(window, dismantleProfile, recognizer);
            _navigator = new GameScreenNavigator(window, agentProfile, warehouseProfile, _catalogs, recognizer, _log);
            _window = window;
        }
    }

    private static void ValidateLayout(DismantleLayout layout)
    {
        var missing = new List<string>();
        void Require(string name, int[] rect)
        {
            if (rect.Length < 4)
            {
                missing.Add(name);
            }
        }

        Require("warehouseDismantleButtonRect", layout.WarehouseDismantleButtonRect);
        Require("creationDismantleButtonRect", layout.CreationDismantleButtonRect);
        Require("titleRect", layout.TitleRect);
        Require("quickSelectButtonRect", layout.QuickSelectButtonRect);
        Require("dismantleButtonRect", layout.DismantleButtonRect);
        Require("quickSelectTitleRect", layout.QuickSelectTitleRect);
        Require("selectAllDiscardedButtonRect", layout.SelectAllDiscardedButtonRect);
        Require("conditionCountRect", layout.ConditionCountRect);
        Require("quickSelectConfirmButtonRect", layout.QuickSelectConfirmButtonRect);
        Require("quickSelectCloseRect", layout.QuickSelectCloseRect);
        Require("confirmPromptLine1Rect", layout.ConfirmPromptLine1Rect);
        Require("confirmPromptLine2Rect", layout.ConfirmPromptLine2Rect);
        Require("promptConfirmButtonRect", layout.PromptConfirmButtonRect);
        Require("obtainedTitleRect", layout.ObtainedTitleRect);
        Require("obtainedConfirmButtonRect", layout.ObtainedConfirmButtonRect);
        if (missing.Count > 0)
        {
            throw new InvalidOperationException(
                $"Layout profile {DismantleProfileName} dismantle layout is missing: {string.Join(", ", missing)}.");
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
            Log("dismantle: warning: the game window did not come to the foreground; input may not reach the game");
        }
    }

    private ScanProfile GetProfile()
    {
        EnsureInit();
        return _profile!;
    }

    private DismantleLayout Layout => GetProfile().Dismantle
        ?? throw new InvalidOperationException("Layout profile has no dismantle layout.");

    private void RecordWait(string action, long elapsedMs, bool timedOut)
    {
        try
        {
            _telemetry?.Record(action, elapsedMs, polls: 1, timedOut: timedOut);
        }
        catch
        {
        }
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
            _device = null;
            _navigator = null;
            _recognizer?.Dispose();
            _recognizer = null;
            _window?.Dispose();
            _window = null;
            _profile = null;
            _agentProfile = null;
        }
    }
}
