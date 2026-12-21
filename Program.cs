using System.Text.Json;
using ZZZManager.Calibration;
using ZZZManager.Core;
using ZZZManager.Interop;
using ZZZManager.Ocr;
using ZZZManager.Scanning;
using ZZZManager.Ui;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length > 0)
        {
            // WinExe subsystem: attach to the parent console so command-line output is visible.
            try
            {
                NativeMethods.AttachConsole(NativeMethods.AttachParentProcess);
            }
            catch
            {
            }

            return RunCommandLine(args);
        }

        NativeMethods.TryEnablePerMonitorDpiAwareness();
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
        return 0;
    }

    private static int RunCommandLine(string[] args)
    {
        try
        {
            var command = args[0].ToLowerInvariant();
            return command switch
            {
                "--help" or "-h" or "/?" or "help" => PrintUsage(),
                "--list-shots" => ListShots(),
                "--preflight" => RunPreflight(args),
                "--capture" => RunCapture(args),
                "--ocr-smoke" => RunOcrSmoke(args),
                "--scan-verify" => RunScanVerify(args),
                _ => UnknownCommand(args[0])
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"error={ex.GetType().Name}: {ex.Message}");
            return 1;
        }
    }

    private static int PrintUsage()
    {
        Console.WriteLine(
            """
            ZZZ Manager — calibration / capture tool and local Manager server

            Usage:
              ZZZManager.exe                                Open the calibration + Manager window.
              ZZZManager.exe --list-shots                   List calibration shot ids.
              ZZZManager.exe --preflight                    Report profiles, OCR model and game window status (JSON).
              ZZZManager.exe --capture <shot-id> [options]  Capture the game client area for a checklist shot.
                  --process <name>     Game process name (default: ZenlessZoneZero).
                  --backend gdi|dxgi   Capture backend (default: gdi).
                  --out <dir>          Capture folder (default: <repo>/calibration/captures).
                  --profile <name>     Layout profile name (default: warehouse-en-1920x1080).
                  --note <text>        Note stored in the JSON sidecar.
                  --no-front           Do not bring the game window to the front first.
              ZZZManager.exe --ocr-smoke [--image <png>] [--profile <name>]
                                    Load PP-OCRv5 and optionally OCR a captured PNG.
              ZZZManager.exe --scan-verify [--process <name>] [--backend gdi|dxgi]
                              [--profile <name>] [--json]
                                    Walk the open Drive Disc storage (verify only; no action keys).
            """);
        return 0;
    }

    private static int ListShots()
    {
        foreach (var shot in CalibrationChecklist.Shots)
        {
            Console.WriteLine($"{shot.Id} | {(shot.Required ? "required" : "optional")} | {shot.Group} | {shot.Title}");
        }

        Console.WriteLine($"Required shots: {CalibrationChecklist.RequiredCount} / {CalibrationChecklist.Shots.Count}");
        return 0;
    }

    private static int RunPreflight(string[] args)
    {
        var profileFile = AppPaths.DataFile("scan_profiles.json");
        var profiles = ScanProfileFile.Load();
        var processName = ReadOption(args, "--process") ?? "ZenlessZoneZero";
        var ocrStatus = OcrModelPreflight.Check(loadSession: false);

        object gameWindow;
        try
        {
            using var window = GameWindow.Find(processName);
            window.ConfigureCaptureMode(ResolveBackend(args), null);
            gameWindow = new
            {
                process = processName,
                found = true,
                error = (string?)null,
                client = new { x = window.ClientScreenRect.X, y = window.ClientScreenRect.Y, width = window.ClientScreenRect.Width, height = window.ClientScreenRect.Height },
                dpi = window.Dpi,
                captureActive = window.ActiveCaptureMode,
                captureFrameBackend = window.ActiveFrameBackend,
                is1920x1080 = window.ClientScreenRect.Width == 1920 && window.ClientScreenRect.Height == 1080
            };
        }
        catch (Exception ex)
        {
            gameWindow = new
            {
                process = processName,
                found = false,
                error = ex.Message,
                client = (object?)null,
                dpi = 0,
                captureActive = "",
                captureFrameBackend = "",
                is1920x1080 = false
            };
        }

        var ok = ocrStatus.Ok && profiles.Profiles.Count > 0;
        var report = new
        {
            ok,
            appVersion = AppInfo.Version,
            baseDirectory = AppPaths.BaseDirectory,
            projectDirectory = AppPaths.FindProjectDirectory(),
            captureRoot = CalibrationPaths.ResolveCaptureRoot(ReadOption(args, "--out")),
            profileFile,
            profileVersion = profiles.Version,
            profiles = profiles.Profiles.Select(profile => new
            {
                profile.Name,
                standardScreen = profile.StandardScreen,
                warehouseTitle = profile.VisualProbes.WarehousePreflight.WarehouseTitle,
                rectangles = profile.Rectangles.Count,
                points = profile.Points.Count
            }).ToArray(),
            ocrModel = new
            {
                ok = ocrStatus.Ok,
                summary = ocrStatus.Summary,
                modelPath = ocrStatus.ModelPath,
                dictionaryPath = ocrStatus.DictPath,
                modelExists = ocrStatus.ModelExists,
                dictionaryExists = ocrStatus.DictExists,
                sha256 = ocrStatus.ModelSha256,
                expectedSha256 = OcrModelPreflight.ExpectedModelSha256,
                hashMatches = ocrStatus.ExpectedHashMatches,
                detail = ocrStatus.Detail
            },
            gameWindow
        };
        Console.WriteLine(JsonSerializer.Serialize(report, JsonDefaults.Write));
        return ok ? 0 : 1;
    }

    private static int RunCapture(string[] args)
    {
        if (args.Length < 2 || args[1].StartsWith("--", StringComparison.Ordinal))
        {
            Console.Error.WriteLine("Usage: ZZZManager.exe --capture <shot-id> [--process name] [--backend gdi|dxgi] [--out dir] [--profile name] [--note text] [--no-front]");
            return 2;
        }

        var shotId = args[1];
        var processName = ReadOption(args, "--process") ?? "ZenlessZoneZero";
        var backend = ResolveBackend(args);
        var outputRoot = CalibrationPaths.ResolveCaptureRoot(ReadOption(args, "--out"));
        var profileName = ReadOption(args, "--profile") ?? ScanOptions.DefaultProfileName;
        var note = ReadOption(args, "--note");
        var bringToFront = !HasFlag(args, "--no-front");

        var request = new CaptureRequest(shotId, processName, backend, outputRoot, profileName, note, bringToFront);
        var outcome = CalibrationCapturer.Capture(request, message => Console.WriteLine($"log={message}"));
        Console.WriteLine($"ok={(outcome.Success ? "true" : "false")}");
        Console.WriteLine($"message={outcome.Message}");
        if (outcome.Success)
        {
            Console.WriteLine($"image={outcome.ImagePath}");
            Console.WriteLine($"metadata={outcome.MetadataPath}");
            return 0;
        }

        Console.Error.WriteLine($"error={outcome.Message}");
        return 1;
    }

    private static int RunOcrSmoke(string[] args)
    {
        var status = OcrModelPreflight.Check(loadSession: false);
        if (!status.Ok)
        {
            Console.Error.WriteLine($"ok=false");
            Console.Error.WriteLine($"error={status.Summary}: {status.Detail}");
            return 1;
        }

        using var recognizer = new PaddleOcrRecognizer(AppPaths.ModelFile, AppPaths.CharacterDictFile, intraOpThreads: 2);
        Console.WriteLine($"ok=true");
        Console.WriteLine($"model={status.Summary}");
        Console.WriteLine($"modelPath={status.ModelPath}");
        Console.WriteLine($"dictionaryPath={status.DictPath}");
        Console.WriteLine($"sha256={status.ModelSha256}");

        var imagePath = ReadOption(args, "--image");
        if (string.IsNullOrWhiteSpace(imagePath))
        {
            return 0;
        }

        if (!File.Exists(imagePath))
        {
            Console.Error.WriteLine($"error=Image not found: {imagePath}");
            return 2;
        }

        var profiles = ScanProfileFile.Load();
        var profileName = ReadOption(args, "--profile") ?? ScanOptions.DefaultProfileName;
        var profile = profiles.ResolveRequired(profileName);
        using var bitmap = new Bitmap(imagePath);
        var inspection = CaptureInspector.Inspect(bitmap, profile, recognizer);
        Console.WriteLine(CaptureInspector.Format(inspection, profile));

        var texts = inspection.Rois.ToDictionary(reading => reading.Key, reading => reading.Text, StringComparer.Ordinal);
        var panel = DiscPanelText.ParsePanel(key => texts.GetValueOrDefault(key));
        var state = DiscStateProbe.Read(bitmap, profile);
        var interpretation = DiscPanelInterpreter.Interpret(GameCatalogs.LoadDefault(), panel, state.Rarity);
        Console.WriteLine();
        Console.WriteLine($"Panel state: locked={FormatFlag(state.Locked)}, discarded={FormatFlag(state.Discarded)}, rarity={state.Rarity ?? "unreadable"}");
        if (interpretation.Disc is { } disc)
        {
            Console.WriteLine($"Fingerprint: {disc.SetKey} [{disc.SlotKey}] {disc.Rarity} Lv.{disc.Level} {disc.MainStatKey}; " +
                string.Join(", ", disc.Substats.Select(stat => $"{stat.Key}+{stat.Upgrades}")));
        }
        else
        {
            Console.WriteLine($"Fingerprint: UNREADABLE: {interpretation.ProblemSummary}");
        }

        return 0;
    }

    private static int RunScanVerify(string[] args)
    {
        var options = new ScanOptions
        {
            ProcessName = ReadOption(args, "--process") ?? "ZenlessZoneZero",
            ProfileName = ReadOption(args, "--profile") ?? ScanOptions.DefaultProfileName,
            CaptureMode = ResolveBackend(args),
            BringToFront = !HasFlag(args, "--no-front"),
        };
        var catalogs = GameCatalogs.LoadDefault();
        var source = new GameWarehouseScanSource(options, catalogs, message => Console.WriteLine($"log={message}"));
        var report = Task.Run(() => source.ScanAsync(CancellationToken.None)).GetAwaiter().GetResult();
        if (HasFlag(args, "--json"))
        {
            Console.WriteLine(JsonSerializer.Serialize(report, JsonDefaults.Write));
        }
        else
        {
            Console.Write(WarehouseVerifier.FormatReport(report));
        }

        return report.Complete ? 0 : 1;
    }

    private static string FormatFlag(bool? value) => value switch
    {
        true => "true",
        false => "false",
        _ => "unreadable",
    };

    private static int UnknownCommand(string command)
    {
        Console.Error.WriteLine($"Unknown command: {command}");
        PrintUsage();
        return 2;
    }

    private static CaptureMode ResolveBackend(string[] args)
    {
        var value = ReadOption(args, "--backend");
        if (string.IsNullOrWhiteSpace(value))
        {
            return CaptureMode.Gdi;
        }

        if (Enum.TryParse<CaptureMode>(value, ignoreCase: true, out var mode) && Enum.IsDefined(mode))
        {
            return mode;
        }

        throw new ArgumentException($"Unknown capture backend: {value}. Expected gdi or dxgi.");
    }

    private static string? ReadOption(string[] args, string optionName)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], optionName, StringComparison.OrdinalIgnoreCase))
            {
                return args[i + 1];
            }
        }

        return null;
    }

    private static bool HasFlag(string[] args, string flag)
    {
        return args.Any(arg => string.Equals(arg, flag, StringComparison.OrdinalIgnoreCase));
    }
}
