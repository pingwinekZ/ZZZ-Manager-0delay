using System.Diagnostics;
using ZZZManager.Core;

namespace ZZZManager.Scanning;

public enum EquipTargetOutcome
{
    Found,
    NotFound,
    OcrError,
    UiError,
}

/// <summary>Result of locating the target disc in an agent slot list.</summary>
public sealed record EquipTargetResult(EquipTargetOutcome Outcome, string? Message)
{
    public bool Found => Outcome == EquipTargetOutcome.Found;

    public static EquipTargetResult FoundResult(string? message = null) => new(EquipTargetOutcome.Found, message);
    public static EquipTargetResult NotFound(string? message = null) => new(EquipTargetOutcome.NotFound, message);
    public static EquipTargetResult OcrError(string? message = null) => new(EquipTargetOutcome.OcrError, message);
    public static EquipTargetResult UiError(string? message = null) => new(EquipTargetOutcome.UiError, message);
}

/// <summary>UI operations needed by <see cref="EquipmentActionExecutor"/> (fake-able for tests).</summary>
public interface IEquipmentActionSource
{
    /// <summary>
    /// Opens the target agent's slot list for <paramref name="slotNumber"/> (navigating with the
    /// character screen and agent bar when needed) and selects the matching target tile.
    /// </summary>
    Task<EquipTargetResult> FindTargetAsync(
        string agentKey,
        int slotNumber,
        DiscDto target,
        bool applyFilter,
        CancellationToken cancellationToken);

    Task<EquipActionButton> ReadActionButtonAsync(CancellationToken cancellationToken);

    Task ClickActionButtonAsync(CancellationToken cancellationToken);

    Task<bool> IsOwnerSwitchPromptShownAsync(CancellationToken cancellationToken);

    Task ConfirmOwnerSwitchAsync(CancellationToken cancellationToken);

    Task<bool> ClearFilterAsync(CancellationToken cancellationToken);
}

/// <summary>
/// M5 /equip executor. Equips a target disc to the instruction's target agent, unequips a disc
/// (empty target location) from its owner, or reports <c>already_correct</c> when the slot state
/// already matches. Fail closed: every action is followed by re-reading the action button label;
/// on any unreadable or unexpected state it stops without further input.
/// </summary>
public sealed class EquipmentActionExecutor : IInstructionExecutor, IDisposable
{
    private const int MaxTargetFindAttempts = 3;
    private const int MaxActionClickAttempts = 3;
    private const int MaxConfirmAttempts = 3;

    private readonly IEquipmentActionSource _source;
    private readonly Func<int, CancellationToken, Task>? _delay;

    public EquipmentActionExecutor(IEquipmentActionSource source, Func<int, CancellationToken, Task>? delay = null)
    {
        _source = source;
        _delay = delay;
    }

    /// <summary>Use the in-game set filter while scanning the agent slot list (settings default: on).</summary>
    public bool UseInGameFilters { get; set; } = true;

    public Action<string>? Log { get; set; }

    public int ButtonTimeoutMs { get; set; } = 5000;

    public int InitialReadTimeoutMs { get; set; } = 2500;

    public int PromptTimeoutMs { get; set; } = 5000;

    public int PromptDismissTimeoutMs { get; set; } = 4000;

    public int PollIntervalMs { get; set; } = 120;

