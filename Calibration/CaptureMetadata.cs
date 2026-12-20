namespace ZZZManager.Calibration;

/// <summary>
/// Sidecar written next to every calibration capture (&lt;capture&gt;.json). It records everything needed
/// to interpret the screenshot later: which shot it is, the game client geometry, DPI and the
/// capture backend that produced it.
/// </summary>
public sealed class CaptureMetadata
{
    public string ShotId { get; set; } = "";
    public string ShotTitle { get; set; } = "";
    public bool RequiredShot { get; set; }
    public string Note { get; set; } = "";
    public DateTimeOffset CapturedAt { get; set; }
    public string AppVersion { get; set; } = "";
    public string ProcessName { get; set; } = "";
    public string ProfileName { get; set; } = "";
    public int ClientX { get; set; }
    public int ClientY { get; set; }
    public int ClientWidth { get; set; }
    public int ClientHeight { get; set; }
    public int Dpi { get; set; }
    public string CaptureModeRequested { get; set; } = "";
    public string CaptureModeActive { get; set; } = "";
    public string CaptureFrameBackend { get; set; } = "";
    public int ImageWidth { get; set; }
    public int ImageHeight { get; set; }
    public string ImageFile { get; set; } = "";
    public string ImageSha256 { get; set; } = "";
    public double CaptureMilliseconds { get; set; }
    public double TotalMilliseconds { get; set; }
    public string CaptureHealthPassed { get; set; } = "";
    public int CaptureHealthScore { get; set; }
    public int MeanLuminance { get; set; }
    public int EdgeDensityPermille { get; set; }
    public List<string> Log { get; set; } = new();
}
