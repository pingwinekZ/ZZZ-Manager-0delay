using ZZZManager.Core;
using ZZZManager.Scanning;

namespace ZZZManager.Server;

public sealed record JobAcceptResult(bool Accepted, JobAccepted? Job, int StatusCode, string? Error);

/// <summary>Details passed to diagnostics when an instruction ends in ui_error or ocr_error.</summary>
public sealed record InstructionFailureContext(
    string JobId,
    int Index,
    int Total,
    bool DryRun,
    JobInstruction Instruction,
    InstructionExecutionResult Result);

/// <summary>
/// In-process job queue / state machine: accepts one validated job at a time, executes its
/// instructions sequentially through an <see cref="IInstructionExecutor"/>, records per-instruction
/// results and exposes the website's <c>/status</c> and <c>/result</c> shapes.
/// </summary>
public sealed class JobEngine : IDisposable
{
    private const int MaxStoredJobs = 100;

    /// <summary>
    /// How long a min-max indicator hold survives without manager activity. The optimizer waits at
    /// most 30 seconds for a confirming snapshot between jobs; jobs refresh this lease.
    /// </summary>
    public const long MinMaxLeaseMs = 120_000;

    private sealed class JobRecord
    {
        public required string JobId { get; init; }
        public required string Operation { get; init; }
        public required List<JobInstruction> Instructions { get; init; }
        public bool MinMax { get; init; }
        public List<InstructionResult> Results { get; } = new();
        public int Completed { get; set; }
        public string? Phase { get; set; }
        public JobResult? Result { get; set; }
    }

    private readonly IInstructionExecutor _executor;
    private readonly GameCatalogs _catalogs;
    private readonly ManagerSettings _settings;
    private readonly object _gate = new();
    private readonly Dictionary<string, JobRecord> _jobs = new(StringComparer.Ordinal);
    private readonly Queue<string> _jobOrder = new();

    private JobRecord? _activeJob;
    private JobRecord? _lastCompleted;
    private CancellationTokenSource? _activeCancellation;
    private bool _minMaxHold;
    private long _minMaxLeaseUntil;
    private bool _disposed;

    public event Action<string>? Log;
    public event Action? StateChanged;

    /// <summary>Raised after an instruction ends with ui_error or ocr_error (for failure diagnostics).</summary>
    public event Action<InstructionFailureContext>? InstructionFailed;

    public JobEngine(IInstructionExecutor executor, GameCatalogs catalogs, ManagerSettings settings)
    {
        _executor = executor;
        _catalogs = catalogs;
        _settings = settings;
    }

    public bool IsBusy
    {
        get
        {
            lock (_gate)
            {
                return _activeJob is not null;
            }
        }
    }

    /// <summary>
    /// True while the job indicator should be visible: a job is running, or a min-max run is
    /// holding it during a pause between jobs (until released or its lease expires).
    /// </summary>
    public bool IsIndicatorActive
    {
        get
        {
            lock (_gate)
            {
                return _activeJob is not null || MinMaxLeaseActiveLocked();
            }
        }
    }

    /// <summary>
    /// Starts or releases the min-max indicator hold. Starting refreshes the lease; releasing hides
    /// the indicator as soon as no job is running.
    /// </summary>
    public void SetMinMaxHold(bool active)
    {
        bool changed;
        lock (_gate)
        {
            changed = _minMaxHold != active;
            _minMaxHold = active;
            _minMaxLeaseUntil = active ? Environment.TickCount64 + MinMaxLeaseMs : 0;
        }

        if (changed)
        {
            SafeLog(active
                ? "Min-max indicator hold enabled."
                : "Min-max indicator hold released.");
        }
    }

    private bool MinMaxLeaseActiveLocked()
    {
        return _minMaxHold && Environment.TickCount64 < _minMaxLeaseUntil;
    }

    private void RefreshMinMaxLeaseLocked()
    {
        if (_minMaxHold)
        {
            _minMaxLeaseUntil = Environment.TickCount64 + MinMaxLeaseMs;
        }
    }