    public async Task<InstructionExecutionResult> ExecuteAsync(
        JobInstruction instruction,
        InstructionExecutionContext context,
        CancellationToken cancellationToken)
    {
        if (instruction.Action != JobAction.Equip)
        {
            return InstructionExecutionResult.UiError($"Not an equip instruction: {instruction.Action}");
        }

        var disc = instruction.Disc;
        if (disc is null)
        {
            return InstructionExecutionResult.UiError("Equip instruction has no disc.");
        }

        if (!int.TryParse(disc.SlotKey, out var slotNumber) || slotNumber < 1 || slotNumber > 6)
        {
            return InstructionExecutionResult.UiError($"Equip instruction has an invalid slot: '{disc.SlotKey}'");
        }

        var unequip = string.IsNullOrWhiteSpace(instruction.TargetLocation);
        var agentKey = unequip ? (disc.Location ?? string.Empty).Trim() : instruction.TargetLocation.Trim();
        if (agentKey.Length == 0)
        {
            return InstructionExecutionResult.UiError(
                "Cannot unequip: the instruction has no owner location to remove the disc from.");
        }

        var applyFilter = UseInGameFilters && !context.DryRun;
        try
        {
            var targetResult = EquipTargetResult.UiError("target search was not attempted");
            for (var attempt = 1; attempt <= MaxTargetFindAttempts; attempt++)
            {
                targetResult = await _source.FindTargetAsync(agentKey, slotNumber, disc, applyFilter, cancellationToken)
                    .ConfigureAwait(false);
                if (targetResult.Outcome == EquipTargetOutcome.Found || attempt >= MaxTargetFindAttempts)
                {
                    break;
                }

                Log?.Invoke($"equip: target search attempt {attempt}/{MaxTargetFindAttempts} failed ({targetResult.Outcome}: {targetResult.Message}); retrying");
                await DelayAsync(300, cancellationToken).ConfigureAwait(false);
            }

            switch (targetResult.Outcome)
            {
                case EquipTargetOutcome.Found:
                    break;
                case EquipTargetOutcome.NotFound:
                    return InstructionExecutionResult.NotFound(targetResult.Message ?? "disc not found in the slot list.");
                case EquipTargetOutcome.OcrError:
                    return InstructionExecutionResult.OcrError(targetResult.Message ?? "OCR failed while scanning the slot list.");
                default:
                    return InstructionExecutionResult.UiError(targetResult.Message ?? "could not open the target slot list.");
            }

            Log?.Invoke($"equip: target {disc.SetKey}[{slotNumber}] verified in {agentKey}'s slot list");
            var initial = await WaitForButtonAsync(
                b => b != EquipActionButton.Unknown,
                InitialReadTimeoutMs,
                cancellationToken).ConfigureAwait(false);
            var lastButton = initial.Last;
            if (!initial.Ok)
            {
                return InstructionExecutionResult.OcrError(
                    $"could not read the Equip/Replace/Remove button for slot {slotNumber} of {agentKey} (OCR showed '{lastButton}').");
            }

            if (unequip)
            {
                if (lastButton != EquipActionButton.Remove)
                {
                    return InstructionExecutionResult.AlreadyCorrect(
                        $"disc is not equipped in slot {slotNumber} of {agentKey} (action button shows {lastButton}).");
                }

                if (context.DryRun)
                {
                    return InstructionExecutionResult.UiError(
                        $"Dry run (verify-only): target verified in slot {slotNumber} of {agentKey}; would click Remove; no button was clicked.");
                }

                var removed = false;
                var lastAfterRemove = EquipActionButton.Unknown;
                for (var attempt = 1; attempt <= MaxActionClickAttempts; attempt++)
                {
                    Log?.Invoke($"equip: clicking Remove for slot {slotNumber} of {agentKey} (attempt {attempt}/{MaxActionClickAttempts})");
                    await _source.ClickActionButtonAsync(cancellationToken).ConfigureAwait(false);
                    var wait = await WaitForButtonAsync(
                        b => b == EquipActionButton.Equip,
                        ButtonTimeoutMs,
                        cancellationToken).ConfigureAwait(false);
                    lastAfterRemove = wait.Last;
                    if (wait.Ok)
                    {
                        removed = true;
                        break;
                    }

                    if (attempt < MaxActionClickAttempts)
                    {
                        Log?.Invoke($"equip: Remove click not verified (button shows {lastAfterRemove}); clicking again");
                        await DelayAsync(250, cancellationToken).ConfigureAwait(false);
                    }
                }

                if (!removed)
                {
                    return InstructionExecutionResult.UiError(
                        $"unequip could not be verified: action button shows {lastAfterRemove} instead of Equip after clicking Remove.");
                }

                return InstructionExecutionResult.Success(
                    $"unequipped {disc.SetKey}[{slotNumber}] from {agentKey} (clicked Remove; action button shows Equip).");
            }

            if (lastButton == EquipActionButton.Remove)
            {
                return InstructionExecutionResult.AlreadyCorrect(
                    $"disc is already equipped in slot {slotNumber} of {agentKey} (action button shows Remove).");
            }

            if (context.DryRun)
            {
                return InstructionExecutionResult.UiError(
                    $"Dry run (verify-only): target verified in slot {slotNumber} of {agentKey}; would click {lastButton}; no button was clicked.");
            }

            var clicked = lastButton;
            var promptShown = false;
            lastButton = EquipActionButton.Unknown;
            for (var attempt = 1; attempt <= MaxActionClickAttempts; attempt++)
            {
                Log?.Invoke($"equip: clicking {clicked} for slot {slotNumber} of {agentKey} (attempt {attempt}/{MaxActionClickAttempts})");
                await _source.ClickActionButtonAsync(cancellationToken).ConfigureAwait(false);

                // After Equip/Replace the owner-switch prompt may appear, or the button may turn
                // into Remove directly. Poll both until one is seen.
                var stopwatch = Stopwatch.StartNew();
                while (stopwatch.ElapsedMilliseconds < PromptTimeoutMs)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (await _source.IsOwnerSwitchPromptShownAsync(cancellationToken).ConfigureAwait(false))
                    {
                        promptShown = true;
                        break;
                    }

                    lastButton = await _source.ReadActionButtonAsync(cancellationToken).ConfigureAwait(false);
                    if (lastButton == EquipActionButton.Remove)
                    {
                        return InstructionExecutionResult.Success(
                            $"equipped {disc.SetKey}[{slotNumber}] to {agentKey} (clicked {clicked}; action button shows Remove).");
                    }

                    await DelayAsync(PollIntervalMs, cancellationToken).ConfigureAwait(false);
                }

                if (promptShown)
                {
                    break;
                }

                if (attempt < MaxActionClickAttempts)
                {
                    Log?.Invoke($"equip: {clicked} click not verified (button shows {lastButton}); clicking again");
                    await DelayAsync(250, cancellationToken).ConfigureAwait(false);
                }
            }

            if (lastButton == EquipActionButton.Remove)
            {
                return InstructionExecutionResult.Success(
                    $"equipped {disc.SetKey}[{slotNumber}] to {agentKey} (clicked {clicked}; action button shows Remove).");
            }

            if (!promptShown)
            {
                return InstructionExecutionResult.UiError(
                    $"equip could not be verified: no owner-switch prompt and action button shows {lastButton} instead of Remove.");
            }

            var promptGone = false;
            for (var attempt = 1; attempt <= MaxConfirmAttempts; attempt++)
            {
                Log?.Invoke($"equip: owner-switch prompt shown; clicking Confirm (attempt {attempt}/{MaxConfirmAttempts})");
                await _source.ConfirmOwnerSwitchAsync(cancellationToken).ConfigureAwait(false);
                var stopwatch = Stopwatch.StartNew();
                while (stopwatch.ElapsedMilliseconds < PromptDismissTimeoutMs)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!await _source.IsOwnerSwitchPromptShownAsync(cancellationToken).ConfigureAwait(false))
                    {
                        promptGone = true;
                        break;
                    }

                    await DelayAsync(PollIntervalMs, cancellationToken).ConfigureAwait(false);
                }

