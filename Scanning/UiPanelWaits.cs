using System.Diagnostics;
using System.Drawing;

namespace ZZZManager.Scanning;

/// <summary>
/// Waits for UI transitions on the agent Details / Equipment screens. The change baseline is
/// captured <em>before</em> the click: a fast tab switch can finish during the click hold, and a
/// baseline taken afterwards would miss the change entirely. After a change is detected the
/// helper polls the probe region until it stops changing so the next click never lands while the
/// previous animation is still running (for example, clicking a disc slot while the Equipment tab
/// is still sliding in). There is no fixed settle period: a fast transition returns as soon as the
/// region is stable.
/// </summary>
internal static class UiPanelWaits
{
    /// <summary>Upper bound for waiting until the probe region stops changing after a transition.</summary>
    public const int StabilityWaitMs = 1000;

    private const int StablePolls = 2;
    private const int ProbeStride = 4;

    // Probe rectangles in standard 1920x1080 profile coordinates.
    /// <summary>Right-hand content area: Base Stats info card vs. Equipment wheel.</summary>
    public static readonly Rectangle EquipmentTabProbe = new(600, 60, 1300, 880);

    /// <summary>Selected-disc detail panel (name, level, stats).</summary>
    public static readonly Rectangle DetailPanelProbe = new(600, 100, 400, 520);

