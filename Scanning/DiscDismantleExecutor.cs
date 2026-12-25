using ZZZManager.Core;

namespace ZZZManager.Scanning;

public enum DismantleStepOutcome
{
    Ok,
    UiError,
    OcrError,
}

/// <summary>Result of one dismantle UI step.</summary>
public sealed record DismantleStepResult(DismantleStepOutcome Outcome, string? Message = null)
{
    public bool Ok => Outcome == DismantleStepOutcome.Ok;

    public static DismantleStepResult Success(string? message = null) => new(DismantleStepOutcome.Ok, message);
    public static DismantleStepResult UiError(string message) => new(DismantleStepOutcome.UiError, message);
    public static DismantleStepResult OcrError(string message) => new(DismantleStepOutcome.OcrError, message);
}

/// <summary>Screens involved in dismantling the discarded Drive Discs.</summary>
public enum DismantleScreenKind
{
    Unknown,
    DismantleScreen,
    QuickSelectDialog,
    ConfirmPrompt,
    ObtainedDialog,
    Storage,
    CustomizationMain,
    Other,
}

/// <summary>OCR snapshot of the Dismantle Drive Discs screen.</summary>
public sealed record DismantleScreenSnapshot(
    string TitleText,
    int? SelectedCount,
    int? Capacity,
    string QuickSelectText,
    string DismantleText);

/// <summary>OCR snapshot of the Quick Select dialog.</summary>
public sealed record QuickSelectSnapshot(
    string TitleText,
    string SelectAllText,
    string CountText,
    int? Count,
    bool SelectAllSelected);

/// <summary>
/// UI operations needed by <see cref="DiscDismantleExecutor"/> (fake-able for tests). Each click
/// method verifies the control label on screen first and fails closed without a click when the
/// state differs; the executor polls the snapshot methods to verify every screen change.
/// </summary>
public interface IDismantleActionSource
{
    Task<DismantleScreenKind> DetectScreenAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Opens the Dismantle Drive Discs screen: uses the Dismantle button in the Drive Disc
    /// Storage (warehouse) or in the Drive Disc customization (creation) screen, whichever is
    /// shown; other known screens are navigated to Drive Disc Storage first.
    /// </summary>
    Task<DismantleStepResult> EnsureDismantleScreenAsync(CancellationToken cancellationToken);

    /// <summary>Reads the Dismantle Drive Discs screen; null when the screen is not shown.</summary>
    Task<DismantleScreenSnapshot?> ReadDismantleScreenAsync(CancellationToken cancellationToken);

    /// <summary>Reads the Quick Select dialog; null when the dialog is not shown.</summary>
    Task<QuickSelectSnapshot?> ReadQuickSelectAsync(CancellationToken cancellationToken);

    Task<DismantleStepResult> ClickQuickSelectAsync(CancellationToken cancellationToken);

    Task<DismantleStepResult> ClickSelectAllDiscardedAsync(CancellationToken cancellationToken);

    Task<DismantleStepResult> ClickQuickSelectConfirmAsync(CancellationToken cancellationToken);

    /// <summary>Clicks the Quick Select dialog X button and waits until the dialog is gone.</summary>
    Task<bool> CloseQuickSelectAsync(CancellationToken cancellationToken);

    Task<DismantleStepResult> ClickDismantleAsync(CancellationToken cancellationToken);

    Task<DismantleStepResult> ClickPromptConfirmAsync(CancellationToken cancellationToken);

    Task<DismantleStepResult> ClickObtainedConfirmAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Dismantle executor for <c>POST /dismantle-discarded</c>. It opens the Dismantle Drive Discs
/// screen from Drive Disc Storage or from the Drive Disc creation menu, clicks Quick Select,
/// Select all discarded, Confirm and Dismantle, confirms the prompt ("There are S-Rank Drive
/// Discs among those selected. Dismantle?") and confirms the Obtained screen. Then it verifies
/// that the Dismantle screen shows 0 selected discs. Fail closed: every step is verified on
/// screen before the next input; dry run sends no game input at all.
/// </summary>
public sealed class DiscDismantleExecutor : IInstructionExecutor, IDisposable
{
    private readonly IDismantleActionSource _source;
    private readonly Func<int, CancellationToken, Task>? _delay;