    public JobAcceptResult AcceptLock(LockRequest? request)
    {
        lock (_gate)
        {
            var gate = CheckCanAccept();
            if (gate is not null)
            {
                return gate;
            }

            var errors = JobValidation.ValidateLock(request, _catalogs);
            if (errors.Count > 0)
            {
                return new JobAcceptResult(false, null, 400, string.Join("; ", errors));
            }

            var instructions = new List<JobInstruction>();
            foreach (var disc in request!.Lock ?? new List<DiscDto>())
            {
                instructions.Add(new JobInstruction(disc.Id!, JobAction.Lock, disc, string.Empty));
            }

            foreach (var disc in request.Unlock ?? new List<DiscDto>())
            {
                instructions.Add(new JobInstruction(disc.Id!, JobAction.Unlock, disc, string.Empty));
            }

            foreach (var disc in request.Dismantle ?? new List<DiscDto>())
            {
                instructions.Add(new JobInstruction(disc.Id!, JobAction.Dismantle, disc, string.Empty));
            }

            foreach (var disc in request.Unmark ?? new List<DiscDto>())
            {
                instructions.Add(new JobInstruction(disc.Id!, JobAction.Unmark, disc, string.Empty));
            }

            return AcceptUnderLock("lock", instructions, request?.MinMax == true);
        }
    }

    public JobAcceptResult AcceptDismantle(DismantleRequest? request)
    {
        lock (_gate)
        {
            var gate = CheckCanAccept();
            if (gate is not null)
            {
                return gate;
            }

            var errors = JobValidation.ValidateDismantle(request, _catalogs);
            if (errors.Count > 0)
            {
                return new JobAcceptResult(false, null, 400, string.Join("; ", errors));
            }

            var instructions = new List<JobInstruction>();
            foreach (var disc in request!.Dismantle ?? new List<DiscDto>())
            {
                instructions.Add(new JobInstruction(disc.Id!, JobAction.Dismantle, disc, string.Empty));
            }

            foreach (var disc in request.Unmark ?? new List<DiscDto>())
            {
                instructions.Add(new JobInstruction(disc.Id!, JobAction.Unmark, disc, string.Empty));
            }

            return AcceptUnderLock("dismantle", instructions, request?.MinMax == true);
        }
    }

    public JobAcceptResult AcceptDismantleDiscarded(DismantleDiscardedRequest? request)
    {
        lock (_gate)
        {
            var gate = CheckCanAccept();
            if (gate is not null)
            {
                return gate;
            }

            var errors = JobValidation.ValidateDismantleDiscarded(request);
            if (errors.Count > 0)
            {
                return new JobAcceptResult(false, null, 400, string.Join("; ", errors));
            }

            var id = (request?.Id ?? string.Empty).Trim();
            if (id.Length == 0)
            {
                id = "dismantle-discarded";
            }

            var disc = new DiscDto { Id = id };
            var instructions = new List<JobInstruction>
            {
                new(id, JobAction.DismantleDiscarded, disc, string.Empty),
            };
            return AcceptUnderLock("dismantle-discarded", instructions, request?.MinMax == true);
        }
    }

    public JobAcceptResult AcceptEquip(EquipRequest? request)
    {
        lock (_gate)
        {
            var gate = CheckCanAccept();
            if (gate is not null)
            {
                return gate;
            }

            var errors = JobValidation.ValidateEquip(request, _catalogs);
            if (errors.Count > 0)
            {
                return new JobAcceptResult(false, null, 400, string.Join("; ", errors));
            }

            var instructions = new List<JobInstruction>();
            foreach (var entry in request!.Equip!)
            {
                instructions.Add(new JobInstruction(
                    entry.Disc!.Id!,
                    JobAction.Equip,
                    entry.Disc,
                    entry.Location ?? string.Empty));
            }

            return AcceptUnderLock("equip", instructions, request?.MinMax == true);
        }
    }