    /// <summary>
    /// Clicks <paramref name="screenPoint"/> and returns true when <paramref name="probeStandardRect"/>
    /// changes within the profile load timeout. Waits for the transition to settle before returning.
    /// </summary>
    public static async Task<bool> ClickAndWaitForPanelChangeAsync(
        GameWindow window,
        ScanProfile profile,
        Point screenPoint,
        Rectangle probeStandardRect,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(profile);

        var probeRect = ScaleStandardRect(profile, window.ClientScreenRect.Size, probeStandardRect);
        var baseline = CaptureProbeSignature(window, probeRect);
        window.LeftClick(screenPoint, Math.Max(0, profile.ClickDelayMs));

        var timeout = Math.Max(400, profile.LoadTimeoutMs);
        var poll = Math.Max(10, profile.LoadPollMs);
        var watch = Stopwatch.StartNew();
        while (watch.ElapsedMilliseconds < timeout)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Delay(poll, cancellationToken).ConfigureAwait(false);
            var current = CaptureProbeSignature(window, probeRect);
            if (!WarehousePanelChangeProbe.Compare(baseline, current).Changed)
            {
                continue;
            }

            await WaitForTransitionSettleAsync(window, profile, probeRect, cancellationToken).ConfigureAwait(false);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Moves the cursor to <paramref name="wheelScreenPoint"/> and scrolls the disc list by
    /// <paramref name="notches"/> wheel notches. Each notch is sent separately and verified to
    /// have moved the list before the next one is sent (a notch dropped while the previous scroll
    /// is still animating is retried). Returns false when the list did not move at all, i.e. it is
    /// already at the bottom.
    /// <para>
    /// When the profile defines a list scrollbar (<c>scrollBarTop</c>/<c>scrollBarBottom</c>), the
    /// thumb displacement measured by <see cref="WarehouseScrollbarProbe"/> is the source of truth:
    /// the grid itself contains hover/selection animations that change pixels even when the list
    /// is parked at the bottom, which made a pixel-probe-only check report phantom extra pages.
    /// If no thumb is visible the list fits its viewport (nothing to scroll). The grid-probe
    /// fallback remains for profiles without scrollbar points.
    /// </para>
    /// </summary>
    public static async Task<bool> ScrollListByNotchesAsync(
        GameWindow window,
        ScanProfile profile,
        Point wheelScreenPoint,
        Rectangle probeStandardRect,
        int notches,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(profile);

        window.MoveCursor(wheelScreenPoint);
        await Task.Delay(100, cancellationToken).ConfigureAwait(false);

        var visibleRows = Math.Max(1, profile.VisibleRows);
        var useScrollbar = profile.Points.ContainsKey("scrollBarTop")
            && profile.Points.ContainsKey("scrollBarBottom");
        var probeRect = useScrollbar
            ? Rectangle.Empty
            : ScaleStandardRect(profile, window.ClientScreenRect.Size, probeStandardRect);
        var count = Math.Max(1, notches);
        var poll = Math.Max(15, profile.LoadPollMs);
        var tickDelay = Math.Max(20, profile.ScrollTickDelayMs);
        const int NotchTimeoutMs = 450;
        var movedAny = false;

        for (var i = 0; i < count; i++)
        {
            var moved = false;
            for (var attempt = 0; attempt < 3 && !moved; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (useScrollbar)
                {
                    WarehouseScrollbarThumb? before = null;
                    for (var wait = 0; wait < 3 && before is null; wait++)
                    {
                        if (TryReadThumb(window, profile, out var thumb))
                        {
                            before = thumb;
                        }
                        else
                        {
                            await Task.Delay(40, cancellationToken).ConfigureAwait(false);
                        }
                    }

                    if (before is null)
                    {
                        // No scrollbar thumb: the list fits the viewport, so there is no next page.
                        break;
                    }

                    window.MouseWheel(profile.ScrollWheelDelta);
                    var watch = Stopwatch.StartNew();
                    WarehouseScrollbarThumb? after = null;
                    while (watch.ElapsedMilliseconds < NotchTimeoutMs)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        await Task.Delay(poll, cancellationToken).ConfigureAwait(false);
                        if (!TryReadThumb(window, profile, out var current))
                        {
                            continue;
                        }

                        var decision = WarehouseScrollMotion.DecideShift(before.Value, current, visibleRows);
                        if (decision.Kind is RowShiftKind.OneRow or RowShiftKind.TwoRows)
                        {
                            after = current;
                            break;
                        }

                        // NoMove can be a dropped notch; Ambiguous can be an in-flight animation.
                        // Keep polling until the notch timeout before giving up/retrying.
                    }

                    if (after is null)
                    {
                        continue;
                    }

                    moved = true;
                    movedAny = true;
                    await WaitForThumbStableAsync(
                        window, profile, after.Value, visibleRows, poll, cancellationToken).ConfigureAwait(false);
                    await Task.Delay(tickDelay, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                var baseline = CaptureProbeSignature(window, probeRect);
                window.MouseWheel(profile.ScrollWheelDelta);

                var probeWatch = Stopwatch.StartNew();
                WarehousePanelSignature? changed = null;
                while (probeWatch.ElapsedMilliseconds < NotchTimeoutMs)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await Task.Delay(poll, cancellationToken).ConfigureAwait(false);
                    var current = CaptureProbeSignature(window, probeRect);
                    if (WarehousePanelChangeProbe.Compare(baseline, current).Changed)
                    {
                        changed = current;
                        break;
                    }
                }

                if (changed is null)
                {
                    continue;
                }

                moved = true;
                movedAny = true;
                await WaitForProbeStableAsync(window, probeRect, changed, poll, cancellationToken).ConfigureAwait(false);
                await Task.Delay(tickDelay, cancellationToken).ConfigureAwait(false);
            }

            if (!moved)
            {
                break;
            }
        }

        return movedAny;
    }

    private static bool TryReadThumb(GameWindow window, ScanProfile profile, out WarehouseScrollbarThumb thumb)
    {
        thumb = default;
        var client = window.ClientScreenRect;
        if (!WarehouseScrollbarProbe.TryGetTrackPixelRect(profile, client.Size, out var localRect))
        {
            return false;
        }

        var screenRect = new Rectangle(client.X + localRect.X, client.Y + localRect.Y, localRect.Width, localRect.Height);
        using var bitmap = window.Capture(screenRect);
        using var frame = new ProbeFrame(bitmap, localRect, client.Size, profile.StandardScreen, ownsBitmap: false);
        return WarehouseScrollbarProbe.TryRead(frame, profile, out thumb, out _);
    }

    private static async Task WaitForThumbStableAsync(
        GameWindow window,
        ScanProfile profile,
        WarehouseScrollbarThumb initial,
        int visibleRows,
        int pollMs,
        CancellationToken cancellationToken)
    {
        var current = initial;
        var stablePolls = 0;
        var watch = Stopwatch.StartNew();
        while (watch.ElapsedMilliseconds < 500)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Delay(Math.Max(15, pollMs), cancellationToken).ConfigureAwait(false);
            if (!TryReadThumb(window, profile, out var next))
            {
                stablePolls = 0;
                continue;
            }

            var decision = WarehouseScrollMotion.DecideShift(current, next, visibleRows);
            if (decision.Kind == RowShiftKind.NoMove)
            {
                stablePolls++;
                if (stablePolls >= 2)
                {
                    return;
                }
            }
            else
            {
                stablePolls = 0;
                current = next;
            }
        }
    }