                if (promptGone)
                {
                    break;
                }

                if (attempt < MaxConfirmAttempts)
                {
                    Log?.Invoke("equip: owner-switch prompt still open; clicking Confirm again");
                    await DelayAsync(250, cancellationToken).ConfigureAwait(false);
                }
            }

            if (!promptGone)
            {
                return InstructionExecutionResult.UiError(
                    "owner-switch prompt did not close after clicking Confirm.");
            }

            var switched = await WaitForButtonAsync(
                b => b == EquipActionButton.Remove,
                ButtonTimeoutMs,
                cancellationToken).ConfigureAwait(false);
            if (!switched.Ok)
            {
                return InstructionExecutionResult.UiError(
                    $"equip could not be verified after the owner switch: action button shows {switched.Last} instead of Remove.");
            }

            return InstructionExecutionResult.Success(
                $"equipped {disc.SetKey}[{slotNumber}] to {agentKey} (clicked {clicked}; confirmed owner switch; action button shows Remove).");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log?.Invoke($"equip: failed: {ex.Message}");
            return InstructionExecutionResult.UiError($"equip failed: {ex.Message}");
        }
        finally
        {
            if (applyFilter)
            {
                try
                {
                    var cleared = await _source.ClearFilterAsync(CancellationToken.None).ConfigureAwait(false);
                    if (!cleared)
                    {
                        Log?.Invoke("equip: warning: in-game filter reset failed");
                    }
                }
                catch (Exception ex)
                {
                    Log?.Invoke($"equip: warning: in-game filter reset failed: {ex.Message}");
                }
            }
        }
    }

    private async Task<(bool Ok, EquipActionButton Last)> WaitForButtonAsync(
        Func<EquipActionButton, bool> accept,
        int timeoutMs,
        CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        var last = EquipActionButton.Unknown;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            last = await _source.ReadActionButtonAsync(cancellationToken).ConfigureAwait(false);
            if (accept(last))
            {
                return (true, last);
            }

            if (stopwatch.ElapsedMilliseconds >= timeoutMs)
            {
                return (false, last);
            }

            await DelayAsync(PollIntervalMs, cancellationToken).ConfigureAwait(false);
        }
    }

    private Task DelayAsync(int milliseconds, CancellationToken cancellationToken)
    {
        return _delay is not null
            ? _delay(milliseconds, cancellationToken)
            : Task.Delay(milliseconds, cancellationToken);
    }

    public void Dispose()
    {
        // The action source owns the game window and OCR session and is disposed by its owner.
    }
}

