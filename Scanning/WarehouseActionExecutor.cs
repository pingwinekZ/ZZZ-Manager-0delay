using ZZZManager.Core;

namespace ZZZManager.Scanning;

public interface IWarehouseActionSource
{
    /// <summary>
    /// Walks the list. <paramref name="onScanned"/> is called for every disc while its tile is
    /// still selected; returning true means the screen changed (a key press) so the walk must
    /// take a fresh frame before it waits for the next panel change.
    /// </summary>
    Task<WarehouseScanReport> ScanAsync(
        CancellationToken cancellationToken,
        Func<ScannedDisc, bool>? shouldStop = null,
        bool filtered = false,
        Func<ScannedDisc, CancellationToken, Task<bool>>? onScanned = null);

    Task<ScannedDisc?> SelectTileAsync(int index, CancellationToken cancellationToken);

    Task<ScannedDisc?> PressKeyAsync(char key, int index, CancellationToken cancellationToken);

    /// <summary>
    /// Presses a key on the tile that is selected right now (used for on-the-go acting while the
    /// scan reads the matching disc). It does not scroll or re-select; the scan just clicked it.
    /// </summary>
    Task<ScannedDisc?> PressSelectedKeyAsync(char key, int index, CancellationToken cancellationToken);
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
    private const int MaxFilterApplyAttempts = 5;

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

        /// <summary>Results resolved on the spot while the batch scan reads the matching disc, keyed by instruction id.</summary>
        public Dictionary<string, InstructionExecutionResult> OnTheGoResults { get; } = new(StringComparer.Ordinal);

        /// <summary>
        /// Which instruction has claimed each scanned tile index. One physical disc serves only one
        /// instruction, so duplicate instructions (identical fingerprints) act on separate tiles.
        /// </summary>
        public Dictionary<int, string> TileOwners { get; } = new();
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

            // A matching disc was already acted on (or verified) while the batch scan read it.
            if (state.OnTheGoResults.TryGetValue(instruction.Id, out var onTheGo))
            {
                return onTheGo;
            }

