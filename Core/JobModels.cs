using System.Text.Json;
using System.Text.Json.Serialization;

namespace ZZZManager.Core;

[JsonConverter(typeof(InstructionStatusConverter))]
public enum InstructionStatus
{
    Success,
    AlreadyCorrect,
    NotFound,
    OcrError,
    UiError,
    Aborted,
}

/// <summary>Serializes <see cref="InstructionStatus"/> as snake_case (<c>already_correct</c>, ...).</summary>
public sealed class InstructionStatusConverter : JsonStringEnumConverter<InstructionStatus>
{
    public InstructionStatusConverter()
        : base(JsonNamingPolicy.SnakeCaseLower, allowIntegerValues: false)
    {
    }
}

public enum JobAction
{
    Lock,
    Unlock,
    Dismantle,
    Unmark,
    Equip,
    Tune,
    Upgrade,
    DismantleDiscarded,
}

/// <summary>One validated instruction executed by the job engine.</summary>
public sealed record JobInstruction(
    string Id,
    JobAction Action,
    DiscDto Disc,
    string TargetLocation,
    int TuneCount = 1,
    string TuneAfter = "return",
    int UpgradeTargetLevel = 0);

public enum InstructionOutcome
{
    Success,
    AlreadyCorrect,
    NotFound,
    OcrError,
    UiError,
    Aborted,
}

public readonly record struct InstructionExecutionResult(InstructionOutcome Outcome, string? Message = null)
{
    public static InstructionExecutionResult Success(string? message = null) => new(InstructionOutcome.Success, message);
    public static InstructionExecutionResult AlreadyCorrect(string? message = null) => new(InstructionOutcome.AlreadyCorrect, message);
    public static InstructionExecutionResult NotFound(string? message = null) => new(InstructionOutcome.NotFound, message);
    public static InstructionExecutionResult OcrError(string? message = null) => new(InstructionOutcome.OcrError, message);
    public static InstructionExecutionResult UiError(string? message = null) => new(InstructionOutcome.UiError, message);
    public static InstructionExecutionResult Aborted(string? message = null) => new(InstructionOutcome.Aborted, message);
}

public interface IInstructionExecutor
{
    Task<InstructionExecutionResult> ExecuteAsync(
        JobInstruction instruction,
        InstructionExecutionContext context,
        CancellationToken cancellationToken);
}

public sealed record InstructionExecutionContext(
    string JobId,
    int Index,
    int Total,
    bool DryRun,
    IReadOnlyList<JobInstruction>? Instructions = null);

/// <summary>
/// Placeholder executor used until the scanner/executor milestones (M2-M5) land. Every
/// instruction fails closed with <c>ui_error</c> so no input is ever sent to the game.
/// </summary>
public sealed class PlaceholderInstructionExecutor : IInstructionExecutor
{
    public Task<InstructionExecutionResult> ExecuteAsync(
        JobInstruction instruction,
        InstructionExecutionContext context,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var mode = context.DryRun ? "dry-run " : string.Empty;
        return Task.FromResult(InstructionExecutionResult.UiError(
            $"{mode}execution is not implemented yet (scanner/executor arrive in M2-M5); no game input was sent"));
    }
}

public sealed class InstructionResult
{
    public string Id { get; set; } = string.Empty;
    public InstructionStatus Status { get; set; }
    public string? Message { get; set; }
}

public sealed class ResultSummary
{
    public int Total { get; set; }
    public int Success { get; set; }

    [JsonPropertyName("already_correct")]
    public int AlreadyCorrect { get; set; }

    [JsonPropertyName("not_found")]
    public int NotFound { get; set; }

    public int Errors { get; set; }
    public int Aborted { get; set; }
    public string? Note { get; set; }
}

public sealed class JobResult
{
    public List<InstructionResult> Results { get; set; } = new();
    public ResultSummary Summary { get; set; } = new();
}

public sealed class JobProgress
{
    public int Completed { get; set; }
    public int Total { get; set; }
    public string? Phase { get; set; }
}

public sealed class JobStatusResponse
{
    public string State { get; set; } = "idle";
    public string? JobId { get; set; }
    public JobProgress? Progress { get; set; }
    public ResultSummary? Summary { get; set; }
}

public sealed class JobAccepted
{
    public string JobId { get; set; } = string.Empty;
    public int Total { get; set; }
}

public sealed class HealthResponse
{
    public string Status { get; set; } = "ok";
    public bool Enabled { get; set; }
    public bool Busy { get; set; }
    public bool GameAlive { get; set; }

    /// <summary>Readiness of each manager action (layout profile, OCR model and game window).</summary>
    public HealthCapabilities Capabilities { get; set; } = new();
}

/// <summary>Health of one manager action: supported in this build and ready to run right now.</summary>
public sealed class ActionCapabilityHealth
{
    /// <summary>True when this manager build implements the action.</summary>
    public bool Supported { get; set; }

    /// <summary>True when the action can run now: profile layout, OCR model and game window are ready.</summary>
    public bool Ready { get; set; }

    /// <summary>Why the action is not ready (null or absent when it is ready).</summary>
    public string? Reason { get; set; }
}

public sealed class HealthCapabilities
{
    /// <summary>True when the manager server runs jobs in dry-run mode (no game-changing input).</summary>
    public bool DryRun { get; set; }

    /// <summary>True when the OCR model and dictionary passed the preflight check.</summary>
    public bool OcrReady { get; set; }

    public ActionCapabilityHealth Lock { get; set; } = new();
    public ActionCapabilityHealth Dismantle { get; set; } = new();
    public ActionCapabilityHealth Equip { get; set; } = new();
    public ActionCapabilityHealth Tune { get; set; } = new();
    public ActionCapabilityHealth Upgrade { get; set; } = new();
    public ActionCapabilityHealth DismantleDiscarded { get; set; } = new();
}

public static class JobLimits
{
    /// <summary>Maximum instructions per job; matches the website's <c>MANAGER_MAX_BATCH</c>.</summary>
    public const int MaxBatch = 300;

    /// <summary>Maximum request body size (5 MB).</summary>
    public const int MaxBodyBytes = 5 * 1024 * 1024;
}