/// <summary>Routes Equip, Tune, Upgrade and DismantleDiscarded instructions to their executors and all other actions to the warehouse executor.</summary>
public sealed class ManagerInstructionExecutor : IInstructionExecutor, IJobCleanupExecutor
{
    private readonly IInstructionExecutor _warehouse;
    private readonly IInstructionExecutor _equipment;
    private readonly IInstructionExecutor? _tune;
    private readonly IInstructionExecutor? _upgrade;
    private readonly IInstructionExecutor? _dismantle;

    public ManagerInstructionExecutor(
        IInstructionExecutor warehouse,
        IInstructionExecutor equipment,
        IInstructionExecutor? tune = null,
        IInstructionExecutor? upgrade = null,
        IInstructionExecutor? dismantle = null)
    {
        _warehouse = warehouse;
        _equipment = equipment;
        _tune = tune;
        _upgrade = upgrade;
        _dismantle = dismantle;
    }

    public Task<InstructionExecutionResult> ExecuteAsync(
        JobInstruction instruction,
        InstructionExecutionContext context,
        CancellationToken cancellationToken)
    {
        if (instruction.Action == JobAction.Equip)
        {
            return _equipment.ExecuteAsync(instruction, context, cancellationToken);
        }

        if (instruction.Action == JobAction.Tune)
        {
            return _tune is not null
                ? _tune.ExecuteAsync(instruction, context, cancellationToken)
                : Task.FromResult(InstructionExecutionResult.UiError("Tuning is not available in this executor setup; no game input was sent."));
        }

        if (instruction.Action == JobAction.Upgrade)
        {
            return _upgrade is not null
                ? _upgrade.ExecuteAsync(instruction, context, cancellationToken)
                : Task.FromResult(InstructionExecutionResult.UiError("Disc upgrading is not available in this executor setup; no game input was sent."));
        }

        if (instruction.Action == JobAction.DismantleDiscarded)
        {
            return _dismantle is not null
                ? _dismantle.ExecuteAsync(instruction, context, cancellationToken)
                : Task.FromResult(InstructionExecutionResult.UiError("Dismantling discarded discs is not available in this executor setup; no game input was sent."));
        }

        return _warehouse.ExecuteAsync(instruction, context, cancellationToken);
    }

    public async Task CleanupJobAsync(string jobId)
    {
        if (_warehouse is IJobCleanupExecutor warehouseCleanup)
        {
            await warehouseCleanup.CleanupJobAsync(jobId).ConfigureAwait(false);
        }

        if (_equipment is IJobCleanupExecutor equipmentCleanup)
        {
            await equipmentCleanup.CleanupJobAsync(jobId).ConfigureAwait(false);
        }

        if (_tune is IJobCleanupExecutor tuneCleanup)
        {
            await tuneCleanup.CleanupJobAsync(jobId).ConfigureAwait(false);
        }

        if (_upgrade is IJobCleanupExecutor upgradeCleanup)
        {
            await upgradeCleanup.CleanupJobAsync(jobId).ConfigureAwait(false);
        }

        if (_dismantle is IJobCleanupExecutor dismantleCleanup)
        {
            await dismantleCleanup.CleanupJobAsync(jobId).ConfigureAwait(false);
        }
    }
}
