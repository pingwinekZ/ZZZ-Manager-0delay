namespace ZZZManager.Calibration;

/// <summary>Identifies a rectangle or a point in a scan layout profile.</summary>
public readonly record struct ProfileTarget(string Key, bool IsPoint)
{
    public override string ToString() => $"{(IsPoint ? "Point" : "Rect")}: {Key}";
}
