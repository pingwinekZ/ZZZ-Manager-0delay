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
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => ReportUiCrash(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            WriteCrashLog(e.ExceptionObject as Exception ?? new Exception(e.ExceptionObject?.ToString() ?? "Unknown error"));
        try
        {
#if DEBUG
            // Debug builds keep the calibration, capture, OCR and test tools.
            Application.Run(new MainForm());
#else
            // Release builds and the release package show only the end-user manager window.
            Application.Run(new UserMainForm());
#endif
            return 0;
        }
        catch (Exception ex)
        {
            ReportUiCrash(ex);
            return 1;
        }
    }

    private static void ReportUiCrash(Exception exception)
    {
        var logPath = WriteCrashLog(exception);
        try
        {
            MessageBox.Show(
                $"ZZZ Manager stopped because of an error.\n\n{exception.Message}\n\n" +
                (logPath is null ? "The error log could not be written." : $"Details were written to:\n{logPath}"),
                "ZZZ Manager error",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
        catch
        {
        }
    }

    private static string? WriteCrashLog(Exception exception)
    {
        try
        {
            var directory = AppPaths.DataDirectory;
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, "error.log");
            File.AppendAllText(
                path,
                $"[{DateTimeOffset.Now:O}] ZZZ Manager {AppInfo.Version} ({AppInfo.AssemblyVersion})\n{exception}\n\n");
            return path;
        }
        catch
        {
            return null;
        }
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
                "--agent-name-smoke" => RunAgentNameSmoke(args),
                "--agent-cycle-test" => RunAgentCycleTest(args),
                "--equip-recognize" => RunEquipRecognize(args),
                "--equip-execute" => RunEquipExecute(args),
                "--tune" => RunTune(args),
                "--upgrade" => RunUpgrade(args),
                "--dismantle-discarded" => RunDismantleDiscarded(args),
                "--filter-test" => RunFilterTest(args),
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
                  --backend gdi|dxgi|wgc   Capture backend (default: gdi).
                  --out <dir>          Capture folder (default: <repo>/calibration/captures).
                  --profile <name>     Layout profile name (default: warehouse-en-1920x1080).
                  --note <text>        Note stored in the JSON sidecar.
                  --no-front           Do not bring the game window to the front first.
              ZZZManager.exe --ocr-smoke [--image <png>] [--profile <name>] [--slot <1-6>]
                                    Load PP-OCRv5 and optionally OCR a captured PNG.
              ZZZManager.exe --agent-name-smoke --image <png> [--profile <name>]
                                    OCR the agent-name header and match it to a catalog agent key.
              ZZZManager.exe --agent-cycle-test [--profile <name>] [--process <name>] [--max <n>] [--settle <ms>]
                                     Scan the agent name, click the right arrow, and loop until the same agent is seen again.
              ZZZManager.exe --equip-recognize --agent <key> --set <key> --slot <1-6> --rarity <S|A|B> --level <n> --mainstat <key>
                                     [--profile <name>] [--process <name>] [--filter]
                                     Recognition-only /equip scan: open Equipment tab, select slot, page disc list, match target fingerprint.
                                     --filter applies the target set filter in the slot list (cleared afterwards).
              ZZZManager.exe --equip-execute (--target <agentKey> | --unequip --agent <ownerKey>) --set <key> --slot <1-6>
                                     --rarity <S|A|B> --level <n> --mainstat <key> [--substats key:upgrades,key:upgrades]
                                     [--agent <key>] [--process <name>] [--dry-run] [--filter]
                                     Execute one /equip instruction: find the target disc in the agent's slot list, click
                                     Equip/Replace/Remove, confirm the owner-switch prompt, verify the action button.
                                     --dry-run verifies and prints the button but clicks nothing. --filter uses the in-game set filter.
              ZZZManager.exe --tune --set <key> [--slot <1-6|random>] [--mainstat <key>] [--substats <key,key>]
                              [--count <1|10>] [--after return|again] [--process <name>] [--dry-run]
                                    Create one Drive Disc in Drive Disc Customization: select the set, partition,
                                    main stat and sub-stats, press Tune x01/x10, skip the animation, verify the
                                    Tuning Results screen and press Return or Tune Again.
              ZZZManager.exe --upgrade --agent <key> --set <key> --slot <1-6> --rarity <S|A|B> --level <n> --mainstat <key>
                              [--substats key:upgrades,key:upgrades] [--targetlevel <3|6|9|12|15>]
                              [--process <name>] [--dry-run] [--filter]
                                    Execute one /upgrade instruction: open the agent's equipment slot list, select the
                                    matching disc (equipped or not), click Enhance, press "Add until next stage" and
                                    Upgrade until the target level (default: rarity max) is reached, then close the menu.
                                    --substats is optional (set, slot, rarity and main stat are always matched).
              ZZZManager.exe --dismantle-discarded [--process <name>] [--dry-run]
                                    Dismantle all Drive Discs marked as discarded: open the Dismantle Drive Discs screen (from
                                    Drive Disc Storage or the Drive Disc creation menu), click Quick Select -> Select all
                                    discarded -> Confirm -> Dismantle, confirm the S-Rank prompt and the Obtained screen, and
                                    verify that 0 discs are selected afterwards. This destroys the marked discs.
              ZZZManager.exe --filter-test [--context warehouse|agent] [--sets <key,key> | --all-sets] [--partitions <n,n>]
                              [--profile <name>] [--process <name>] [--backend gdi|dxgi|wgc] [--no-front] [--dry-run]
                                    Exercise the in-game Drive Disc filter: apply the given sets/partitions, verify,
                                    then reset and verify the empty filter state. --dry-run prints the request only.
                                    --all-sets tries every set in the catalog (reads all dialog pages).
              ZZZManager.exe --scan-verify [--process <name>] [--backend gdi|dxgi|wgc]
                              [--profile <name>] [--json] [--filter-set <key,key>] [--filter-slot <1-6,1-6>]
                                    Walk Drive Disc storage (opens it with B from the in-game screen if needed; verify only, no action keys).
                                    With --filter-set/--filter-slot the list is filtered first and cleared afterwards.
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
            Console.Error.WriteLine("Usage: ZZZManager.exe --capture <shot-id> [--process name] [--backend gdi|dxgi|wgc] [--out dir] [--profile name] [--note text] [--no-front]");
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
        int? expectedSlot = int.TryParse(ReadOption(args, "--slot"), out var slot) && slot is >= 1 and <= 6
            ? slot
            : null;
        var interpretation = DiscPanelInterpreter.Interpret(GameCatalogs.LoadDefault(), panel, state.Rarity, expectedSlot);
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

    private static int RunAgentNameSmoke(string[] args)
    {
        var status = OcrModelPreflight.Check(loadSession: false);
        if (!status.Ok)
        {
            Console.Error.WriteLine($"ok=false");
            Console.Error.WriteLine($"error={status.Summary}: {status.Detail}");
            return 1;
        }

        var imagePath = ReadOption(args, "--image");
        if (string.IsNullOrWhiteSpace(imagePath))
        {
            Console.Error.WriteLine("error=--image <png> is required");
            return 2;
        }

        if (!File.Exists(imagePath))
        {
            Console.Error.WriteLine($"error=Image not found: {imagePath}");
            return 2;
        }

        var profileName = ReadOption(args, "--profile") ?? ScanOptions.DefaultProfileName;
        var profiles = ScanProfileFile.Load();
        var profile = profiles.ResolveRequired(profileName);

        using var recognizer = new PaddleOcrRecognizer(AppPaths.ModelFile, AppPaths.CharacterDictFile, intraOpThreads: 2);
        using var bitmap = new Bitmap(imagePath);

        if (!profile.Rectangles.TryGetValue("agentNameHeader", out var rect))
        {
            Console.Error.WriteLine("error=profile has no agentNameHeader rectangle");
            return 2;
        }
        var header = new Rectangle(rect[0], rect[1], rect[2] - rect[0], rect[3] - rect[1]);
        var scaled = CaptureInspector.ScaleProfileRect(profile, header, bitmap.Size);

        var result = AgentNameRecognizer.Recognize(bitmap, scaled, GameCatalogs.LoadDefault(), recognizer);
        Console.WriteLine($"ok={(result.Recognized ? "true" : "false")}");
        Console.WriteLine($"agentKey={result.AgentKey ?? ""}");
        Console.WriteLine($"agentName={result.AgentName ?? ""}");
        Console.WriteLine($"rawText={result.RawText ?? ""}");
        if (result.Problem is { } problem)
        {
            Console.WriteLine($"problem={problem}");
        }

        return result.Recognized ? 0 : 1;
    }

    private static int RunAgentCycleTest(string[] args)
    {
        var status = OcrModelPreflight.Check(loadSession: false);
        if (!status.Ok)
        {
            Console.Error.WriteLine($"ok=false");
            Console.Error.WriteLine($"error={status.Summary}: {status.Detail}");
            return 1;
        }

        var processName = ReadOption(args, "--process") ?? "ZenlessZoneZero";
        var profileName = ReadOption(args, "--profile") ?? "agent-en-1920x1080";
        var maxLoops = ReadOption(args, "--max");
        var settleMsOpt = ReadOption(args, "--settle");
        var maxAttempts = int.TryParse(maxLoops, out var m) && m > 0 ? m : 80;
        var settleMs = int.TryParse(settleMsOpt, out var s) && s >= 0 ? s : 400;

        using var recognizer = new PaddleOcrRecognizer(AppPaths.ModelFile, AppPaths.CharacterDictFile, intraOpThreads: 2);
        var catalogs = GameCatalogs.LoadDefault();
        var profiles = ScanProfileFile.Load();
        var profile = profiles.ResolveRequired(profileName);

        if (!profile.Rectangles.TryGetValue("agentNameHeader", out var headerRect) ||
            !profile.Points.TryGetValue("agentBarRightArrow", out var arrow))
        {
            Console.Error.WriteLine("error=profile is missing agentNameHeader rectangle or agentBarRightArrow point");
            return 2;
        }

        var header = new Rectangle(headerRect[0], headerRect[1], headerRect[2] - headerRect[0], headerRect[3] - headerRect[1]);
        var clientW = profile.StandardScreen[0];
        var clientH = profile.StandardScreen[1];

        using var window = GameWindow.Find(processName);
        window.ConfigureCaptureMode(CaptureMode.Gdi, null);
        window.BringToFront();

        string? firstKey = null;
        var steps = new List<(int Step, string Key, string Name, bool Recognized)>();
        var consecutiveFailures = 0;

        for (var step = 0; step < maxAttempts; step++)
        {
            using var frame = window.CaptureFrame(window.ClientScreenRect);
            using var bitmap = frame.ToBitmap();
            var scaled = CaptureInspector.ScaleProfileRect(profile, header, bitmap.Size);
            var result = AgentNameRecognizer.Recognize(bitmap, scaled, catalogs, recognizer);

            var line = result.Recognized ? $"{result.AgentKey} ({result.AgentName})" : "UNREADABLE";
            Console.WriteLine($"step={step:D2} name={line}");
            steps.Add((step, result.AgentKey ?? "", result.AgentName ?? "", result.Recognized));

            if (result.Recognized)
            {
                consecutiveFailures = 0;
                if (firstKey is null)
                {
                    firstKey = result.AgentKey;
                    Console.WriteLine($"first={firstKey}");
                }
                else if (string.Equals(result.AgentKey, firstKey, StringComparison.OrdinalIgnoreCase) && step > 0)
                {
                    Console.WriteLine($"cycled back to {firstKey} after {step} right-arrow clicks");
                    return 0;
                }
            }
            else
            {
                consecutiveFailures++;
                if (consecutiveFailures >= 8)
                {
                    Console.Error.WriteLine("error=too many consecutive unreadable agent names");
                    return 1;
                }
            }

            if (step + 1 < maxAttempts)
            {
                var cx = (int)Math.Round(arrow[0] * window.ClientScreenRect.Width / (double)clientW);
                var cy = (int)Math.Round(arrow[1] * window.ClientScreenRect.Height / (double)clientH);
                var screen = new Point(window.ClientScreenRect.X + cx, window.ClientScreenRect.Y + cy);
                window.LeftClick(screen, Math.Max(0, profile.ClickDelayMs));
                Thread.Sleep(settleMs);
            }
        }

        Console.Error.WriteLine($"error=did not cycle back to {firstKey} within {maxAttempts} clicks");
        return 1;
    }

    private static int RunEquipRecognize(string[] args)
    {
        var status = OcrModelPreflight.Check(loadSession: false);
        if (!status.Ok)
        {
            Console.Error.WriteLine($"ok=false");
            Console.Error.WriteLine($"error={status.Summary}: {status.Detail}");
            return 1;
        }

        var processName = ReadOption(args, "--process") ?? "ZenlessZoneZero";
        var profileName = ReadOption(args, "--profile") ?? "agent-en-1920x1080";

        var agentKey = ReadOption(args, "--agent");
        if (string.IsNullOrWhiteSpace(agentKey))
        {
            Console.Error.WriteLine("error=--agent <key> is required");
            return 2;
        }

        var setKey = ReadOption(args, "--set");
        if (string.IsNullOrWhiteSpace(setKey))
        {
            Console.Error.WriteLine("error=--set <key> is required");
            return 2;
        }

        var slotOpt = ReadOption(args, "--slot");
        if (!int.TryParse(slotOpt, out var slotNumber) || slotNumber < 1 || slotNumber > 6)
        {
            Console.Error.WriteLine("error=--slot <1-6> is required");
            return 2;
        }

        var rarity = ReadOption(args, "--rarity") ?? "S";
        var levelOpt = ReadOption(args, "--level");
        if (!int.TryParse(levelOpt, out var level))
        {
            Console.Error.WriteLine("error=--level <n> is required");
            return 2;
        }

        var mainStatKey = ReadOption(args, "--mainstat");
        if (string.IsNullOrWhiteSpace(mainStatKey))
        {
            Console.Error.WriteLine("error=--mainstat <key> is required");
            return 2;
        }

        using var recognizer = new PaddleOcrRecognizer(AppPaths.ModelFile, AppPaths.CharacterDictFile, intraOpThreads: 2);
        var catalogs = GameCatalogs.LoadDefault();
        var profiles = ScanProfileFile.Load();
        var profile = profiles.ResolveRequired(profileName);

        using var window = GameWindow.Find(processName);
        window.ConfigureCaptureMode(CaptureMode.Gdi, null);
        window.BringToFront();

        var useFilter = HasFlag(args, "--filter");
        DriveDiscFilterController? filter = null;
        if (useFilter)
        {
            var warehouseProfile = profiles.Find("warehouse-en-1920x1080") ?? profile;
            var device = new GameFilterDevice(window, profile, recognizer);
            filter = new DriveDiscFilterController(device, warehouseProfile, profile, catalogs, message => Console.WriteLine($"log={message}"));
        }

        var scanner = new EquipmentScanner(window, profile, catalogs, recognizer, message => Console.WriteLine($"log={message}"), filter)
        {
            UseInGameFilters = useFilter,
        };
        var target = new DiscDto
        {
            SetKey = setKey,
            SlotKey = slotNumber.ToString(),
            Rarity = rarity,
            Level = level,
            MainStatKey = mainStatKey,
            Substats = new List<DiscSubstatDto>()
        };

        var report = Task.Run(() => scanner.ScanForDiscAsync(agentKey, target, slotNumber, CancellationToken.None))
            .GetAwaiter().GetResult();

        Console.WriteLine($"ok={(report.Found ? "true" : "false")}");
        Console.WriteLine($"result={report.Result}");
        Console.WriteLine($"agent={agentKey}");
        Console.WriteLine($"slot={slotNumber}");
        Console.WriteLine($"target={target.SetKey}[{target.SlotKey}] {target.Rarity} Lv.{target.Level} {target.MainStatKey}");
        if (report.Disc is { } disc)
        {
            Console.WriteLine($"found={disc.SetKey}[{disc.SlotKey}] {disc.Rarity} Lv.{disc.Level} {disc.MainStatKey}");
        }
        if (report.Message is { } msg)
        {
            Console.WriteLine($"message={msg}");
        }

        return report.Found ? 0 : 1;
    }

    private static int RunEquipExecute(string[] args)
    {
        var status = OcrModelPreflight.Check(loadSession: false);
        if (!status.Ok)
        {
            Console.Error.WriteLine("ok=false");
            Console.Error.WriteLine($"error={status.Summary}: {status.Detail}");
            return 1;
        }

        var processName = ReadOption(args, "--process") ?? "ZenlessZoneZero";
        var unequip = HasFlag(args, "--unequip");
        var agentOpt = (ReadOption(args, "--agent") ?? string.Empty).Trim();
        var targetOpt = (ReadOption(args, "--target") ?? string.Empty).Trim();
        if (!unequip && targetOpt.Length == 0)
        {
            Console.Error.WriteLine("error=--target <agentKey> is required (or use --unequip)");
            return 2;
        }

        if (unequip && agentOpt.Length == 0)
        {
            Console.Error.WriteLine("error=--agent <ownerKey> is required with --unequip");
            return 2;
        }

        var setKey = ReadOption(args, "--set");
        if (string.IsNullOrWhiteSpace(setKey))
        {
            Console.Error.WriteLine("error=--set <key> is required");
            return 2;
        }

        var slotOpt = ReadOption(args, "--slot");
        if (!int.TryParse(slotOpt, out var slotNumber) || slotNumber < 1 || slotNumber > 6)
        {
            Console.Error.WriteLine("error=--slot <1-6> is required");
            return 2;
        }

        var rarity = ReadOption(args, "--rarity") ?? "S";
        if (!int.TryParse(ReadOption(args, "--level"), out var level))
        {
            Console.Error.WriteLine("error=--level <n> is required");
            return 2;
        }

        var mainStatKey = ReadOption(args, "--mainstat");
        if (string.IsNullOrWhiteSpace(mainStatKey))
        {
            Console.Error.WriteLine("error=--mainstat <key> is required");
            return 2;
        }

        var target = new DiscDto
        {
            Id = "cli-equip",
            SetKey = setKey,
            SlotKey = slotNumber.ToString(),
            Rarity = rarity,
            Level = level,
            MainStatKey = mainStatKey,
            Substats = ParseSubstats(ReadOption(args, "--substats")),
            Location = unequip ? agentOpt : (agentOpt.Length > 0 ? agentOpt : null),
        };
        var dryRun = HasFlag(args, "--dry-run");
        var useFilter = HasFlag(args, "--filter") && !dryRun;
        var instruction = new JobInstruction("cli-equip", JobAction.Equip, target, unequip ? string.Empty : targetOpt);
        using var source = new GameEquipmentActionSource(new ScanOptions { ProcessName = processName }, GameCatalogs.LoadDefault(), message => Console.WriteLine($"log={message}"));
        using var executor = new EquipmentActionExecutor(source)
        {
            UseInGameFilters = useFilter,
            Log = message => Console.WriteLine($"log={message}"),
        };
        var result = Task.Run(() => executor.ExecuteAsync(
                instruction,
                new InstructionExecutionContext("cli-equip", 0, 1, dryRun),
                CancellationToken.None))
            .GetAwaiter().GetResult();

        var ok = result.Outcome is InstructionOutcome.Success or InstructionOutcome.AlreadyCorrect;
        Console.WriteLine($"ok={(ok ? "true" : "false")}");
        Console.WriteLine($"outcome={result.Outcome}");
        if (result.Message is { } message)
        {
            Console.WriteLine($"message={message}");
        }

        return ok ? 0 : 1;
    }

    private static int RunTune(string[] args)
    {
        var log = new Action<string>(message => Console.WriteLine($"log={message}"));
        var setKey = (ReadOption(args, "--set") ?? string.Empty).Trim();
        if (setKey.Length == 0)
        {
            Console.Error.WriteLine("error=--set <key> is required");
            return 2;
        }

        var slotText = (ReadOption(args, "--slot") ?? string.Empty).Trim();
        if (slotText.Length == 0 || string.Equals(slotText, "random", StringComparison.OrdinalIgnoreCase))
        {
            slotText = string.Empty;
        }
        else if (!int.TryParse(slotText, out var slot) || slot < 1 || slot > 6)
        {
            Console.Error.WriteLine("error=--slot must be 1-6 or random");
            return 2;
        }

        var count = 1;
        var countText = ReadOption(args, "--count");
        if (countText is not null && (!int.TryParse(countText, out count) || count is not (1 or 10)))
        {
            Console.Error.WriteLine("error=--count must be 1 or 10");
            return 2;
        }

        var after = (ReadOption(args, "--after") ?? "return").Trim().ToLowerInvariant();
        var mainStat = (ReadOption(args, "--mainstat") ?? string.Empty).Trim();
        var substats = SplitList(ReadOption(args, "--substats"));
        var catalogs = GameCatalogs.LoadDefault();
        var request = new TuneRequest
        {
            Tune =
            [
                new TuneInstruction
                {
                    Id = "cli-tune",
                    SetKey = setKey,
                    SlotKey = slotText,
                    MainStatKey = mainStat,
                    Substats = substats,
                    Count = count,
                    After = after,
                },
            ],
        };
        var errors = JobValidation.ValidateTune(request, catalogs);
        if (errors.Count > 0)
        {
            Console.Error.WriteLine($"error={string.Join("; ", errors)}");
            return 2;
        }

        var disc = new DiscDto
        {
            Id = "cli-tune",
            SetKey = setKey,
            SlotKey = slotText,
            MainStatKey = mainStat,
            Substats = substats.Select(key => new DiscSubstatDto { Key = key }).ToList(),
            Location = string.Empty,
        };
        var dryRun = HasFlag(args, "--dry-run");
        var instruction = new JobInstruction("cli-tune", JobAction.Tune, disc, string.Empty, count, after);
        using var source = new GameTuneActionSource(
            new ScanOptions { ProcessName = ReadOption(args, "--process") ?? "ZenlessZoneZero" },
            catalogs,
            log);
        using var executor = new DriveDiscTuneExecutor(source) { Log = log };
        var result = Task.Run(() => executor.ExecuteAsync(
                instruction,
                new InstructionExecutionContext("cli-tune", 0, 1, dryRun),
                CancellationToken.None))
            .GetAwaiter().GetResult();

        var ok = result.Outcome is InstructionOutcome.Success or InstructionOutcome.AlreadyCorrect;
        Console.WriteLine($"ok={(ok ? "true" : "false")}");
        Console.WriteLine($"outcome={result.Outcome}");
        if (result.Message is { } message)
        {
            Console.WriteLine($"message={message}");
        }

        return ok ? 0 : 1;
    }

    private static int RunUpgrade(string[] args)
    {
        var log = new Action<string>(message => Console.WriteLine($"log={message}"));
        var agentKey = (ReadOption(args, "--agent") ?? string.Empty).Trim();
        if (agentKey.Length == 0)
        {
            Console.Error.WriteLine("error=--agent <key> is required");
            return 2;
        }

        var setKey = (ReadOption(args, "--set") ?? string.Empty).Trim();
        if (setKey.Length == 0)
        {
            Console.Error.WriteLine("error=--set <key> is required");
            return 2;
        }

        if (!int.TryParse(ReadOption(args, "--slot"), out var slotNumber) || slotNumber < 1 || slotNumber > 6)
        {
            Console.Error.WriteLine("error=--slot <1-6> is required");
            return 2;
        }

        var rarity = (ReadOption(args, "--rarity") ?? "S").Trim();
        if (!int.TryParse(ReadOption(args, "--level"), out var level))
        {
            Console.Error.WriteLine("error=--level <n> is required");
            return 2;
        }

        var mainStatKey = (ReadOption(args, "--mainstat") ?? string.Empty).Trim();
        if (mainStatKey.Length == 0)
        {
            Console.Error.WriteLine("error=--mainstat <key> is required");
            return 2;
        }

        var targetLevel = 0;
        var targetText = ReadOption(args, "--targetlevel");
        if (targetText is not null && (!int.TryParse(targetText, out targetLevel) || targetLevel <= 0))
        {
            Console.Error.WriteLine("error=--targetlevel must be 3, 6, 9, 12 or 15");
            return 2;
        }

        var disc = new DiscDto
        {
            Id = "cli-upgrade",
            SetKey = setKey,
            SlotKey = slotNumber.ToString(),
            Rarity = rarity,
            Level = level,
            MainStatKey = mainStatKey,
            Substats = ParseSubstats(ReadOption(args, "--substats")),
            Location = agentKey,
        };
        var catalogs = GameCatalogs.LoadDefault();
        var request = new UpgradeRequest
        {
            Upgrade = new()
            {
                new UpgradeInstruction
                {
                    Disc = disc,
                    Location = agentKey,
                    TargetLevel = targetLevel == 0 ? null : targetLevel,
                },
            },
        };
        var errors = JobValidation.ValidateUpgrade(request, catalogs);
        if (errors.Count > 0)
        {
            Console.Error.WriteLine($"error={string.Join("; ", errors)}");
            return 2;
        }

        var dryRun = HasFlag(args, "--dry-run");
        var useFilter = HasFlag(args, "--filter") && !dryRun;
        var instruction = new JobInstruction(
            "cli-upgrade",
            JobAction.Upgrade,
            disc,
            agentKey,
            UpgradeTargetLevel: targetLevel);
        using var source = new GameEquipmentActionSource(
            new ScanOptions { ProcessName = ReadOption(args, "--process") ?? "ZenlessZoneZero" },
            catalogs,
            log);
        using var executor = new DiscUpgradeExecutor(source)
        {
            UseInGameFilters = useFilter,
            Log = log,
        };
        var result = Task.Run(() => executor.ExecuteAsync(
                instruction,
                new InstructionExecutionContext("cli-upgrade", 0, 1, dryRun),
                CancellationToken.None))
            .GetAwaiter().GetResult();

        var ok = result.Outcome is InstructionOutcome.Success or InstructionOutcome.AlreadyCorrect;
        Console.WriteLine($"ok={(ok ? "true" : "false")}");
        Console.WriteLine($"outcome={result.Outcome}");
        if (result.Message is { } message)
        {
            Console.WriteLine($"message={message}");
        }

        return ok ? 0 : 1;
    }

    private static List<DiscSubstatDto> ParseSubstats(string? text)
    {
        var list = new List<DiscSubstatDto>();
        if (string.IsNullOrWhiteSpace(text))
        {
            return list;
        }

        foreach (var part in text.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var pieces = part.Split(':', StringSplitOptions.TrimEntries);
            var key = pieces[0];
            if (key.Length == 0)
            {
                continue;
            }

            int? upgrades = pieces.Length > 1 && int.TryParse(pieces[1], out var parsed) ? parsed : null;
            list.Add(new DiscSubstatDto { Key = key, Upgrades = upgrades });
        }

        return list;
    }

    private static int RunDismantleDiscarded(string[] args)
    {
        var log = new Action<string>(message => Console.WriteLine($"log={message}"));
        var processName = ReadOption(args, "--process") ?? "ZenlessZoneZero";
        var dryRun = HasFlag(args, "--dry-run");
        var instruction = new JobInstruction(
            "cli-dismantle-discarded",
            JobAction.DismantleDiscarded,
            new DiscDto { Id = "cli-dismantle-discarded" },
            string.Empty);
        using var source = new GameDismantleActionSource(
            new ScanOptions { ProcessName = processName },
            GameCatalogs.LoadDefault(),
            log);
        using var executor = new DiscDismantleExecutor(source) { Log = log };
        var result = Task.Run(() => executor.ExecuteAsync(
                instruction,
                new InstructionExecutionContext("cli-dismantle-discarded", 0, 1, dryRun),
                CancellationToken.None))
            .GetAwaiter().GetResult();

        var ok = result.Outcome is InstructionOutcome.Success or InstructionOutcome.AlreadyCorrect;
        Console.WriteLine($"ok={(ok ? "true" : "false")}");
        Console.WriteLine($"outcome={result.Outcome}");
        if (result.Message is { } message)
        {
            Console.WriteLine($"message={message}");
        }

        return ok ? 0 : 1;
    }

    private static int RunFilterTest(string[] args)
    {
        var log = new Action<string>(message => Console.WriteLine($"log={message}"));
        var contextText = (ReadOption(args, "--context") ?? "warehouse").Trim().ToLowerInvariant();
        if (contextText is not ("warehouse" or "agent"))
        {
            Console.Error.WriteLine("error=--context must be warehouse or agent");
            return 2;
        }

        var context = contextText == "agent" ? FilterContext.Agent : FilterContext.Warehouse;
        var sets = SplitList(ReadOption(args, "--sets"));
        var partitions = new List<int>();
        foreach (var value in SplitList(ReadOption(args, "--partitions")))
        {
            if (!int.TryParse(value, out var partition) || partition < 0 || partition > 5)
            {
                Console.Error.WriteLine("error=--partitions takes comma-separated numbers 0-5");
                return 2;
            }

            partitions.Add(partition);
        }

        var profiles = ScanProfileFile.Load();
        var warehouseProfile = profiles.ResolveRequired(ReadOption(args, "--profile") ?? ScanOptions.DefaultProfileName);
        var agentProfile = profiles.Find("agent-en-1920x1080") ?? warehouseProfile;
        var catalogs = GameCatalogs.LoadDefault();
        var allSets = HasFlag(args, "--all-sets");
        if (allSets)
        {
            sets = catalogs.DiscSetNames.Keys.OrderBy(key => key, StringComparer.Ordinal).ToList();
        }

        var activeProfile = context == FilterContext.Agent ? agentProfile : warehouseProfile;
        if (context == FilterContext.Agent)
        {
            partitions.Clear();
        }

        if (HasFlag(args, "--dry-run"))
        {
            var setsPlan = allSets ? sets.ToArray() : DriveDiscFilterPlanner.NormalizeSets(sets, 32);
            Console.WriteLine($"context={context}");
            Console.WriteLine($"plan=filter-test");
            Console.WriteLine($"sets={string.Join(",", setsPlan)}");
            Console.WriteLine($"partitions={string.Join(",", partitions)}");
            Console.WriteLine("result=dry-run");
            Console.WriteLine("ok=true");
            return 0;
        }

        var preflight = OcrModelPreflight.Check(loadSession: false);
        if (!preflight.Ok)
        {
            Console.Error.WriteLine($"error=OCR model not ready: {preflight.Summary} {preflight.Detail}".Trim());
            return 1;
        }

        using var recognizer = new PaddleOcrRecognizer(AppPaths.ModelFile, AppPaths.CharacterDictFile, intraOpThreads: 2);
        using var window = GameWindow.Find(ReadOption(args, "--process") ?? "ZenlessZoneZero");
        window.ConfigureCaptureMode(ResolveBackend(args), log);
        if (!HasFlag(args, "--no-front"))
        {
            window.BringToFront();
        }

        var device = new GameFilterDevice(window, activeProfile, recognizer);
        var controller = new DriveDiscFilterController(device, warehouseProfile, agentProfile, catalogs, log)
        {
            SkipSelectedRowVerification = allSets,
        };
        var apply = Task.Run(async () =>
        {
            FilterApplyResult result;
            if (sets.Count == 0 && partitions.Count == 0)
            {
                var cleared = await controller.ResetAsync(context, CancellationToken.None).ConfigureAwait(false);
                result = cleared
                    ? new FilterApplyResult(true, false, "reset verified")
                    : FilterApplyResult.Failed("reset could not be verified", false);
            }
            else
            {
                result = await controller.ApplyAsync(context, sets, partitions, CancellationToken.None).ConfigureAwait(false);
                // Always try to leave the game unfiltered after the test.
                await controller.ResetAsync(context, CancellationToken.None).ConfigureAwait(false);
            }

            return result;
        }).GetAwaiter().GetResult();

        Console.WriteLine($"context={context}");
        Console.WriteLine($"applied={apply.Applied.ToString().ToLowerInvariant()}");
        Console.WriteLine($"emptyFilterVerified={apply.EmptyFilterVerified.ToString().ToLowerInvariant()}");
        Console.WriteLine($"sets={string.Join(",", sets)}");
        Console.WriteLine($"partitions={string.Join(",", partitions)}");
        Console.WriteLine($"message={apply.Message}");
        Console.WriteLine($"ok={apply.Applied.ToString().ToLowerInvariant()}");
        return apply.Applied ? 0 : 1;
    }

    private static List<string> SplitList(string? value)
    {
        return string.IsNullOrWhiteSpace(value)
            ? new List<string>()
            : value.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(item => item.Length > 0)
                .ToList();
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
        var filterSets = SplitList(ReadOption(args, "--filter-set"));
        var filterSlots = SplitList(ReadOption(args, "--filter-slot"))
            .Select(value => int.TryParse(value, out var slot) && slot >= 1 && slot <= 6 ? slot - 1 : -1)
            .ToList();
        if (filterSlots.Any(slot => slot < 0))
        {
            Console.Error.WriteLine("error=--filter-slot takes comma-separated slot numbers 1-6");
            return 2;
        }

        WarehouseScanReport report;
        if (filterSets.Count > 0 || filterSlots.Count > 0)
        {
            report = Task.Run(() => source.ScanAsync(
                    CancellationToken.None,
                    filterSets,
                    filterSlots,
                    HasFlag(args, "--dry-run")))
                .GetAwaiter().GetResult();
        }
        else
        {
            report = Task.Run(() => source.ScanAsync(CancellationToken.None)).GetAwaiter().GetResult();
        }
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

        throw new ArgumentException($"Unknown capture backend: {value}. Expected gdi, dxgi or wgc.");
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
