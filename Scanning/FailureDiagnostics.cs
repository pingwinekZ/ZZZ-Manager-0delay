using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using ZZZManager.Core;
using ZZZManager.Server;

namespace ZZZManager.Scanning;

/// <summary>
/// Saves a screenshot, a short recent log and the instruction state when a job instruction
/// fails with <c>ui_error</c> or <c>ocr_error</c>. Files go to <c>Data/diagnostics</c> next to
/// the app. Capture problems never fail the job; the state file records the capture error.
/// </summary>
public sealed class FailureDiagnostics
{
    private const int MaxRecentLogLines = 250;
    private const int SavedLogLines = 120;
    private const int KeepFailureSets = 30;

    private readonly object _gate = new();
    private readonly Queue<string> _recentLog = new();

    public string Directory { get; set; } = DefaultDirectory;

    public string ProcessName { get; set; } = "ZenlessZoneZero";

    /// <summary>Observed wait latencies appended to each failure state for timing diagnostics.</summary>
    public WaitTelemetry? WaitTelemetry { get; set; }

    /// <summary>Test hook: returns the screenshot image instead of capturing the game window.</summary>
    public Func<Bitmap?>? CaptureScreenshot { get; set; }

    /// <summary>Receives a short message when diagnostics are saved or fail to save.</summary>
    public event Action<string>? Log;

    public static string DefaultDirectory => Path.Combine(AppPaths.DataDirectory, "diagnostics");

    public void AddLog(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        var line = $"[{DateTime.Now:HH:mm:ss}] {message.ReplaceLineEndings(" ")}";
        lock (_gate)
        {
            _recentLog.Enqueue(line);
            while (_recentLog.Count > MaxRecentLogLines)
            {
                _recentLog.Dequeue();
            }
        }
    }

