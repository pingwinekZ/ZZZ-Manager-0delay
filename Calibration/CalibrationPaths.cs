using ZZZManager.Core;

namespace ZZZManager.Calibration;

public static class CalibrationPaths
{
    public const string CaptureDirectoryEnvironmentVariable = "ZZZ_MANAGER_CALIBRATION_DIR";

    /// <summary>
    /// Resolves the folder calibration captures are written to:
    /// explicit argument → ZZZ_MANAGER_CALIBRATION_DIR → &lt;repo&gt;/calibration/captures when running
    /// from a source tree → &lt;binary&gt;/calibration/captures.
    /// </summary>
    public static string ResolveCaptureRoot(string? explicitRoot = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitRoot))
        {
            return Path.GetFullPath(explicitRoot);
        }

        var configured = Environment.GetEnvironmentVariable(CaptureDirectoryEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return Path.GetFullPath(configured);
        }

        var projectDirectory = AppPaths.FindProjectDirectory();
        if (File.Exists(Path.Combine(projectDirectory, AppPaths.ProjectFileName)))
        {
            return Path.Combine(projectDirectory, "calibration", "captures");
        }

        return Path.Combine(AppPaths.BaseDirectory, "calibration", "captures");
    }

    public static int CountCaptures(string captureRoot, string shotId)
    {
        if (!Directory.Exists(captureRoot))
        {
            return 0;
        }

        try
        {
            return Directory.EnumerateFiles(captureRoot, "*-" + shotId + ".png", SearchOption.TopDirectoryOnly).Count();
        }
        catch (IOException)
        {
            return 0;
        }
        catch (UnauthorizedAccessException)
        {
            return 0;
        }
    }
}
