using System.Diagnostics;
using ZZZManager.Core;

namespace ZZZManager.Scanning;

public enum TuneOutcome
{
    Ok,
    UiError,
    OcrError,
}

/// <summary>Result of one Drive Disc Customization (tuning) UI step.</summary>
public sealed record TuneStepResult(TuneOutcome Outcome, string? Message = null)
{
    public bool Ok => Outcome == TuneOutcome.Ok;

    public static TuneStepResult Success(string? message = null) => new(TuneOutcome.Ok, message);
    public static TuneStepResult UiError(string message) => new(TuneOutcome.UiError, message);
    public static TuneStepResult OcrError(string message) => new(TuneOutcome.OcrError, message);
}

/// <summary>
/// Material balance and Tune cost shown on the Drive Disc Customization main screen. The
/// balance is the tuning currency in the top bar; the cost is the number on the Tune x01/x10
/// button. Null values mean OCR could not read that number.
/// </summary>
public sealed record TuneCostSnapshot(long? CurrencyBalance, long? Cost, string BalanceText, string CostText);

/// <summary>Screens used while creating a disc in Drive Disc Customization.</summary>
public enum TuneScreenKind
{
    Unknown,
    InGame,
    Storage,
    CharacterMenu,
    AgentDetails,
    EquipmentOverview,
    SlotList,
    CustomizationMain,
    TrackSettings,
    StatsSelection,
    TuneAnimation,
    TuneConfirm,
    TuneResults,
}

/// <summary>
/// UI operations needed by <see cref="DriveDiscTuneExecutor"/> (fake-able for tests). Each method
/// verifies the result on screen and fails closed without further input when the state differs.
/// </summary>
public interface ITuneActionSource
{
    Task<TuneScreenKind> DetectScreenAsync(CancellationToken cancellationToken);

    /// <summary>Navigates from any known screen to the Drive Disc Customization main screen.</summary>
    Task<TuneStepResult> EnsureCustomizationMainAsync(CancellationToken cancellationToken);

    /// <summary>Reads the current tuning orientation set key from the main screen card (null when unreadable).</summary>
    Task<string?> ReadCurrentSetAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Reads the tuning currency balance and the Tune x01/x10 cost on the customization main
    /// screen. Read-only (no input). Returns null when the profile has no cost regions.
    /// </summary>
    Task<TuneCostSnapshot?> ReadCostAsync(int count, CancellationToken cancellationToken);

    /// <summary>Selects partition 1..6, or resets to the random partition when <paramref name="slotNumber"/> is 0.</summary>
    Task<TuneStepResult> SelectPartitionAsync(int slotNumber, CancellationToken cancellationToken);

    Task<TuneStepResult> SelectSetAsync(string setKey, CancellationToken cancellationToken);

    Task<TuneStepResult> OpenStatsSelectionAsync(CancellationToken cancellationToken);

    Task<TuneStepResult> SelectMainStatAsync(string mainStatKey, CancellationToken cancellationToken);

    Task<TuneStepResult> SetSubstatsAsync(IReadOnlyList<string> substatKeys, CancellationToken cancellationToken);

    Task<TuneStepResult> ConfirmStatsAsync(CancellationToken cancellationToken);

    /// <summary>Presses Tune x01 (count 1) or Tune x10 (count 10), skips the animation and verifies Tuning Results.</summary>
    Task<TuneStepResult> PressTuneAsync(int count, CancellationToken cancellationToken);

    /// <summary>Presses the Tune Again button ("again") or Return ("return") on the Tuning Results screen.</summary>
    Task<TuneStepResult> ChooseAfterAsync(string after, CancellationToken cancellationToken);
}

/// <summary>
/// Tuning executor for <c>POST /tune</c>: opens Drive Disc Customization, selects the partition,
/// set, main stat and sub-stats, presses Tune x01/x10, skips the animation, verifies the Tuning
/// Results screen and presses Tune Again or Return. Fail closed: every step is verified before
/// the next input. Dry run sends no game input at all.
/// </summary>
public sealed class DriveDiscTuneExecutor : IInstructionExecutor, IDisposable
{
    private readonly ITuneActionSource _source;

    public DriveDiscTuneExecutor(ITuneActionSource source)
    {
        _source = source;
    }

    public Action<string>? Log { get; set; }