    public JobAcceptResult AcceptTune(TuneRequest? request)
    {
        lock (_gate)
        {
            var gate = CheckCanAccept();
            if (gate is not null)
            {
                return gate;
            }

            var errors = JobValidation.ValidateTune(request, _catalogs);
            if (errors.Count > 0)
            {
                return new JobAcceptResult(false, null, 400, string.Join("; ", errors));
            }

            var instructions = new List<JobInstruction>();
            foreach (var entry in request!.Tune!)
            {
                var slotText = (entry.SlotKey ?? string.Empty).Trim();
                var slotKey = slotText.Length == 0 || string.Equals(slotText, "random", StringComparison.OrdinalIgnoreCase)
                    ? string.Empty
                    : slotText;
                var disc = new DiscDto
                {
                    Id = entry.Id,
                    SetKey = entry.SetKey.Trim(),
                    SlotKey = slotKey,
                    MainStatKey = (entry.MainStatKey ?? string.Empty).Trim(),
                    Substats = (entry.Substats ?? new List<string>())
                        .Where(key => !string.IsNullOrWhiteSpace(key))
                        .Select(key => new DiscSubstatDto { Key = key.Trim() })
                        .ToList(),
                    Location = string.Empty,
                };
                var after = (entry.After ?? string.Empty).Trim();
                after = after.Length == 0 ? "return" : after.ToLowerInvariant();
                instructions.Add(new JobInstruction(entry.Id!, JobAction.Tune, disc, string.Empty, entry.Count, after));
            }

            return AcceptUnderLock("tune", instructions, request?.MinMax == true);
        }
    }

    public JobAcceptResult AcceptUpgrade(UpgradeRequest? request)
    {
        lock (_gate)
        {
            var gate = CheckCanAccept();
            if (gate is not null)
            {
                return gate;
            }

            var errors = JobValidation.ValidateUpgrade(request, _catalogs);
            if (errors.Count > 0)
            {
                return new JobAcceptResult(false, null, 400, string.Join("; ", errors));
            }

            var instructions = new List<JobInstruction>();
            foreach (var entry in request!.Upgrade!)
            {
                var location = (entry.Location ?? string.Empty).Trim();
                if (location.Length == 0)
                {
                    location = (entry.Disc!.Location ?? string.Empty).Trim();
                }

                instructions.Add(new JobInstruction(
                    entry.Disc!.Id!,
                    JobAction.Upgrade,
                    entry.Disc,
                    location,
                    UpgradeTargetLevel: entry.TargetLevel ?? 0));
            }

            return AcceptUnderLock("upgrade", instructions, request?.MinMax == true);
        }
    }

    /// <summary>Requests cancellation of the running job; remaining instructions become aborted.</summary>
    public bool CancelCurrent()
    {
        CancellationTokenSource? cancellation;
        string? jobId;
        lock (_gate)
        {
            cancellation = _activeCancellation;
            jobId = _activeJob?.JobId;
        }

        if (cancellation is null)
        {
            return false;
        }

        try
        {
            cancellation.Cancel();
        }
        catch (ObjectDisposedException)
        {
            return false;
        }

        SafeLog($"Cancellation requested for job {jobId}.");
        return true;
    }

    public JobStatusResponse GetStatus()
    {
        lock (_gate)
        {
            if (_activeJob is { } active)
            {
                return new JobStatusResponse
                {
                    State = "running",
                    JobId = active.JobId,
                    Progress = new JobProgress
                    {
                        Completed = active.Completed,
                        Total = active.Instructions.Count,
                        Phase = active.Phase,
                    },
                };
            }

            if (_lastCompleted is { Result: { } result } done)
            {
                return new JobStatusResponse
                {
                    State = "completed",
                    JobId = done.JobId,
                    Summary = CloneSummary(result.Summary),
                };
            }

            return new JobStatusResponse { State = "idle" };
        }
    }

    public JobResult? GetResult(string jobId)
    {
        lock (_gate)
        {
            if (_jobs.TryGetValue(jobId, out var job) && job.Result is { } result)
            {
                return new JobResult
                {
                    Results = result.Results.Select(CloneInstructionResult).ToList(),
                    Summary = CloneSummary(result.Summary),
                };
            }

            return null;
        }
    }

    private JobAcceptResult? CheckCanAccept()
    {
        if (_disposed)
        {
            return new JobAcceptResult(false, null, 503, "Manager is shutting down");
        }

        if (!_settings.Enabled)
        {
            return new JobAcceptResult(false, null, 503, "Manager is paused");
        }

        if (_activeJob is not null)
        {
            return new JobAcceptResult(false, null, 409, "Manager is busy with another job");
        }

        return null;
    }

