namespace ZZZManager.Scanning;

public enum RowShiftKind
{
    NoMove,
    OneRow,
    TwoRows,
    Ambiguous,
}

public readonly record struct RowShiftDecision(RowShiftKind Kind, int BestRows, int BestScore, int SecondScore, string Reason)
{
    public int? AcceptedRows => Kind switch
    {
        RowShiftKind.NoMove => 0,
        RowShiftKind.OneRow => 1,
        RowShiftKind.TwoRows => 2,
        _ => null,
    };
}

/// <summary>
/// Decides how far the warehouse disc grid scrolled after one wheel notch, by comparing the row
/// visual signatures of the visible grid rows before and after the scroll. One notch scrolls one
/// or two rows (the walk combines notches to reach two rows); identical rows mean the list is at
/// its end. Anything else is ambiguous and stops the scan (fail closed).
/// </summary>
public static class WarehouseRowMotion
{
    public const int NoMoveTolerance = 6;
    public const int MatchTolerance = 48;
    public const int ClearMargin = 12;

    public static RowShiftDecision Decide(
        IReadOnlyList<RowVisualSignature> before,
        IReadOnlyList<RowVisualSignature> after)
    {
        if (before.Count == 0 || before.Count != after.Count)
        {
            return new RowShiftDecision(RowShiftKind.Ambiguous, 0, int.MaxValue, int.MaxValue, "row count mismatch");
        }

        var rows = before.Count;
        var noMoveScore = 0;
        for (var row = 0; row < rows; row++)
        {
            noMoveScore = Math.Max(noMoveScore, RowVisualSignatureExtractor.Distance(before[row], after[row]));
        }

        if (noMoveScore <= NoMoveTolerance)
        {
            return new RowShiftDecision(RowShiftKind.NoMove, 0, noMoveScore, int.MaxValue, "grid unchanged");
        }

        int ScoreFor(int shift)
        {
            var score = 0;
            for (var row = 0; row + shift < rows; row++)
            {
                // New visible row `row` must look like old visible row `row + shift`.
                score = Math.Max(score, RowVisualSignatureExtractor.Distance(before[row + shift], after[row]));
            }

            return score;
        }

        var oneScore = ScoreFor(1);
        var twoScore = ScoreFor(2);
        var oneValid = oneScore <= MatchTolerance;
        var twoValid = twoScore <= MatchTolerance;

        if (oneValid && twoValid)
        {
            if (Math.Abs(oneScore - twoScore) >= ClearMargin)
            {
                return oneScore < twoScore
                    ? new RowShiftDecision(RowShiftKind.OneRow, 1, oneScore, twoScore, "one row (clear)")
                    : new RowShiftDecision(RowShiftKind.TwoRows, 2, twoScore, oneScore, "two rows (clear)");
            }

            return new RowShiftDecision(RowShiftKind.Ambiguous, 0, Math.Min(oneScore, twoScore), Math.Max(oneScore, twoScore), "one vs two rows ambiguous");
        }

        if (oneValid)
        {
            return new RowShiftDecision(RowShiftKind.OneRow, 1, oneScore, twoScore, "one row");
        }

        if (twoValid)
        {
            return new RowShiftDecision(RowShiftKind.TwoRows, 2, twoScore, oneScore, "two rows");
        }

        return new RowShiftDecision(RowShiftKind.Ambiguous, 0, Math.Min(oneScore, twoScore), Math.Max(oneScore, twoScore), "no row match");
    }
}
