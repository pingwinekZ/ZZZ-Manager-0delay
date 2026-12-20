namespace ZZZManager.Scanning;

public enum CaptureMode
{
    Gdi,
    Dxgi
}

/// <summary>
/// Row-scroll acceptance policy kept for the selection-anchor scroll coordinator.
/// </summary>
public enum ScrollAcceptMode
{
    Safe,
    EarlyOneRow
}

/// <summary>
/// Foundation options kept from the upstream scanner: process/window selection, capture backend
/// and selection-anchor scrolling. Job and action options are added by later milestones.
/// </summary>
public sealed class ScanOptions
{
    public const string DefaultProfileName = "warehouse-en-1920x1080";

    public string ProcessName { get; set; } = "ZenlessZoneZero";
    public string ProfileName { get; set; } = DefaultProfileName;
    public SelectionAnchorMode? SelectionAnchorMode { get; set; }
    public bool AnchorForceActive { get; set; }
    public bool BringToFront { get; set; } = true;
    public bool ShowDebugImages { get; set; }
    public CaptureMode CaptureMode { get; set; } = CaptureMode.Gdi;
}
