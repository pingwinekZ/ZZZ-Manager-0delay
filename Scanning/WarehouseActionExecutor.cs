using ZZZManager.Core;

namespace ZZZManager.Scanning;

public interface IWarehouseActionSource
{
    Task<WarehouseScanReport> ScanAsync(CancellationToken cancellationToken, Func<ScannedDisc, bool>? shouldStop = null);

    Task<ScannedDisc?> SelectTileAsync(int index, CancellationToken cancellationToken);

    Task<ScannedDisc?> PressKeyAsync(char key, int index, CancellationToken cancellationToken);
}

public sealed class WarehouseActionExecutor : IInstructionExecutor, IDisposable
{
    private readonly IWarehouseActionSource _source;
    private readonly object _gate = new();
    private string? _scanJobId;
    private Task<WarehouseScanReport>? _scanTask;

    public WarehouseActionExecutor(IWarehouseActionSource source)
    {
        _source = source;
    }

    public async Task<InstructionExecutionResult> ExecuteAsync(
        JobInstruction instruction,
        InstructionExecutionContext context,
        CancellationToken cancellationToken)
    {
        if (instruction.Action == JobAction.Equip)
        {
            return InstructionExecutionResult.UiError(
                "Equip recognition and execution arrive in M4-M5; no game input was sent.");
        }

        var report = await GetScanAsync(context.JobId, instruction, cancellationToken).ConfigureAwait(false);
        return await ExecuteAsync(report, instruction, context.DryRun, cancellationToken).ConfigureAwait(false);
    }

    public async Task<InstructionExecutionResult> ExecuteAsync(
        WarehouseScanReport report,
        JobInstruction instruction,
        bool dryRun,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(instruction);

        var intent = WarehouseVerifier.IntentFor(instruction.Action);
        var match = WarehouseVerifier.FindCandidate(report, instruction.Disc, intent, instruction.TargetLocation);
        if (match is null)
        {
            if (report.Failure != WarehouseScanFailure.None)
            {
                var message = report.FailureMessage ?? "Warehouse scan failed.";
                return report.Failure switch
                {
                    WarehouseScanFailure.Cancelled => InstructionExecutionResult.Aborted(message),
                    WarehouseScanFailure.OcrError => InstructionExecutionResult.OcrError(message),
                    _ => InstructionExecutionResult.UiError(message),
                };
            }

            if (report.FailedCount > 0)
            {
                return InstructionExecutionResult.OcrError(
                    $"No matching readable disc found; {report.ReadableCount} disc(s) read, {report.FailedCount} could not be read.");
            }

            return InstructionExecutionResult.NotFound(
                $"No matching disc found in Drive Disc storage ({report.ReadableCount} disc(s) scanned).");
        }

        var observed = match.Observation!;
        var label = WarehouseVerifier.Describe(match, observed);
        if (intent == DiscActionIntent.Dismantle && observed.Locked)
        {
            return InstructionExecutionResult.UiError(
                $"{label} matched at #{match.Index + 1} but is locked in game; refusing to mark it as discarded (unlock it first).");
        }

        if (!DiscMatcher.NeedsAction(observed, intent, instruction.TargetLocation))
        {
            return InstructionExecutionResult.AlreadyCorrect(
                $"{label} at #{match.Index + 1}: {WarehouseVerifier.AlreadyStateText(intent, observed)}.");
        }

        var key = intent is DiscActionIntent.Lock or DiscActionIntent.Unlock ? 'T' : 'R';
        if (dryRun)
        {
            return InstructionExecutionResult.UiError(
                $"Dry run (verify-only): {label} at #{match.Index + 1} (locked={observed.Locked}, discarded={observed.Discarded}) " +
                $"— would press {key} to {ActionVerb(intent)}; no key was sent.");
        }

        for (var attempt = 1; attempt <= 2; attempt++)
        {
            var selected = await _source.SelectTileAsync(match.Index, cancellationToken).ConfigureAwait(false);
            if (selected?.Observation is not { } fresh)
            {
                return InstructionExecutionResult.OcrError(
                    $"Could not re-read {label} at #{match.Index + 1} before acting (attempt {attempt}).");
            }

            if (!DiscMatcher.Matches(instruction.Disc, fresh))
            {
                return InstructionExecutionResult.UiError(
                    $"The panel at #{match.Index + 1} no longer matches the instruction; aborting without pressing a key.");
            }

            if (intent == DiscActionIntent.Dismantle && fresh.Locked)
            {
                return InstructionExecutionResult.UiError(
                    $"{label} at #{match.Index + 1} is locked in game; refusing to mark it as discarded (unlock it first).");
            }

            if (!DiscMatcher.NeedsAction(fresh, intent, instruction.TargetLocation))
            {
                return InstructionExecutionResult.AlreadyCorrect(
                    $"{label} at #{match.Index + 1}: {WarehouseVerifier.AlreadyStateText(intent, fresh)}.");
            }

            var pressed = await _source.PressKeyAsync(key, match.Index, cancellationToken).ConfigureAwait(false);
            if (pressed?.Observation is { } after
                && DiscMatcher.Matches(instruction.Disc, after)
                && DesiredStateReached(after, intent))
            {
                return InstructionExecutionResult.Success(
                    $"{label} at #{match.Index + 1}: {DescribeState(after)} (pressed {key}).");
            }
        }

        return InstructionExecutionResult.UiError(
            $"{label} at #{match.Index + 1}: could not verify {key} after 2 attempts; no further key was sent.");
    }

    private Task<WarehouseScanReport> GetScanAsync(string jobId, JobInstruction instruction, CancellationToken cancellationToken)
    {
        var intent = WarehouseVerifier.IntentFor(instruction.Action);
        lock (_gate)
        {
            if (string.Equals(_scanJobId, jobId, StringComparison.Ordinal) && _scanTask is not null)
            {
                return _scanTask;
            }

            _scanJobId = jobId;
            Func<ScannedDisc, bool> shouldStop = disc =>
                disc.IsReadable &&
                DiscMatcher.Matches(instruction.Disc, disc.Observation!) &&
                DiscMatcher.NeedsAction(disc.Observation!, intent, instruction.TargetLocation);
            _scanTask = _source.ScanAsync(cancellationToken, shouldStop);
            return _scanTask;
        }
    }

    private static bool DesiredStateReached(ObservedDisc observed, DiscActionIntent intent) => intent switch
    {
        DiscActionIntent.Lock => observed.Locked && !observed.Discarded,
        DiscActionIntent.Unlock => !observed.Locked,
        DiscActionIntent.Dismantle => observed.Discarded && !observed.Locked,
        DiscActionIntent.Unmark => !observed.Discarded && !observed.Locked,
        _ => false,
    };

    private static string ActionVerb(DiscActionIntent intent) => intent switch
    {
        DiscActionIntent.Lock => "lock",
        DiscActionIntent.Unlock => "unlock",
        DiscActionIntent.Dismantle => "mark as discarded",
        DiscActionIntent.Unmark => "clear the discard mark",
        _ => intent.ToString().ToLowerInvariant(),
    };

    private static string DescribeState(ObservedDisc observed) =>
        $"locked={observed.Locked}, discarded={observed.Discarded}";

    public void Dispose()
    {
        // The action source owns the window and OCR session and is disposed by its owner.
    }
}