using System.Diagnostics;
using System.Drawing.Imaging;
using System.Security.Cryptography;
using System.Text.Json;
using ZZZManager.Core;
using ZZZManager.Scanning;

namespace ZZZManager.Calibration;

public sealed record CaptureRequest(
    string ShotId,
    string ProcessName,
    CaptureMode Backend,
    string OutputRoot,
    string ProfileName = ScanOptions.DefaultProfileName,
    string? Note = null,
    bool BringGameToFront = true);

public sealed record CaptureOutcome(
    bool Success,
    string Message,
    string ImagePath,
    string MetadataPath,
    CaptureMetadata? Metadata);

/// <summary>
/// Captures the game client area into the calibration folder. Fail closed: a capture is only
/// reported as saved after the PNG and its JSON sidecar were both written.
/// </summary>
public static class CalibrationCapturer
{
    public static CaptureOutcome Capture(CaptureRequest request, Action<string>? log = null)
    {
        var shot = CalibrationChecklist.Find(request.ShotId);
        if (shot is null)
        {
            return new CaptureOutcome(false, $"Unknown calibration shot id: {request.ShotId}", "", "", null);
        }

        if (string.IsNullOrWhiteSpace(request.ProcessName))
        {
            return new CaptureOutcome(false, "A game process name is required.", "", "", null);
        }

        var total = Stopwatch.StartNew();
        var messages = new List<string>();
        void Log(string message)
        {
            messages.Add(message);
            log?.Invoke(message);
        }

        try
        {
            var outputRoot = Path.GetFullPath(request.OutputRoot);
            Directory.CreateDirectory(outputRoot);
            var timestamp = DateTimeOffset.Now;
            var baseName = $"{timestamp:yyyyMMdd-HHmmss-fff}-{shot.Id}";
            var imagePath = Path.Combine(outputRoot, baseName + ".png");
            var metadataPath = Path.Combine(outputRoot, baseName + ".json");

            using var window = GameWindow.Find(request.ProcessName);
            Log($"Game window found: client {window.ClientScreenRect.Width}x{window.ClientScreenRect.Height} " +
                $"at ({window.ClientScreenRect.X},{window.ClientScreenRect.Y}), DPI {window.Dpi}.");
            window.ConfigureCaptureMode(request.Backend, Log);
            if (request.BringGameToFront)
            {
                window.BringToFront();
                Thread.Sleep(300);
            }

            var captureWatch = Stopwatch.StartNew();
            using var frame = window.CaptureFrame(window.ClientScreenRect);
            using var bitmap = frame.ToBitmap();
            captureWatch.Stop();

            if (bitmap.Width <= 0 || bitmap.Height <= 0)
            {
                throw new InvalidOperationException("The capture returned an empty image.");
            }

            bitmap.Save(imagePath, ImageFormat.Png);
            var health = WarehousePreflightEvaluator.EvaluateCaptureHealth(bitmap);

            var metadata = new CaptureMetadata
            {
                ShotId = shot.Id,
                ShotTitle = shot.Title,
                RequiredShot = shot.Required,
                Note = request.Note?.Trim() ?? "",
                CapturedAt = timestamp,
                AppVersion = AppInfo.Version,
                ProcessName = request.ProcessName,
                ProfileName = request.ProfileName,
                ClientX = window.ClientScreenRect.X,
                ClientY = window.ClientScreenRect.Y,
                ClientWidth = window.ClientScreenRect.Width,
                ClientHeight = window.ClientScreenRect.Height,
                Dpi = window.Dpi,
                CaptureModeRequested = request.Backend.ToString().ToLowerInvariant(),
                CaptureModeActive = window.ActiveCaptureMode,
                CaptureFrameBackend = window.ActiveFrameBackend,
                ImageWidth = bitmap.Width,
                ImageHeight = bitmap.Height,
                ImageFile = Path.GetFileName(imagePath),
                ImageSha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(imagePath))).ToLowerInvariant(),
                CaptureMilliseconds = Math.Round(captureWatch.Elapsed.TotalMilliseconds, 1),
                TotalMilliseconds = Math.Round(total.Elapsed.TotalMilliseconds, 1),
                CaptureHealthPassed = health.Passed ? "true" : "false",
                CaptureHealthScore = health.Score,
                MeanLuminance = health.MeanLuminance,
                EdgeDensityPermille = health.EdgeDensityPermille,
                Log = new List<string>(messages)
            };

            File.WriteAllText(metadataPath, JsonSerializer.Serialize(metadata, JsonDefaults.Write));
            var message = $"Captured '{shot.Id}' ({bitmap.Width}x{bitmap.Height}, {window.ActiveCaptureMode}/{window.ActiveFrameBackend}, " +
                $"{metadata.CaptureMilliseconds:F0} ms) -> {imagePath}";
            Log(message);
            return new CaptureOutcome(true, message, imagePath, metadataPath, metadata);
        }
        catch (Exception ex)
        {
            var message = ex is InvalidOperationException or ScannerFailureException
                ? ex.Message
                : $"{ex.GetType().Name}: {ex.Message}";
            Log($"Capture failed: {message}");
            return new CaptureOutcome(false, message, "", "", null);
        }
    }
}
