using ZZZManager.Core;

namespace ZZZManager.Scanning;

public interface IWarehouseActionSource
{
    Task<WarehouseScanReport> ScanAsync(
        CancellationToken cancellationToken,
        Func<ScannedDisc, bool>? shouldStop = null,
        bool filtered = false);

    Task<ScannedDisc?> SelectTileAsync(int index, CancellationToken cancellationToken);

    Task<ScannedDisc?> PressKeyAsync(char key, int index, CancellationToken cancellationToken);
}

/// <summary>Optional filter capability of a warehouse action source.</summary>
public interface IWarehouseFilterSource
{
    Task<FilterApplyResult> ApplyFilterAsync(
        IReadOnlyList<string> sets,
        IReadOnlyList<int> partitions,
        CancellationToken cancellationToken);

    Task<bool> ClearFilterAsync(CancellationToken cancellationToken);
}

/// <summary>Called by the job engine when a job ends (including cancellation/failure).</summary>
public interface IJobCleanupExecutor
{
    Task CleanupJobAsync(string jobId);
}

public sealed class WarehouseActionExecutor : IInstructionExecutor, IJobCleanupExecutor, IDisposable
{
    private sealed class JobPlanState
    {
        public string JobId { get; init; } = "";
        public int ExpectedTotal { get; set; }
        public IReadOnlyList<JobInstruction> Instructions { get; init; } = Array.Empty<JobInstruction>();
        public IReadOnlyList<WarehouseFilterBatch> Batches { get; set; } = Array.Empty<WarehouseFilterBatch>();
        public int ActiveBatchIndex { get; set; } = -1;
        public WarehouseFilterBatch? ActiveBatch { get; set; }
        public WarehouseScanReport? BatchReport { get; set; }
        public string? BatchError { get; set; }
        public bool BatchFilterActive { get; set; }
    }

    private readonly IWarehouseActionSource _source;
    private readonly object _gate = new();
    private JobPlanState? _job;

    public WarehouseActionExecutor(IWarehouseActionSource source)
    {
        _source = source;
    }

    /// <summary>Opt-in in-game filter use (disabled by default until calibrated live).</summary>
    public bool UseInGameFilters { get; set; }

    public int MaxSelectedSets { get; set; } = DriveDiscFilterPlanner.DefaultMaxSelectedSets;

    public int TotalCatalogSets { get; set; } = 32;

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

        var state = GetOrCreateState(context, instruction, out var instructionIndex);
        EnsureBatches(state);

        var batchIndex = -1;
        WarehouseFilterBatch? batch = null;
        foreach (var candidate in state.Batches)
        {
            if (candidate.Contains(instructionIndex))
            {
                batch = candidate;
                batchIndex = state.Batches.ToList().IndexOf(candidate);
                break;
            }
        }

        if (batch is null)
        {
            // No plan (empty instruction list): behave as a single-instruction batch.
            batch = new WarehouseFilterBatch(instructionIndex, instructionIndex, [instruction.Disc.SetKey], [], SkipFilter: true);
            batchIndex = -1;
        }

        var hasExplicitPlan = context.Instructions is { Count: > 0 };
        var expectedTotal = Math.Max(state.Instructions.Count, state.ExpectedTotal);
        var isJobEnd = hasExplicitPlan
            ? instructionIndex >= state.Instructions.Count - 1
            : context.Index >= expectedTotal - 1;
        var isBatchEnd = hasExplicitPlan ? instructionIndex >= batch.EndIndex : isJobEnd;
        try
        {
            await PrepareBatchAsync(state, batch, batchIndex, context.DryRun, cancellationToken).ConfigureAwait(false);
            if (state.BatchError is not null)
            {
                return InstructionExecutionResult.UiError(state.BatchError);
            }

            return await ExecuteAsync(state.BatchReport!, instruction, context.DryRun, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            if (isBatchEnd)
            {
                await ClearActiveBatchFilterAsync(state, CancellationToken.None).ConfigureAwait(false);
            }

            if (isJobEnd)
            {
                lock (_gate)
                {
                    if (ReferenceEquals(_job, state))
                    {
                        _job = null;
                    }
                }
            }
        }
    }