    private JobAcceptResult AcceptUnderLock(string operation, List<JobInstruction> instructions, bool minMax)
    {
        var jobId = Guid.NewGuid().ToString("N");
        var job = new JobRecord
        {
            JobId = jobId,
            Operation = operation,
            Instructions = instructions,
            MinMax = minMax,
        };

        _jobs[jobId] = job;
        _jobOrder.Enqueue(jobId);
        TrimStoredJobs();

        if (minMax)
        {
            _minMaxHold = true;
            RefreshMinMaxLeaseLocked();
        }
        else if (_minMaxHold)
        {
            if (MinMaxLeaseActiveLocked())
            {
                RefreshMinMaxLeaseLocked();
            }
            else
            {
                _minMaxHold = false;
                _minMaxLeaseUntil = 0;
            }
        }

        var cancellation = new CancellationTokenSource();
        _activeCancellation = cancellation;
        _activeJob = job;
        job.Phase = "starting";

        SafeLog($"Job {jobId} accepted: {instructions.Count} {operation} instruction(s)" +
            (_settings.DryRun ? " [dry-run]" : string.Empty) + ".");
        _ = Task.Run(() => RunJobAsync(job, cancellation.Token));
        return new JobAcceptResult(true, new JobAccepted { JobId = jobId, Total = instructions.Count }, 202, null);
    }

    private void TrimStoredJobs()
    {
        while (_jobOrder.Count > MaxStoredJobs)
        {
            var oldest = _jobOrder.Peek();
            if (_activeJob?.JobId == oldest)
            {
                break;
            }

            _jobOrder.Dequeue();
            _jobs.Remove(oldest);
        }
    }

    private async Task RunJobAsync(JobRecord job, CancellationToken cancellationToken)
    {
        try
        {
            for (var index = 0; index < job.Instructions.Count; index++)
            {
                var instruction = job.Instructions[index];
                InstructionExecutionResult executionResult;
                if (cancellationToken.IsCancellationRequested)
                {
                    executionResult = InstructionExecutionResult.Aborted("Job cancelled");
                }
                else
                {
                    UpdateProgress(job, index, $"{instruction.Action} {instruction.Id}");
                    try
                    {
                        var context = new InstructionExecutionContext(
                            job.JobId,
                            index,
                            job.Instructions.Count,
                            _settings.DryRun,
                            job.Instructions);
                        executionResult = await _executor.ExecuteAsync(instruction, context, cancellationToken)
                            .ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        executionResult = InstructionExecutionResult.Aborted("Job cancelled");
                    }
                    catch (Exception ex)
                    {
                        executionResult = InstructionExecutionResult.UiError($"Unhandled executor error: {ex.Message}");
                    }
                }

                var status = ToStatus(executionResult.Outcome);
                var result = new InstructionResult
                {
                    Id = instruction.Id,
                    Status = status,
                    Message = executionResult.Message,
                };

                lock (_gate)
                {
                    job.Results.Add(result);
                    job.Completed = job.Results.Count;
                    job.Phase = $"{instruction.Action} {instruction.Id}";
                }

                SafeLog($"Job {job.JobId} [{job.Results.Count}/{job.Instructions.Count}] {instruction.Id}: {status}" +
                    (string.IsNullOrEmpty(result.Message) ? string.Empty : $" — {result.Message}"));
                if (executionResult.Outcome is InstructionOutcome.UiError or InstructionOutcome.OcrError)
                {
                    try
                    {
                        InstructionFailed?.Invoke(new InstructionFailureContext(
                            job.JobId,
                            index,
                            job.Instructions.Count,
                            _settings.DryRun,
                            instruction,
                            executionResult));
                    }
                    catch (Exception ex)
                    {
                        SafeLog($"Failure diagnostics error: {ex.Message}");
                    }
                }

                StateChanged?.Invoke();
            }
        }
        catch (Exception ex)
        {
            SafeLog($"Job {job.JobId} failed unexpectedly: {ex.Message}");
            lock (_gate)
            {
                for (var index = job.Results.Count; index < job.Instructions.Count; index++)
                {
                    job.Results.Add(new InstructionResult
                    {
                        Id = job.Instructions[index].Id,
                        Status = InstructionStatus.UiError,
                        Message = $"Job engine error: {ex.Message}",
                    });
                }
            }
        }
        finally
        {
            JobResult result;
            lock (_gate)
            {
                result = new JobResult
                {
                    Results = job.Results.Select(CloneInstructionResult).ToList(),
                    Summary = BuildSummary(job.Results, cancellationToken.IsCancellationRequested),
                };
                job.Result = result;
                job.Completed = job.Instructions.Count;
                job.Phase = null;
                _activeJob = null;
                _lastCompleted = job;
                _activeCancellation?.Dispose();
                _activeCancellation = null;

                // A min-max job keeps its hold across the pause until the next job, unless the
                // optimizer explicitly released it while this job was still running. Normal jobs
                // only extend an already-live hold and never revive an expired one.
                if (job.MinMax)
                {
                    if (_minMaxHold)
                    {
                        RefreshMinMaxLeaseLocked();
                    }
                }
                else if (_minMaxHold)
                {
                    if (MinMaxLeaseActiveLocked())
                    {
                        RefreshMinMaxLeaseLocked();
                    }
                    else
                    {
                        _minMaxHold = false;
                        _minMaxLeaseUntil = 0;
                    }
                }
            }

            if (_executor is IJobCleanupExecutor cleanup)
            {
                try
                {
                    await cleanup.CleanupJobAsync(job.JobId).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    SafeLog($"Job {job.JobId} cleanup failed: {ex.Message}");
                }
            }

            SafeLog($"Job {job.JobId} completed: {result.Summary.Success} success, " +
                $"{result.Summary.AlreadyCorrect} already correct, {result.Summary.NotFound} not found, " +
                $"{result.Summary.Errors} error(s), {result.Summary.Aborted} aborted.");
            StateChanged?.Invoke();
        }
    }