    public void CaptureFailure(InstructionFailureContext failure)
    {
        try
        {
            if (failure.Result.Outcome is not (InstructionOutcome.UiError or InstructionOutcome.OcrError))
            {
                return;
            }

            System.IO.Directory.CreateDirectory(Directory);
            var now = DateTime.Now;
            var prefix = $"{now:yyyyMMdd-HHmmss-fff}_{Sanitize(failure.JobId)}_{failure.Index}_{Sanitize(failure.Instruction.Id)}";
            string? screenshotPath = null;
            string? screenshotError = null;

            try
            {
                using var image = CaptureImage();
                if (image is not null)
                {
                    screenshotPath = Path.Combine(Directory, prefix + ".png");
                    image.Save(screenshotPath, System.Drawing.Imaging.ImageFormat.Png);
                }
                else
                {
                    screenshotError = "No screenshot was returned.";
                }
            }
            catch (Exception ex)
            {
                screenshotError = $"{ex.GetType().Name}: {ex.Message}";
            }

            string[] recent;
            lock (_gate)
            {
                recent = _recentLog.ToArray();
            }

            if (recent.Length > SavedLogLines)
            {
                recent = recent[^SavedLogLines..];
            }

            var logPath = Path.Combine(Directory, prefix + ".log");
            var logLines = new List<string>(recent);
            if (logLines.Count == 0)
            {
                logLines.Add($"[{now:HH:mm:ss}] (no recent log lines)");
            }

            var timings = WaitTelemetry?.Snapshot() ?? Array.Empty<WaitTiming>();
            if (timings.Length > 0)
            {
                logLines.Add($"[{now:HH:mm:ss}] Observed wait latencies ({timings.Length}):");
                foreach (var timing in timings)
                {
                    logLines.Add($"[{timing.RecordedAt:HH:mm:ss}] {WaitTelemetry.Format(timing)}");
                }
            }

            File.WriteAllLines(logPath, logLines);

            var statePath = Path.Combine(Directory, prefix + ".json");
            var state = BuildState(failure, now, screenshotPath, screenshotError, logPath);
            File.WriteAllText(statePath, JsonSerializer.Serialize(state, JsonDefaults.Write));

            Prune();
            SafeLog(
                $"Failure details saved: {Directory}{Path.DirectorySeparatorChar}{Path.GetFileName(statePath)}" +
                (screenshotPath is null ? " (no screenshot)" : $" + {Path.GetFileName(screenshotPath)}") +
                (screenshotError is null ? string.Empty : $" (screenshot failed: {screenshotError})"));
        }
        catch (Exception ex)
        {
            SafeLog($"Could not save failure diagnostics: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>
    /// Creates a zip with the diagnostics folder, settings, crash log and a short summary.
    /// </summary>
    public string ExportBundle(string destinationZip)
    {
        if (string.IsNullOrWhiteSpace(destinationZip))
        {
            throw new ArgumentException("A destination zip path is required.", nameof(destinationZip));
        }

        var staging = Path.Combine(Path.GetTempPath(), "zzzmanager-diagnostics-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(staging);
        try
        {
            var diagnosticsOut = Path.Combine(staging, "diagnostics");
            System.IO.Directory.CreateDirectory(diagnosticsOut);
            var files = new List<string>();
            if (System.IO.Directory.Exists(Directory))
            {
                foreach (var file in System.IO.Directory.GetFiles(Directory))
                {
                    var name = Path.GetFileName(file);
                    File.Copy(file, Path.Combine(diagnosticsOut, name), overwrite: true);
                    files.Add(name);
                }
            }

            if (File.Exists(ManagerSettings.SettingsPath))
            {
                File.Copy(ManagerSettings.SettingsPath, Path.Combine(staging, "manager_settings.json"), overwrite: true);
            }

            var errorLog = Path.Combine(AppPaths.DataDirectory, "error.log");
            if (File.Exists(errorLog))
            {
                File.Copy(errorLog, Path.Combine(staging, "error.log"), overwrite: true);
            }

            var summary = new StringBuilder();
            summary.AppendLine("ZZZ Manager diagnostics");
            summary.AppendLine($"Exported: {DateTimeOffset.Now:O}");
            summary.AppendLine($"App version: {AppInfo.Version} ({AppInfo.AssemblyVersion})");
            summary.AppendLine($"OS: {RuntimeInformation.OSDescription}");
            summary.AppendLine($"Game process: {ProcessName}");
            summary.AppendLine($"Diagnostics folder: {Directory}");
            summary.AppendLine($"Failure files: {files.Count}");
            foreach (var name in files.OrderBy(name => name, StringComparer.OrdinalIgnoreCase))
            {
                summary.AppendLine($"  {name}");
            }

            File.WriteAllText(Path.Combine(staging, "summary.txt"), summary.ToString());

            var parent = Path.GetDirectoryName(Path.GetFullPath(destinationZip));
            if (!string.IsNullOrEmpty(parent))
            {
                System.IO.Directory.CreateDirectory(parent);
            }

            if (File.Exists(destinationZip))
            {
                File.Delete(destinationZip);
            }

            ZipFile.CreateFromDirectory(staging, destinationZip, CompressionLevel.Optimal, includeBaseDirectory: false);
            return destinationZip;
        }
        finally
        {
            try
            {
                System.IO.Directory.Delete(staging, recursive: true);
            }
            catch
            {
            }
        }
    }

    private Bitmap? CaptureImage()
    {
        if (CaptureScreenshot is not null)
        {
            return CaptureScreenshot();
        }

        using var window = GameWindow.Find(ProcessName);
        window.ConfigureCaptureMode(CaptureMode.Gdi, null);
        return window.Capture(window.ClientScreenRect);
    }

    private Dictionary<string, object?> BuildState(
        InstructionFailureContext failure,
        DateTime now,
        string? screenshotPath,
        string? screenshotError,
        string logPath)
    {
        var instruction = failure.Instruction;
        var disc = instruction.Disc;
        return new Dictionary<string, object?>
        {
            ["timestamp"] = now.ToString("O"),
            ["appVersion"] = AppInfo.Version,
            ["assemblyVersion"] = AppInfo.AssemblyVersion,
            ["os"] = RuntimeInformation.OSDescription,
            ["processName"] = ProcessName,
            ["jobId"] = failure.JobId,
            ["index"] = failure.Index,
            ["total"] = failure.Total,
            ["dryRun"] = failure.DryRun,
            ["status"] = failure.Result.Outcome == InstructionOutcome.OcrError ? "ocr_error" : "ui_error",
            ["message"] = failure.Result.Message,
            ["screenshot"] = screenshotPath is null ? null : Path.GetFileName(screenshotPath),
            ["screenshotError"] = screenshotError,
            ["logFile"] = Path.GetFileName(logPath),
            ["observedLatencies"] = WaitTelemetry?.Snapshot()
                .Select(timing => new Dictionary<string, object?>
                {
                    ["action"] = timing.Action,
                    ["elapsedMs"] = timing.ElapsedMs,
                    ["polls"] = timing.Polls,
                    ["timedOut"] = timing.TimedOut,
                    ["recordedAt"] = timing.RecordedAt.ToString("O"),
                })
                .ToList(),
            ["instruction"] = new Dictionary<string, object?>
            {
                ["id"] = instruction.Id,
                ["action"] = instruction.Action.ToString().ToLowerInvariant(),
                ["targetLocation"] = instruction.TargetLocation,
                ["tuneCount"] = instruction.TuneCount,
                ["tuneAfter"] = instruction.TuneAfter,
                ["disc"] = new Dictionary<string, object?>
                {
                    ["setKey"] = disc.SetKey,
                    ["slotKey"] = disc.SlotKey,
                    ["rarity"] = disc.Rarity,
                    ["level"] = disc.Level,
                    ["mainStatKey"] = disc.MainStatKey,
                    ["location"] = disc.Location,
                    ["lock"] = disc.Lock,
                    ["substats"] = disc.Substats?.Select(substat => new Dictionary<string, object?>
                    {
                        ["key"] = substat.Key,
                        ["upgrades"] = substat.Upgrades,
                        ["value"] = substat.Value,
                    }).ToList(),
                },
            },
        };
    }

    private void Prune()
    {
        try
        {
            var stateFiles = new System.IO.DirectoryInfo(Directory)
                .GetFiles("*.json")
                .OrderByDescending(file => file.LastWriteTimeUtc)
                .ToList();
            foreach (var old in stateFiles.Skip(KeepFailureSets))
            {
                var prefix = Path.GetFileNameWithoutExtension(old.Name);
                foreach (var extension in new[] { ".json", ".log", ".png" })
                {
                    try
                    {
                        var path = Path.Combine(Directory, prefix + extension);
                        if (File.Exists(path))
                        {
                            File.Delete(path);
                        }
                    }
                    catch
                    {
                    }
                }
            }
        }
        catch
        {
        }
    }

    private static string Sanitize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "unknown";
        }

        var builder = new StringBuilder();
        foreach (var ch in value.Trim())
        {
            builder.Append(char.IsLetterOrDigit(ch) || ch is '-' or '_' or '.' ? ch : '_');
            if (builder.Length >= 32)
            {
                break;
            }
        }

        return builder.Length == 0 ? "unknown" : builder.ToString();
    }

    private void SafeLog(string message)
    {
        try
        {
            Log?.Invoke(message);
        }
        catch
        {
        }
    }
}