            return await ExecuteAsync(state.BatchReport!, instruction, context.DryRun, cancellationToken, state.TileOwners)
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
        CancellationToken cancellationToken,
        IDictionary<int, string>? tileOwners = null)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(instruction);

        var intent = WarehouseVerifier.IntentFor(instruction.Action);
        Func<int, bool>? allowIndex = tileOwners is null
            ? null
            : index => !tileOwners.TryGetValue(index, out var owner)
                || string.Equals(owner, instruction.Id, StringComparison.Ordinal);
        var match = WarehouseVerifier.FindCandidate(report, instruction.Disc, intent, instruction.TargetLocation, allowIndex);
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

        tileOwners?[match.Index] = instruction.Id;
        var observed = match.Observation!;
        var label = WarehouseVerifier.Describe(match, observed);
        if (IsAlreadyInState(observed, intent, instruction.TargetLocation))
        {
            return InstructionExecutionResult.AlreadyCorrect(
                $"{label} at #{match.Index + 1}: {WarehouseVerifier.AlreadyStateText(intent, observed)}.");
        }

        var key = intent is DiscActionIntent.Lock or DiscActionIntent.Unlock ? 'T' : 'R';
        var needsUnlock = intent == DiscActionIntent.Dismantle && observed.Locked;
        if (dryRun)
        {
            var keysHint = needsUnlock ? "T then R" : key.ToString();
            return InstructionExecutionResult.UiError(
                $"Dry run (verify-only): {label} at #{match.Index + 1} (locked={observed.Locked}, discarded={observed.Discarded}) " +
                $"— would press {keysHint} to {ActionVerb(intent)}; no key was sent.");
        }

        string? reReadError = null;
        var failedKey = key;
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            var selected = await _source.SelectTileAsync(match.Index, cancellationToken).ConfigureAwait(false);
            if (selected?.Observation is not { } fresh)
            {
                reReadError = $"Could not re-read {label} at #{match.Index + 1} before acting (attempt {attempt} of 2).";
                continue;
            }

            if (!DiscMatcher.Matches(instruction.Disc, fresh))
            {
                reReadError = $"The panel at #{match.Index + 1} no longer matches the instruction (attempt {attempt} of 2); not pressing a key.";
                continue;
            }

            if (IsAlreadyInState(fresh, intent, instruction.TargetLocation))
            {
                return InstructionExecutionResult.AlreadyCorrect(
                    $"{label} at #{match.Index + 1}: {WarehouseVerifier.AlreadyStateText(intent, fresh)}.");
            }

            var pressedKeys = new List<char>();
            if (intent == DiscActionIntent.Dismantle && fresh.Locked)
            {
                // Never press R on a locked disc: unlock it with T and verify first.
                failedKey = 'T';
                var unlocked = await _source.PressKeyAsync('T', match.Index, cancellationToken).ConfigureAwait(false);
                if (unlocked?.Observation is not { } unlockedState
                    || !DiscMatcher.Matches(instruction.Disc, unlockedState)
                    || unlockedState.Locked)
                {
                    reReadError = null;
                    continue;
                }

                fresh = unlockedState;
                pressedKeys.Add('T');
            }

            failedKey = key;
            var pressed = await _source.PressKeyAsync(key, match.Index, cancellationToken).ConfigureAwait(false);
            if (pressed?.Observation is { } after
                && DiscMatcher.Matches(instruction.Disc, after)
                && DesiredStateReached(after, intent))
            {
                pressedKeys.Add(key);
                return InstructionExecutionResult.Success(
                    $"{label} at #{match.Index + 1}: {DescribeState(after)} (pressed {string.Join(" then ", pressedKeys)}).");
            }
        }

        if (reReadError is not null)
        {
            return InstructionExecutionResult.OcrError(reReadError);
        }

        return InstructionExecutionResult.UiError(
            $"{label} at #{match.Index + 1}: could not verify {failedKey} after 2 attempts; no further key was sent.");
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
        state.OnTheGoResults.Clear();
        state.TileOwners.Clear();

        var filterUsed = false;
        if (UseInGameFilters && !dryRun && batch.HasFilter && _source is IWarehouseFilterSource filterSource)
        {
            FilterApplyResult applied = FilterApplyResult.Failed("not attempted", false);
            for (var attempt = 1; attempt <= MaxFilterApplyAttempts; attempt++)
            {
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
                    break;
                }
            }

            if (applied.Applied)
            {
                state.BatchFilterActive = true;
                filterUsed = true;
            }
            else
            {
                // Never silently drop the requested filter and scan the whole inventory.
                state.BatchError = $"In-game filter could not be applied after {MaxFilterApplyAttempts} attempt(s): {applied.Message}";
                return;
            }
        }

        var targetIndices = new List<int>();
        for (var index = batch.StartIndex; index <= batch.EndIndex && index < state.Instructions.Count; index++)
        {
            if (state.Instructions[index].Action != JobAction.Equip)
            {
                targetIndices.Add(index);
            }
        }

        var resolved = new HashSet<int>();
        var shouldStop = BuildBatchStopPredicate(targetIndices, resolved);
        var onScanned = BuildOnTheGoHandler(state, state.Instructions, targetIndices, resolved, dryRun);
        WarehouseScanReport report;
        try
        {
            report = await _source.ScanAsync(cancellationToken, shouldStop, filterUsed, onScanned).ConfigureAwait(false);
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

    private static Func<ScannedDisc, bool> BuildBatchStopPredicate(IReadOnlyList<int> targetIndices, HashSet<int> resolved)
    {
        return _ => resolved.Count >= targetIndices.Count;
    }

    /// <summary>
    /// Builds the on-the-go handler: when the scan reads a disc that matches an unresolved batch
    /// instruction, the action is applied (or the already-correct/dry-run result recorded) while
    /// the disc is still the selected tile. Only one instruction is resolved per scanned disc, so
    /// duplicate instructions with the same fingerprint act on separate tiles. The instruction
    /// index is then resolved so the scan stops as soon as every batch target is resolved.
    /// Transient failures (a key press that could not be verified) still mark the disc as matched
    /// but leave no on-the-go result; the normal post-scan path re-selects the tile and retries.
    /// </summary>
    private Func<ScannedDisc, CancellationToken, Task<bool>> BuildOnTheGoHandler(
        JobPlanState state,
        IReadOnlyList<JobInstruction> instructions,
        IReadOnlyList<int> targetIndices,
        HashSet<int> resolved,
        bool dryRun)
    {
        return async (disc, ct) =>
        {
            if (!disc.IsReadable || disc.Observation is not { } observation)
            {
                return false;
            }

            var acted = false;
            foreach (var index in targetIndices)
            {
                if (resolved.Contains(index))
                {
                    continue;
                }

                var instruction = instructions[index];
                if (instruction.Action == JobAction.Equip || !DiscMatcher.Matches(instruction.Disc, observation))
                {
                    continue;
                }

                var outcome = await ExecuteOnScannedDiscAsync(instruction, disc, observation, dryRun, ct).ConfigureAwait(false);
                acted |= outcome.Pressed;

                resolved.Add(index);
                state.TileOwners[disc.Index] = instruction.Id;
                if (outcome.Result is { } result)
                {
                    state.OnTheGoResults[instruction.Id] = result;
                }

                // One physical disc satisfies only one instruction. Duplicate instructions
                // (identical fingerprints) must act on separate tiles.
                break;
            }

            return acted;
        };
    }

    private readonly record struct OnTheGoOutcome(InstructionExecutionResult? Result, ObservedDisc? Observed, bool Pressed);

    /// <summary>
    /// Applies or verifies one instruction against the disc that is selected right now. Returns
    /// a definitive result (success, already correct, dry run, locked-disc refusal) or null when
    /// the key press could not be verified so the caller can retry after re-selecting.
    /// </summary>
    private async Task<OnTheGoOutcome> ExecuteOnScannedDiscAsync(
        JobInstruction instruction,
        ScannedDisc disc,
        ObservedDisc observed,
        bool dryRun,
        CancellationToken cancellationToken)
    {
        var intent = WarehouseVerifier.IntentFor(instruction.Action);
        if (intent == DiscActionIntent.Equip)
        {
            return new OnTheGoOutcome(null, observed, false);
        }

        var label = WarehouseVerifier.Describe(disc, observed);
        if (IsAlreadyInState(observed, intent, instruction.TargetLocation))
        {
            return new OnTheGoOutcome(
                InstructionExecutionResult.AlreadyCorrect(
                    $"{label} at #{disc.Index + 1}: {WarehouseVerifier.AlreadyStateText(intent, observed)}."),
                observed,
                false);
        }

        var key = intent is DiscActionIntent.Lock or DiscActionIntent.Unlock ? 'T' : 'R';
        var needsUnlock = intent == DiscActionIntent.Dismantle && observed.Locked;
        if (dryRun)
        {
            var keysHint = needsUnlock ? "T then R" : key.ToString();
            return new OnTheGoOutcome(
                InstructionExecutionResult.UiError(
                    $"Dry run (verify-only): {label} at #{disc.Index + 1} (locked={observed.Locked}, discarded={observed.Discarded}) " +
                    $"— would press {keysHint} to {ActionVerb(intent)}; no key was sent."),
                observed,
                false);
        }

        var current = observed;
        var pressedKeys = new List<char>();
        if (intent == DiscActionIntent.Dismantle && current.Locked)
        {
            // Never press R on a locked disc: unlock it with T and verify first.
            var unlocked = await _source.PressSelectedKeyAsync('T', disc.Index, cancellationToken).ConfigureAwait(false);
            if (unlocked?.Observation is not { } unlockedState
                || !DiscMatcher.Matches(instruction.Disc, unlockedState)
                || unlockedState.Locked)
            {
                return new OnTheGoOutcome(null, unlocked?.Observation ?? observed, true);
            }

            current = unlockedState;
            pressedKeys.Add('T');
        }

        var pressed = await _source.PressSelectedKeyAsync(key, disc.Index, cancellationToken).ConfigureAwait(false);
        if (pressed?.Observation is { } after
            && DiscMatcher.Matches(instruction.Disc, after)
            && DesiredStateReached(after, intent))
        {
            pressedKeys.Add(key);
            return new OnTheGoOutcome(
                InstructionExecutionResult.Success(
                    $"{label} at #{disc.Index + 1}: {DescribeState(after)} (pressed {string.Join(" then ", pressedKeys)})."),
                after,
                true);
        }

        // The press could not be verified: no definitive result so the normal path retries.
        return new OnTheGoOutcome(null, pressed?.Observation ?? current, true);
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

    /// <summary>
    /// True when the disc already shows the requested end state. A locked disc that should be
    /// discarded is not in that state: it is unlocked with T and then marked with R.
    /// </summary>
    private static bool IsAlreadyInState(ObservedDisc observed, DiscActionIntent intent, string targetLocation)
    {
        return intent == DiscActionIntent.Dismantle
            ? observed.Discarded
            : !DiscMatcher.NeedsAction(observed, intent, targetLocation);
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