    public DiscDismantleExecutor(IDismantleActionSource source, Func<int, CancellationToken, Task>? delay = null)
    {
        _source = source;
        _delay = delay;
    }

    public Action<string>? Log { get; set; }

    public int PollIntervalMs { get; set; } = 150;

    public int ScreenTimeoutMs { get; set; } = 5000;

    public int DialogTimeoutMs { get; set; } = 4000;

    public int SelectTimeoutMs { get; set; } = 1500;

    public int DismantleTimeoutMs { get; set; } = 20000;

    public int ObtainedTimeoutMs { get; set; } = 20000;

    public async Task<InstructionExecutionResult> ExecuteAsync(
        JobInstruction instruction,
        InstructionExecutionContext context,
        CancellationToken cancellationToken)
    {
        if (instruction.Action != JobAction.DismantleDiscarded)
        {
            return InstructionExecutionResult.UiError($"Not a dismantle-discarded instruction: {instruction.Action}");
        }

        if (context.DryRun)
        {
            var plan =
                "dry-run: would open Dismantle Drive Discs (from Drive Disc Storage or the Drive Disc creation menu), " +
                "click Quick Select, Select all discarded, Confirm, Dismantle, confirm the prompt and confirm Obtained; " +
                "no game input was sent.";
            Log?.Invoke($"dismantle: {plan}");
            return InstructionExecutionResult.Success(plan);
        }

        try
        {
            var ensure = await _source.EnsureDismantleScreenAsync(cancellationToken).ConfigureAwait(false);
            if (!ensure.Ok)
            {
                return Fail(ensure);
            }

            var initial = await WaitForDismantleScreenAsync(_ => true, ScreenTimeoutMs, cancellationToken).ConfigureAwait(false);
            if (initial is null)
            {
                return InstructionExecutionResult.UiError("Dismantle Drive Discs screen was not detected after opening it.");
            }

            if (initial.SelectedCount is not { } initialSelected)
            {
                return InstructionExecutionResult.OcrError(
                    $"could not read the selected disc count on the Dismantle Drive Discs screen (title '{initial.TitleText}').");
            }

            if (initialSelected != 0)
            {
                return InstructionExecutionResult.UiError(
                    $"the Dismantle Drive Discs screen already shows {initialSelected} disc(s) selected (title '{initial.TitleText}'); clear the selection before dismantling.");
            }

            Log?.Invoke($"dismantle: Dismantle Drive Discs screen open ({initial.TitleText}); clicking Quick Select");
            var quickSelect = await _source.ClickQuickSelectAsync(cancellationToken).ConfigureAwait(false);
            if (!quickSelect.Ok)
            {
                return Fail(quickSelect);
            }

            var dialog = await WaitForQuickSelectAsync(_ => true, DialogTimeoutMs, cancellationToken).ConfigureAwait(false);
            if (dialog is null)
            {
                return InstructionExecutionResult.UiError("Quick Select dialog did not open after clicking Quick Select.");
            }

            Log?.Invoke($"dismantle: Quick Select dialog open (count: {dialog.Count?.ToString() ?? "unreadable"}); clicking Select all discarded");
            QuickSelectSnapshot? selected = null;
            for (var attempt = 1; attempt <= 2; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var selectAll = await _source.ClickSelectAllDiscardedAsync(cancellationToken).ConfigureAwait(false);
                if (!selectAll.Ok)
                {
                    return Fail(selectAll);
                }

                selected = await WaitForQuickSelectAsync(
                    state => state.Count.HasValue && (state.SelectAllSelected || state.Count.Value > 0),
                    SelectTimeoutMs,
                    cancellationToken).ConfigureAwait(false);
                if (selected is not null)
                {
                    break;
                }

                Log?.Invoke($"dismantle: Select all discarded click not verified (attempt {attempt}/2); retrying");
                await DelayAsync(250, cancellationToken).ConfigureAwait(false);
            }

            if (selected is null)
            {
                var latest = await _source.ReadQuickSelectAsync(cancellationToken).ConfigureAwait(false);
                await CloseQuickSelectQuietlyAsync(cancellationToken).ConfigureAwait(false);
                if (latest is { SelectAllSelected: true, Count: null })
                {
                    return InstructionExecutionResult.OcrError(
                        $"could not read the selected disc count in the Quick Select dialog (OCR '{latest.CountText}').");
                }

                return InstructionExecutionResult.UiError(
                    "Select all discarded click could not be verified (the button did not highlight and the count stayed 0).");
            }

            if (selected.Count is not { } count)
            {
                await CloseQuickSelectQuietlyAsync(cancellationToken).ConfigureAwait(false);
                return InstructionExecutionResult.OcrError(
                    $"could not read the selected disc count in the Quick Select dialog (OCR '{selected.CountText}').");
            }

            if (count == 0)
            {
                Log?.Invoke("dismantle: Quick Select reports 0 discarded discs");
                var closed = await _source.CloseQuickSelectAsync(cancellationToken).ConfigureAwait(false);
                if (!closed)
                {
                    return InstructionExecutionResult.UiError(
                        "no Drive Discs are marked as discarded, but the Quick Select dialog did not close.");
                }

                return InstructionExecutionResult.AlreadyCorrect(
                    "no Drive Discs are marked as discarded; nothing was dismantled.");
            }

            Log?.Invoke($"dismantle: Quick Select reports {count} discarded disc(s); clicking Confirm");
            var confirmSelection = await _source.ClickQuickSelectConfirmAsync(cancellationToken).ConfigureAwait(false);
            if (!confirmSelection.Ok)
            {
                return Fail(confirmSelection);
            }

            var selectedScreen = await WaitForDismantleScreenAsync(
                snapshot => snapshot.SelectedCount == count,
                ScreenTimeoutMs,
                cancellationToken).ConfigureAwait(false);
            if (selectedScreen is null)
            {
                return InstructionExecutionResult.UiError(
                    "Dismantle Drive Discs screen did not show the selected discs after Quick Select Confirm.");
            }

            if (selectedScreen.SelectedCount is not { } shownCount)
            {
                return InstructionExecutionResult.OcrError(
                    $"could not read the selected disc count after Quick Select Confirm (title '{selectedScreen.TitleText}').");
            }

            if (shownCount != count)
            {
                return InstructionExecutionResult.UiError(
                    $"Dismantle Drive Discs screen shows {shownCount} disc(s) selected instead of {count} (title '{selectedScreen.TitleText}').");
            }

            Log?.Invoke($"dismantle: Dismantle Drive Discs screen shows {shownCount} selected; clicking Dismantle");
            var dismantle = await _source.ClickDismantleAsync(cancellationToken).ConfigureAwait(false);
            if (!dismantle.Ok)
            {
                return Fail(dismantle);
            }

            var kind = await WaitForScreenKindAsync(
                k => k is DismantleScreenKind.ConfirmPrompt or DismantleScreenKind.ObtainedDialog,
                DismantleTimeoutMs,
                cancellationToken).ConfigureAwait(false);
            if (kind == DismantleScreenKind.ConfirmPrompt)
            {
                Log?.Invoke("dismantle: confirmation prompt shown; clicking Confirm");
                var promptConfirm = await _source.ClickPromptConfirmAsync(cancellationToken).ConfigureAwait(false);
                if (!promptConfirm.Ok)
                {
                    return Fail(promptConfirm);
                }

                kind = await WaitForScreenKindAsync(
                    k => k == DismantleScreenKind.ObtainedDialog,
                    ObtainedTimeoutMs,
                    cancellationToken).ConfigureAwait(false);
            }

            if (kind != DismantleScreenKind.ObtainedDialog)
            {
                return InstructionExecutionResult.UiError(
                    $"dismantling did not reach the Obtained screen (last screen: {kind}).");
            }

            Log?.Invoke("dismantle: Obtained screen shown; clicking Confirm");
            var obtained = await _source.ClickObtainedConfirmAsync(cancellationToken).ConfigureAwait(false);
            if (!obtained.Ok)
            {
                return Fail(obtained);
            }

            var final = await WaitForDismantleScreenAsync(
                snapshot => snapshot.SelectedCount == 0,
                ScreenTimeoutMs,
                cancellationToken).ConfigureAwait(false);
            if (final is null)
            {
                return InstructionExecutionResult.UiError(
                    "Dismantle Drive Discs screen did not return after confirming Obtained.");
            }

            if (final.SelectedCount is not { } finalSelected)
            {
                return InstructionExecutionResult.OcrError(
                    $"could not read the selected disc count after dismantling (title '{final.TitleText}').");
            }

            if (finalSelected != 0)
            {
                return InstructionExecutionResult.UiError(
                    $"Dismantle Drive Discs screen still shows {finalSelected} disc(s) selected after dismantling (title '{final.TitleText}').");
            }

            Log?.Invoke($"dismantle: dismantled {count} discarded disc(s); Dismantle Drive Discs screen shows 0 selected");
            return InstructionExecutionResult.Success(
                $"Dismantled {count} discarded Drive Disc(s) through Quick Select -> Select all discarded -> Confirm -> Dismantle -> Confirm -> Obtained Confirm; the Dismantle Drive Discs screen now shows 0 selected.");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log?.Invoke($"dismantle: failed: {ex.Message}");
            return InstructionExecutionResult.UiError($"dismantle failed: {ex.Message}");
        }
    }

