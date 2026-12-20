namespace ZZZManager.Scanning;

public interface IScanDiagnosticException
{
    IReadOnlyDictionary<string, object?> DiagnosticDetails { get; }
}

internal static class ScanDiagnosticDetails
{
    public static IReadOnlyDictionary<string, object?> Merge(
        IReadOnlyDictionary<string, object?> primary,
        IReadOnlyDictionary<string, object?> secondary)
    {
        var result = new Dictionary<string, object?>(secondary, StringComparer.Ordinal);
        foreach (var (key, value) in primary)
        {
            result[key] = value;
        }

        return result;
    }

    public static IReadOnlyDictionary<string, object?> Preflight(
        string preflightState,
        string visualTransformClass,
        int anchorScore,
        int gridScore,
        bool warehouseHeaderDetected,
        int headerScore,
        int gridStructureScore,
        int layoutScore,
        bool inventoryCountDetected,
        int countConsensusFrames,
        int hueDelta,
        int saturationDeltaPct,
        int valueDeltaPct,
        int stableFrames,
        int requiredStableFrames,
        int clientWidth,
        int clientHeight,
        int dpi,
        string captureMode,
        string visualProfileId)
    {
        return new Dictionary<string, object?>
        {
            ["preflightState"] = preflightState,
            ["visualTransformClass"] = visualTransformClass,
            ["anchorScore"] = anchorScore,
            ["gridScore"] = gridScore,
            ["warehouseHeaderDetected"] = warehouseHeaderDetected,
            ["headerScore"] = headerScore,
            ["gridStructureScore"] = gridStructureScore,
            ["layoutScore"] = layoutScore,
            ["inventoryCountDetected"] = inventoryCountDetected,
            ["countConsensusFrames"] = countConsensusFrames,
            ["hueDelta"] = hueDelta,
            ["saturationDeltaPct"] = saturationDeltaPct,
            ["valueDeltaPct"] = valueDeltaPct,
            ["stableFrames"] = stableFrames,
            ["requiredStableFrames"] = requiredStableFrames,
            ["clientWidth"] = clientWidth,
            ["clientHeight"] = clientHeight,
            ["dpi"] = dpi,
            ["captureMode"] = captureMode,
            ["visualProfileId"] = visualProfileId
        };
    }

    public static IReadOnlyDictionary<string, object?>? FromException(Exception exception)
    {
        return exception is IScanDiagnosticException diagnostic ? diagnostic.DiagnosticDetails : null;
    }
}