    public async Task CleanupJobAsync(string jobId)
    {
        JobPlanState? state;
        lock (_gate)
        {
            if (_job is not null && string.Equals(_job.JobId, jobId, StringComparison.Ordinal))
            {
                state = _job;
                _job = null;
            }
            else
            {
                state = null;
            }
        }

        if (state is not null)
        {
            await ClearActiveBatchFilterAsync(state, CancellationToken.None).ConfigureAwait(false);
        }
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

    private JobPlanState GetOrCreateState(
        InstructionExecutionContext context,
        JobInstruction instruction,
        out int instructionIndex)
    {
        lock (_gate)
        {
            if (_job is null || !string.Equals(_job.JobId, context.JobId, StringComparison.Ordinal))
            {
                var instructions = context.Instructions is { Count: > 0 }
                    ? context.Instructions.ToList()
                    : new List<JobInstruction> { instruction };
                _job = new JobPlanState
                {
                    JobId = context.JobId,
                    Instructions = instructions,
                    ExpectedTotal = Math.Max(context.Total, instructions.Count),
                };
            }

            _job.ExpectedTotal = Math.Max(_job.ExpectedTotal, Math.Max(context.Total, _job.Instructions.Count));
            instructionIndex = context.Index >= 0
                && context.Index < _job.Instructions.Count
                && string.Equals(_job.Instructions[context.Index].Id, instruction.Id, StringComparison.Ordinal)
                ? context.Index
                : FindInstructionIndex(_job.Instructions, instruction);
            if (instructionIndex < 0)
            {
                instructionIndex = _job.Instructions.Count > 0
                    ? Math.Clamp(context.Index, 0, _job.Instructions.Count - 1)
                    : 0;
            }

            return _job;
        }
    }

    private static int FindInstructionIndex(IReadOnlyList<JobInstruction> instructions, JobInstruction instruction)
    {
        for (var i = 0; i < instructions.Count; i++)
        {
            if (ReferenceEquals(instructions[i], instruction)
                || string.Equals(instructions[i].Id, instruction.Id, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }

    private void EnsureBatches(JobPlanState state)
    {
        if (state.Batches.Count > 0 || state.Instructions.Count == 0)
        {
            return;
        }

        state.Batches = DriveDiscFilterPlanner.BuildWarehouseBatches(
            state.Instructions,
            MaxSelectedSets,
            TotalCatalogSets);
    }

    private async Task PrepareBatchAsync(
        JobPlanState state,
        WarehouseFilterBatch batch,
        int batchIndex,
        bool dryRun,
        CancellationToken cancellationToken)
    {
        if (state.ActiveBatchIndex == batchIndex && (state.BatchReport is not null || state.BatchError is not null))
        {
            return;
        }

        if (state.ActiveBatchIndex >= 0)
        {
            await ClearActiveBatchFilterAsync(state, CancellationToken.None).ConfigureAwait(false);
        }

        state.ActiveBatchIndex = batchIndex;
        state.ActiveBatch = batch;
        state.BatchReport = null;
        state.BatchError = null;
        state.BatchFilterActive = false;

        var filterUsed = false;
        if (UseInGameFilters && !dryRun && batch.HasFilter && _source is IWarehouseFilterSource filterSource)
        {
            FilterApplyResult applied;
            try
            {
                applied = await filterSource.ApplyFilterAsync(batch.Sets, batch.Partitions, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                applied = FilterApplyResult.Failed($"Filter apply threw {ex.GetType().Name}: {ex.Message}", false);
            }

            if (applied.Applied)
            {
                state.BatchFilterActive = true;
                filterUsed = true;
            }
            else if (applied.EmptyFilterVerified)
            {
                // The controller reset and verified the empty filter, so the normal unfiltered scan is safe.
                filterUsed = false;
            }
            else
            {
                state.BatchError =
                    $"In-game filter could not be applied and the empty filter state could not be verified: {applied.Message}";
                return;
            }
        }

        var shouldStop = BuildBatchStopPredicate(state.Instructions, batch);
        WarehouseScanReport report;
        try
        {
            report = await _source.ScanAsync(cancellationToken, shouldStop, filterUsed).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            if (state.BatchFilterActive)
            {
                await ClearActiveBatchFilterAsync(state, CancellationToken.None).ConfigureAwait(false);
            }

            throw;
        }
        catch (Exception ex)
        {
            report = WarehouseScanReport.Failed(WarehouseScanFailure.UiError, $"Warehouse scan failed: {ex.Message}");
        }

        state.BatchReport = report;
    }

    private static Func<ScannedDisc, bool> BuildBatchStopPredicate(
        IReadOnlyList<JobInstruction> instructions,
        WarehouseFilterBatch batch)
    {
        var targetIndices = new List<int>();
        for (var index = batch.StartIndex; index <= batch.EndIndex && index < instructions.Count; index++)
        {
            if (instructions[index].Action != JobAction.Equip)
            {
                targetIndices.Add(index);
            }
        }

        var resolved = new HashSet<int>();
        return disc =>
        {
            if (disc.IsReadable && disc.Observation is { } observation)
            {
                foreach (var index in targetIndices)
                {
                    if (!resolved.Contains(index)
                        && DiscMatcher.Matches(instructions[index].Disc, observation))
                    {
                        resolved.Add(index);
                    }
                }
            }

            return resolved.Count >= targetIndices.Count;
        };
    }

    private async Task ClearActiveBatchFilterAsync(JobPlanState state, CancellationToken cancellationToken)
    {
        if (!state.BatchFilterActive)
        {
            return;
        }

        state.BatchFilterActive = false;
        if (_source is not IWarehouseFilterSource filterSource)
        {
            return;
        }

        try
        {
            await filterSource.ClearFilterAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // Cleanup is best-effort here; the filter controller already logs failures.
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
