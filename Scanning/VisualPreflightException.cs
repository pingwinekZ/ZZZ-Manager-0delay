namespace ZZZManager.Scanning;

public sealed class VisualPreflightException : InvalidOperationException, IScannerFailureException
{
    private VisualPreflightException(
        string reason,
        string message,
        IReadOnlyDictionary<string, object?> diagnosticDetails)
        : base(message)
    {
        Reason = reason;
        DiagnosticDetails = diagnosticDetails;
    }

    public string Reason { get; }
    public string Code => Reason switch
    {
        "capture_unavailable" => "capture_failed",
        "inventory_screen_unreadable" => "inventory_screen_unreadable",
        "unsupported_display_layout" => "unsupported_display_layout",
        _ => "inventory_screen_not_detected"
    };
    public string Title => Code switch
    {
        "capture_failed" => "Cannot read the game screen",
        "inventory_screen_unreadable" => "Drive Disc storage could not be confirmed",
        "unsupported_display_layout" => "Display layout is not supported",
        _ => "Drive Disc storage was not recognized"
    };
    public string Remedy => Code switch
    {
        "capture_failed" => "Keep the game visible and not minimized, close anything covering it, then try again.",
        "inventory_screen_unreadable" => "Part of the storage screen was detected, but the title and layout could not both be confirmed. Remove anything covering the game and keep the storage screen fully visible.",
        "unsupported_display_layout" => "Switch to a supported 16:9 resolution, then try again.",
        _ => "Set the game language to English and open the Drive Discs page of the inventory, then try again."
    };
    public bool Retryable => true;
    public IReadOnlyDictionary<string, object?> DiagnosticDetails { get; }

    internal static VisualPreflightException Create(
        string reason,
        string message,
        ChromaticProbeResult? anchor,
        bool headerDetected,
        int headerScore,
        int gridStructureScore,
        int layoutScore,
        bool inventoryCountDetected,
        int countConsensusFrames,
        int stableFrames,
        int requiredStableFrames,
        GameWindow window,
        string visualProfileId)
    {
        anchor ??= new ChromaticProbeResult(false, 0, 0, 0, 0, 0, 180, 100, 100, System.Drawing.Color.Empty, VisualTransformClass.Unknown, 0, 0);
        return new VisualPreflightException(
            reason,
            message,
            ScanDiagnosticDetails.Preflight(
                reason,
                VisualProbeEvaluator.TransformClassName(anchor.TransformClass),
                anchor.Score,
                gridStructureScore,
                headerDetected,
                headerScore,
                gridStructureScore,
                layoutScore,
                inventoryCountDetected,
                countConsensusFrames,
                anchor.HueDelta,
                anchor.SaturationDeltaPercent,
                anchor.ValueDeltaPercent,
                stableFrames,
                requiredStableFrames,
                window.ClientScreenRect.Width,
                window.ClientScreenRect.Height,
                window.Dpi,
                window.ActiveCaptureMode,
                visualProfileId));
    }
}

internal readonly record struct VisualPreflightResult(
    ChromaticProbeResult Anchor,
    bool HeaderDetected,
    int HeaderScore,
    int GridStructureScore,
    int LayoutScore,
    int? InventoryCount,
    int? InventoryCapacity,
    int CountConsensusFrames,
    WarehouseMonitorPlan MonitorPlan);

public sealed class VisualPreflightGate
{
    private readonly int _requiredStableFrames;

    public VisualPreflightGate(int requiredStableFrames = 2)
    {
        _requiredStableFrames = Math.Max(1, requiredStableFrames);
    }

    public int StableFrames { get; private set; }
    public bool Accepted { get; private set; }

    public bool Observe(bool captureHealthy, bool headerDetected, bool gridPassed, bool layoutPassed)
    {
        if (Accepted)
        {
            return true;
        }

        StableFrames = captureHealthy && headerDetected && (gridPassed || layoutPassed)
            ? StableFrames + 1
            : 0;
        Accepted = StableFrames >= _requiredStableFrames;
        return Accepted;
    }
}