    private async Task<DismantleScreenSnapshot?> WaitForDismantleScreenAsync(
        Func<DismantleScreenSnapshot, bool> accept,
        int timeoutMs,
        CancellationToken cancellationToken)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        DismantleScreenSnapshot? last = null;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var snapshot = await _source.ReadDismantleScreenAsync(cancellationToken).ConfigureAwait(false);
            if (snapshot is not null)
            {
                last = snapshot;
                if (accept(snapshot))
                {
                    return snapshot;
                }
            }

            if (Environment.TickCount64 >= deadline)
            {
                return last;
            }

            await DelayAsync(PollIntervalMs, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<QuickSelectSnapshot?> WaitForQuickSelectAsync(
        Func<QuickSelectSnapshot, bool> accept,
        int timeoutMs,
        CancellationToken cancellationToken)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        QuickSelectSnapshot? last = null;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var snapshot = await _source.ReadQuickSelectAsync(cancellationToken).ConfigureAwait(false);
            if (snapshot is not null)
            {
                last = snapshot;
                if (accept(snapshot))
                {
                    return snapshot;
                }
            }

            if (Environment.TickCount64 >= deadline)
            {
                return last is not null && accept(last) ? last : null;
            }

            await DelayAsync(PollIntervalMs, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<DismantleScreenKind> WaitForScreenKindAsync(
        Func<DismantleScreenKind, bool> accept,
        int timeoutMs,
        CancellationToken cancellationToken)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        var last = DismantleScreenKind.Unknown;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            last = await _source.DetectScreenAsync(cancellationToken).ConfigureAwait(false);
            if (accept(last))
            {
                return last;
            }

            if (Environment.TickCount64 >= deadline)
            {
                return last;
            }

            await DelayAsync(PollIntervalMs, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task CloseQuickSelectQuietlyAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _source.CloseQuickSelectAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log?.Invoke($"dismantle: warning: could not close the Quick Select dialog: {ex.Message}");
        }
    }

    private static InstructionExecutionResult Fail(DismantleStepResult result)
    {
        var message = result.Message ?? "dismantle step failed.";
        return result.Outcome == DismantleStepOutcome.OcrError
            ? InstructionExecutionResult.OcrError(message)
            : InstructionExecutionResult.UiError(message);
    }

    private Task DelayAsync(int milliseconds, CancellationToken cancellationToken)
    {
        return _delay is not null
            ? _delay(milliseconds, cancellationToken)
            : Task.Delay(milliseconds, cancellationToken);
    }

    public void Dispose()
    {
    }
}