    private static async Task<WarehousePanelSignature> WaitForProbeStableAsync(
        GameWindow window,
        Rectangle probeRect,
        WarehousePanelSignature initial,
        int pollMs,
        CancellationToken cancellationToken)
    {
        var current = initial;
        var stablePolls = 0;
        var watch = Stopwatch.StartNew();
        while (watch.ElapsedMilliseconds < 500)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Delay(Math.Max(20, pollMs), cancellationToken).ConfigureAwait(false);
            var next = CaptureProbeSignature(window, probeRect);
            if (!WarehousePanelChangeProbe.Compare(current, next).Changed)
            {
                stablePolls++;
                if (stablePolls >= 2)
                {
                    return next;
                }
            }
            else
            {
                stablePolls = 0;
                current = next;
            }
        }

        return current;
    }

    private static async Task WaitForTransitionSettleAsync(
        GameWindow window,
        ScanProfile profile,
        Rectangle probeRect,
        CancellationToken cancellationToken)
    {
        var poll = Math.Max(30, profile.LoadPollMs);
        var watch = Stopwatch.StartNew();
        var previous = CaptureProbeSignature(window, probeRect);
        var unchangedPolls = 0;
        while (watch.ElapsedMilliseconds < StabilityWaitMs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Delay(poll, cancellationToken).ConfigureAwait(false);
            var current = CaptureProbeSignature(window, probeRect);
            if (!WarehousePanelChangeProbe.Compare(previous, current).Changed)
            {
                unchangedPolls++;
                if (unchangedPolls >= StablePolls)
                {
                    return;
                }
            }
            else
            {
                unchangedPolls = 0;
            }

            previous = current;
        }
    }

    public static Rectangle ScaleStandardRect(ScanProfile profile, Size imageSize, Rectangle rect)
    {
        var scaleX = imageSize.Width / (double)profile.StandardScreen[0];
        var scaleY = imageSize.Height / (double)profile.StandardScreen[1];
        var left = (int)Math.Round(rect.Left * scaleX);
        var top = (int)Math.Round(rect.Top * scaleY);
        var right = (int)Math.Round(rect.Right * scaleX);
        var bottom = (int)Math.Round(rect.Bottom * scaleY);
        return Rectangle.FromLTRB(left, top, Math.Max(left + 1, right), Math.Max(top + 1, bottom));
    }

    private static WarehousePanelSignature CaptureProbeSignature(GameWindow window, Rectangle probeRect)
    {
        // `probeRect` is relative to the game client area; captures take screen coordinates.
        var client = window.ClientScreenRect;
        var screenRect = new Rectangle(
            client.X + probeRect.X,
            client.Y + probeRect.Y,
            probeRect.Width,
            probeRect.Height);
        using var frame = window.CaptureFrame(screenRect);
        using var bitmap = frame.ToBitmap();
        return WarehousePanelChangeProbe.Capture(bitmap, new Rectangle(Point.Empty, bitmap.Size), ProbeStride);
    }
}
