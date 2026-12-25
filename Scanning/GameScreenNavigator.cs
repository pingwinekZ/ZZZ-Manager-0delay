using System.Drawing;
using ZZZManager.Calibration;
using ZZZManager.Core;
using ZZZManager.Ocr;

namespace ZZZManager.Scanning;

/// <summary>Game screens used for navigation.</summary>
public enum GameScreenKind
{
    Unknown,
    InGame,
    Storage,
    CharacterMenu,
    AgentDetails,
    EquipmentOverview,
    SlotList,
}

/// <summary>Result of classifying the current game screen.</summary>
public sealed record GameScreenState(GameScreenKind Kind, string? AgentKey);

/// <summary>
/// Classifies the current game screen with OCR and moves between the in-game world screen and
/// the character / storage menus. The C (character) and B (storage) hotkeys only work in the
/// in-game world screen: open menus are left with ESC (the character menu also offers a Base
/// button that opens the Base Stats screen with the agent name), then the hotkey is pressed.
/// Unknown screens fail closed without sending any input.
/// </summary>
public sealed class GameScreenNavigator
{
    private const int StorageOpenTimeoutMs = 3000;
    private const int MaxScreenAttempts = 16;
    private const int MaxDriveDiscTabClicks = 3;
    private const int TabClickHoverMs = 120;
    private const int TabClickHoldMs = 140;

    private readonly GameWindow _window;
    private readonly ScanProfile _agentProfile;
    private readonly ScanProfile _warehouseProfile;
    private readonly GameCatalogs _catalogs;
    private readonly PaddleOcrRecognizer _recognizer;
    private readonly Action<string>? _log;

    public GameScreenNavigator(
        GameWindow window,
        ScanProfile agentProfile,
        ScanProfile warehouseProfile,
        GameCatalogs catalogs,
        PaddleOcrRecognizer recognizer,
        Action<string>? log = null)
    {
        _window = window;
        _agentProfile = agentProfile;
        _warehouseProfile = warehouseProfile;
        _catalogs = catalogs;
        _recognizer = recognizer;
        _log = log;
    }

    /// <summary>Reads the screen kind and, on the Base Stats screen, the agent key.</summary>
    public async Task<GameScreenState> DetectAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var frame = _window.CaptureFrame(_window.ClientScreenRect);
        using var bitmap = frame.ToBitmap();

        if (IsStorageScreen(bitmap))
        {
            return new GameScreenState(GameScreenKind.Storage, null);
        }

        var agentKey = TryReadAgentHeader(bitmap);
        if (agentKey is not null)
        {
            return new GameScreenState(GameScreenKind.AgentDetails, agentKey);
        }

        var menuText = RecognizeRects(bitmap, _agentProfile, "characterMenuBase", "characterMenuSkills", "characterMenuEquipment");
        if (EquipUiText.LooksLikeCharacterMenu(menuText))
        {
            return new GameScreenState(GameScreenKind.CharacterMenu, null);
        }

        var tabsText = RecognizeRect(bitmap, _agentProfile, "bottomTabs", out _);
        if (EquipUiText.LooksLikeBottomTabs(tabsText))
        {
            return new GameScreenState(GameScreenKind.EquipmentOverview, null);
        }

        if (EquipUiText.LooksLikeSlotListBar(tabsText))
        {
            return new GameScreenState(GameScreenKind.SlotList, null);
        }

        var buttonText = RecognizeRect(bitmap, _agentProfile, "equipActionButton", out _);
        if (EquipUiText.ParseActionButton(buttonText) != EquipActionButton.Unknown)
        {
            return new GameScreenState(GameScreenKind.SlotList, null);
        }

        var hints = RecognizeRects(bitmap, _agentProfile, "worldCameraHint", "worldShortcutHint");
        if (EquipUiText.LooksLikeInGameScreen(hints))
        {
            return new GameScreenState(GameScreenKind.InGame, null);
        }