    private void UpdateProgress(JobRecord job, int completed, string phase)
    {
        lock (_gate)
        {
            job.Completed = completed;
            job.Phase = phase;
        }

        StateChanged?.Invoke();
    }

    private static InstructionStatus ToStatus(InstructionOutcome outcome)
    {
        return outcome switch
        {
            InstructionOutcome.Success => InstructionStatus.Success,
            InstructionOutcome.AlreadyCorrect => InstructionStatus.AlreadyCorrect,
            InstructionOutcome.NotFound => InstructionStatus.NotFound,
            InstructionOutcome.OcrError => InstructionStatus.OcrError,
            InstructionOutcome.UiError => InstructionStatus.UiError,
            InstructionOutcome.Aborted => InstructionStatus.Aborted,
            _ => InstructionStatus.UiError,
        };
    }

    private static ResultSummary BuildSummary(List<InstructionResult> results, bool cancelled)
    {
        var summary = new ResultSummary { Total = results.Count };
        foreach (var result in results)
        {
            switch (result.Status)
            {
                case InstructionStatus.Success:
                    summary.Success++;
                    break;
                case InstructionStatus.AlreadyCorrect:
                    summary.AlreadyCorrect++;
                    break;
                case InstructionStatus.NotFound:
                    summary.NotFound++;
                    break;
                case InstructionStatus.Aborted:
                    summary.Aborted++;
                    break;
                default:
                    summary.Errors++;
                    break;
            }
        }

        if (cancelled)
        {
            summary.Note = "cancelled";
        }

        return summary;
    }

    private static InstructionResult CloneInstructionResult(InstructionResult source) => new()
    {
        Id = source.Id,
        Status = source.Status,
        Message = source.Message,
    };

    private static ResultSummary CloneSummary(ResultSummary source) => new()
    {
        Total = source.Total,
        Success = source.Success,
        AlreadyCorrect = source.AlreadyCorrect,
        NotFound = source.NotFound,
        Errors = source.Errors,
        Aborted = source.Aborted,
        Note = source.Note,
    };

    private void SafeLog(string message)
    {
        try
        {
            Log?.Invoke(message);
        }
        catch
        {
            // Logging must never break the job runner.
        }
    }

    public void Dispose()
    {
        CancellationTokenSource? cancellation;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            cancellation = _activeCancellation;
        }

        try
        {
            cancellation?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }
}