    public async Task<InstructionExecutionResult> ExecuteAsync(
        JobInstruction instruction,
        InstructionExecutionContext context,
        CancellationToken cancellationToken)
    {
        if (instruction.Action != JobAction.Tune)
        {
            return InstructionExecutionResult.UiError($"Not a tune instruction: {instruction.Action}");
        }

        var disc = instruction.Disc;
        if (disc is null)
        {
            return InstructionExecutionResult.UiError("Tune instruction has no disc data.");
        }

        var slotText = (disc.SlotKey ?? string.Empty).Trim();
        var slotNumber = 0;
        if (slotText.Length > 0 && !string.Equals(slotText, "random", StringComparison.OrdinalIgnoreCase))
        {
            if (!int.TryParse(slotText, out slotNumber) || slotNumber < 1 || slotNumber > 6)
            {
                return InstructionExecutionResult.UiError($"Tune instruction has an invalid slot: '{disc.SlotKey}'");
            }
        }

        if (instruction.TuneCount is not (1 or 10))
        {
            return InstructionExecutionResult.UiError($"Tune instruction has an invalid count: {instruction.TuneCount} (expected 1 or 10)");
        }

        var after = string.IsNullOrWhiteSpace(instruction.TuneAfter)
            ? "return"
            : instruction.TuneAfter.Trim().ToLowerInvariant();
        if (after is not ("return" or "again"))
        {
            return InstructionExecutionResult.UiError($"Tune instruction has an invalid after action: '{instruction.TuneAfter}'");
        }

        var setKey = (disc.SetKey ?? string.Empty).Trim();
        if (setKey.Length == 0)
        {
            return InstructionExecutionResult.UiError("Tune instruction has no set key.");
        }

        var mainStat = (disc.MainStatKey ?? string.Empty).Trim();
        var substats = (disc.Substats ?? new List<DiscSubstatDto>())
            .Select(substat => (substat?.Key ?? string.Empty).Trim())
            .Where(key => key.Length > 0)
            .ToList();
        if (substats.Count > 2)
        {
            return InstructionExecutionResult.UiError($"Tune instruction has {substats.Count} substats; at most 2 are supported.");
        }

        var selectableMainStat = slotNumber is >= 1 and <= 3 ? string.Empty : mainStat;
        if (selectableMainStat.Length > 0 && instruction.TuneCount == 10)
        {
            return InstructionExecutionResult.UiError(
                "Tune x10 is not available when a main stat is selected; use Tune x01 or leave the main stat empty for a random main stat.");
        }

        var slotName = slotNumber == 0 ? "random partition" : $"partition {slotNumber}";
        var description = $"{setKey}, {slotName}, main {mainStat}, substats [{string.Join(",", substats)}], Tune x{instruction.TuneCount:00}, after={after}";
        if (context.DryRun)
        {
            // Cost check: when the Drive Disc Customization main screen is already shown, read
            // the Tune cost and currency balance. No game input is sent.
            var costNote = "; cost check unavailable";
            try
            {
                var kind = await _source.DetectScreenAsync(cancellationToken).ConfigureAwait(false);
                if (kind == TuneScreenKind.CustomizationMain)
                {
                    var cost = await _source.ReadCostAsync(instruction.TuneCount, cancellationToken).ConfigureAwait(false);
                    costNote = cost is null
                        ? "; cost check unavailable (profile has no cost regions)"
                        : $"; {DescribeCost(cost, instruction.TuneCount)}";
                }
                else
                {
                    costNote = $"; cost check skipped (screen is {kind}, not Drive Disc Customization)";
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                costNote = $"; cost check failed: {ex.Message}";
            }

            Log?.Invoke($"tune: dry-run: would create {description}{costNote}; no game input was sent");
            return InstructionExecutionResult.Success($"dry-run: would create {description}{costNote}; no game input was sent.");
        }

        try
        {
            Log?.Invoke($"tune: starting {description}");
            var stepWatch = Stopwatch.StartNew();
            var nav = await _source.EnsureCustomizationMainAsync(cancellationToken).ConfigureAwait(false);
            if (!nav.Ok)
            {
                return Fail(nav);
            }
            Log?.Invoke($"tune: customization main ready ({stepWatch.ElapsedMilliseconds} ms)");

            stepWatch.Restart();
            var currentSet = await _source.ReadCurrentSetAsync(cancellationToken).ConfigureAwait(false);
            if (string.Equals(currentSet, setKey, StringComparison.OrdinalIgnoreCase))
            {
                Log?.Invoke($"tune: orientation set {setKey} is already selected ({stepWatch.ElapsedMilliseconds} ms)");
            }
            else
            {
                var setResult = await _source.SelectSetAsync(setKey, cancellationToken).ConfigureAwait(false);
                if (!setResult.Ok)
                {
                    return Fail(setResult);
                }
                Log?.Invoke($"tune: orientation set {setKey} selected ({stepWatch.ElapsedMilliseconds} ms)");
            }

            stepWatch.Restart();
            var partition = await _source.SelectPartitionAsync(slotNumber, cancellationToken).ConfigureAwait(false);
            if (!partition.Ok)
            {
                return Fail(partition);
            }
            Log?.Invoke($"tune: partition selected ({stepWatch.ElapsedMilliseconds} ms)");

            // Partitions 1-3 have fixed main stats and no main-stat grid; only substats can be
            // selected there. Partitions 4-6 (and random) may orient a main stat; an empty main
            // stat keeps the game's random main stat.
            if (selectableMainStat.Length > 0 || substats.Count > 0)
            {
                stepWatch.Restart();
                var open = await _source.OpenStatsSelectionAsync(cancellationToken).ConfigureAwait(false);
                if (!open.Ok)
                {
                    return Fail(open);
                }

                if (selectableMainStat.Length > 0)
                {
                    var mainResult = await _source.SelectMainStatAsync(selectableMainStat, cancellationToken).ConfigureAwait(false);
                    if (!mainResult.Ok)
                    {
                        return Fail(mainResult);
                    }
                }

                if (substats.Count > 0)
                {
                    var subResult = await _source.SetSubstatsAsync(substats, cancellationToken).ConfigureAwait(false);
                    if (!subResult.Ok)
                    {
                        return Fail(subResult);
                    }
                }

                var confirm = await _source.ConfirmStatsAsync(cancellationToken).ConfigureAwait(false);
                if (!confirm.Ok)
                {
                    return Fail(confirm);
                }
                Log?.Invoke($"tune: stats selected and confirmed ({stepWatch.ElapsedMilliseconds} ms)");
            }

            // Cost check before spending: read the tuning currency balance and the Tune cost
            // shown on the main screen. A readable shortfall stops before Tune is pressed.
            stepWatch.Restart();
            var costNote = string.Empty;
            var cost = await _source.ReadCostAsync(instruction.TuneCount, cancellationToken).ConfigureAwait(false);
            if (cost is not null)
            {
                if (cost.CurrencyBalance is { } balance && cost.Cost is { } price)
                {
                    if (balance < price)
                    {
                        return InstructionExecutionResult.UiError(
                            $"not enough tuning materials: balance {balance}, Tune x{instruction.TuneCount:00} costs {price}; Tune was not pressed.");
                    }

                    costNote = $" cost {price} (balance before {balance});";
                }
                else
                {
                    Log?.Invoke($"tune: cost or balance could not be read (cost '{cost.CostText}', balance '{cost.BalanceText}'); continuing");
                }
            }

            var tuneWatch = Stopwatch.StartNew();
            var tune = await _source.PressTuneAsync(instruction.TuneCount, cancellationToken).ConfigureAwait(false);
            if (!tune.Ok)
            {
                return Fail(tune);
            }
            Log?.Invoke($"tune: Tune x{instruction.TuneCount:00} pressed and Tuning Results verified ({tuneWatch.ElapsedMilliseconds} ms)");

            stepWatch.Restart();
            var afterResult = await _source.ChooseAfterAsync(after, cancellationToken).ConfigureAwait(false);
            if (!afterResult.Ok)
            {
                return Fail(afterResult);
            }
            Log?.Invoke($"tune: after-action {after} done ({stepWatch.ElapsedMilliseconds} ms)");

            Log?.Invoke($"tune: created {description}; results verified and pressed {(after == "again" ? "Tune Again" : "Return")}");
            return InstructionExecutionResult.Success(
                $"Tuned {setKey}, {slotName}, Tune x{instruction.TuneCount:00};{costNote} Tuning Results verified; pressed {(after == "again" ? "Tune Again" : "Return")}.");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log?.Invoke($"tune: failed: {ex.Message}");
            return InstructionExecutionResult.UiError($"tune failed: {ex.Message}");
        }
    }

    private static string DescribeCost(TuneCostSnapshot cost, int count)
    {
        var price = cost.Cost?.ToString() ?? $"unreadable ('{cost.CostText}')";
        var balance = cost.CurrencyBalance?.ToString() ?? $"unreadable ('{cost.BalanceText}')";
        return $"Tune x{count:00} cost {price}, tuning currency balance {balance}";
    }

    private static InstructionExecutionResult Fail(TuneStepResult result)
    {
        var message = result.Message ?? "tuning step failed.";
        return result.Outcome == TuneOutcome.OcrError
            ? InstructionExecutionResult.OcrError(message)
            : InstructionExecutionResult.UiError(message);
    }

    public void Dispose()
    {
        // The action source owns the game window and OCR session and is disposed by its owner.
    }
}