        return new GameScreenState(GameScreenKind.Unknown, null);
    }

    /// <summary>Reads the agent name header on the Base Stats screen (null when unreadable).</summary>
    public Task<string?> ReadAgentHeaderAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var frame = _window.CaptureFrame(_window.ClientScreenRect);
        using var bitmap = frame.ToBitmap();
        return Task.FromResult(TryReadAgentHeader(bitmap));
    }

    /// <summary>
    /// Makes the Drive Disc storage screen visible. Returns null on success or an error message.
    /// Leaves known menus with ESC and opens storage with B only from the in-game world screen.
    /// Unknown screens fail closed with no key press.
    /// </summary>
    public async Task<string?> EnsureStorageOpenAsync(CancellationToken cancellationToken)
    {
        var unknownReads = 0;
        for (var attempt = 0; attempt < MaxScreenAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var state = await DetectAsync(cancellationToken).ConfigureAwait(false);
            switch (state.Kind)
            {
                case GameScreenKind.Storage:
                    return null;
                case GameScreenKind.InGame:
                    Log("nav: pressing B to open Drive Disc storage");
                    _window.PressKey('B');
                    return await WaitForStorageAsync(cancellationToken).ConfigureAwait(false);
                case GameScreenKind.CharacterMenu:
                case GameScreenKind.AgentDetails:
                case GameScreenKind.EquipmentOverview:
                case GameScreenKind.SlotList:
                    unknownReads = 0;
                    Log($"nav: leaving the {state.Kind} screen (ESC)");
                    _window.PressEscape();
                    await Task.Delay(600, cancellationToken).ConfigureAwait(false);
                    break;
                default:
                {
                    // Storage may be open on another tab (for example W-Engine Storage): click the
                    // Drive Disc tab and wait for the Drive Disc storage title.
                    string title;
                    using (var frame = _window.CaptureFrame(_window.ClientScreenRect))
                    using (var bitmap = frame.ToBitmap())
                    {
                        title = ReadWarehouseTitle(bitmap);
                    }

                    if (DismantleUiText.LooksLikeOtherStorageTitle(title))
                    {
                        Log($"nav: storage is open on another tab ('{title}'); clicking the Drive Disc tab");
                        await ClickDriveDiscTabAsync(cancellationToken).ConfigureAwait(false);
                        return await WaitForStorageAsync(cancellationToken).ConfigureAwait(false);
                    }

                    unknownReads++;
                    if (unknownReads >= 5)
                    {
                        return "current screen was not recognized (open the in-game screen and retry; no input was sent).";
                    }

                    await Task.Delay(400, cancellationToken).ConfigureAwait(false);
                    break;
                }
            }
        }

        return "could not reach Drive Disc storage (the in-game screen was not detected).";
    }

    private async Task<string?> WaitForStorageAsync(CancellationToken cancellationToken)
    {
        var deadline = Environment.TickCount64 + StorageOpenTimeoutMs;
        var tabClicks = 0;
        while (Environment.TickCount64 < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var frame = _window.CaptureFrame(_window.ClientScreenRect);
            using var bitmap = frame.ToBitmap();
            if (IsStorageScreen(bitmap))
            {
                return null;
            }

            // Pressing B opens storage on its last used tab, which can be W-Engine Storage or
            // another tab. Click the Drive Disc tab and wait for the Drive Disc storage title.
            var title = ReadWarehouseTitle(bitmap);
            if (DismantleUiText.LooksLikeOtherStorageTitle(title))
            {
                if (tabClicks >= MaxDriveDiscTabClicks)
                {
                    return $"Drive Disc storage did not open: the Drive Disc tab was clicked {tabClicks} times but the storage still shows '{title}'.";
                }

                tabClicks++;
                Log($"nav: storage opened on another tab ('{title}'); clicking the Drive Disc tab (click {tabClicks}/{MaxDriveDiscTabClicks})");
                await ClickDriveDiscTabAsync(cancellationToken).ConfigureAwait(false);
                deadline = Environment.TickCount64 + StorageOpenTimeoutMs;
                continue;
            }

            await Task.Delay(150, cancellationToken).ConfigureAwait(false);
        }

        var final = await DetectAsync(cancellationToken).ConfigureAwait(false);
        return tabClicks > 0
            ? $"Drive Disc storage did not open after clicking the Drive Disc tab (current screen: {final.Kind})."
            : $"Drive Disc storage did not open after pressing B in the in-game screen (current screen: {final.Kind}).";
    }

    private string ReadWarehouseTitle(Bitmap bitmap)
    {
        if (!_warehouseProfile.Rectangles.ContainsKey("warehouseTitle"))
        {
            return string.Empty;
        }

        return RecognizeRect(bitmap, _warehouseProfile, "warehouseTitle", out _);
    }

    private async Task ClickDriveDiscTabAsync(CancellationToken cancellationToken)
    {
        if (!_warehouseProfile.Points.TryGetValue("driveDiscTab", out var standard) || standard.Length < 2)
        {
            Log("nav: warning: warehouse profile has no driveDiscTab point; cannot switch the storage tab");
            return;
        }

        var rect = _window.ClientScreenRect;
        var screen = new Point(
            Math.Clamp(rect.X + (int)Math.Round(standard[0] * rect.Width / (double)_warehouseProfile.StandardScreen[0]), rect.X, rect.Right - 1),
            Math.Clamp(rect.Y + (int)Math.Round(standard[1] * rect.Height / (double)_warehouseProfile.StandardScreen[1]), rect.Y, rect.Bottom - 1));
        _window.MoveCursor(screen);
        await Task.Delay(TabClickHoverMs, cancellationToken).ConfigureAwait(false);
        _window.LeftClickCurrent(Math.Max(TabClickHoldMs, _warehouseProfile.ClickDelayMs));
        await Task.Delay(150, cancellationToken).ConfigureAwait(false);
    }

    private bool IsStorageScreen(Bitmap bitmap)
    {
        if (!_warehouseProfile.Rectangles.TryGetValue("warehouseTitle", out _))
        {
            return false;
        }

        var text = RecognizeRect(bitmap, _warehouseProfile, "warehouseTitle", out var score);
        if (text.Length == 0)
        {
            return false;
        }

        var probe = WarehousePreflightEvaluator.EvaluateHeader(
            text,
            score,
            _warehouseProfile.VisualProbes.WarehousePreflight);
        return probe.HeaderDetected;
    }

    private string? TryReadAgentHeader(Bitmap bitmap)
    {
        if (!_agentProfile.Rectangles.TryGetValue("agentNameHeader", out _))
        {
            return null;
        }

        var header = ScaleRectangle(_agentProfile.Rectangle("agentNameHeader"), bitmap.Size);
        var result = AgentNameRecognizer.Recognize(bitmap, header, _catalogs, _recognizer);
        return result.Recognized ? result.AgentKey : null;
    }

    private string RecognizeRects(Bitmap bitmap, ScanProfile profile, params string[] keys)
    {
        var pixels = new List<Rectangle>(keys.Length);
        foreach (var key in keys)
        {
            if (!profile.Rectangles.TryGetValue(key, out var coords) || coords.Length < 4)
            {
                continue;
            }

            var rect = Rectangle.FromLTRB(coords[0], coords[1], coords[2], coords[3]);
            pixels.Add(FilterProbe.ScaleRect(profile, bitmap.Size, rect));
        }

        if (pixels.Count == 0)
        {
            return string.Empty;
        }

        var results = _recognizer.Recognize(bitmap, pixels);
        return results.Count == 0
            ? string.Empty
            : string.Join(" ", results.Select(result => result.Text?.Trim() ?? string.Empty).Where(t => t.Length > 0));
    }

    private string RecognizeRect(Bitmap bitmap, ScanProfile profile, string key, out float score)
    {
        score = 0f;
        if (!profile.Rectangles.TryGetValue(key, out var coords) || coords.Length < 4)
        {
            return string.Empty;
        }

        var rect = Rectangle.FromLTRB(coords[0], coords[1], coords[2], coords[3]);
        var pixel = FilterProbe.ScaleRect(profile, bitmap.Size, rect);
        var results = _recognizer.Recognize(bitmap, new[] { pixel });
        if (results.Count == 0)
        {
            return string.Empty;
        }

        score = results[0].Score;
        return string.Join(" ", results.Select(result => result.Text?.Trim() ?? string.Empty).Where(t => t.Length > 0));
    }

    private static Rectangle ScaleRectangle(RectangleF normalized, Size imageSize)
    {
        var x = (int)Math.Round(normalized.X * imageSize.Width);
        var y = (int)Math.Round(normalized.Y * imageSize.Height);
        var width = Math.Max(1, (int)Math.Round(normalized.Width * imageSize.Width));
        var height = Math.Max(1, (int)Math.Round(normalized.Height * imageSize.Height));
        return new Rectangle(x, y, width, height);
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
