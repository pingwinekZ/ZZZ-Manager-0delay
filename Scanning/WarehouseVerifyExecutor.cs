using System.Globalization;
using System.Text;
using ZZZManager.Core;
using ZZZManager.Ocr;

namespace ZZZManager.Scanning;

/// <summary>Source of a warehouse scan (the live game in production, a fake in tests).</summary>
public interface IWarehouseScanSource
{
    Task<WarehouseScanReport> ScanAsync(CancellationToken cancellationToken, Func<ScannedDisc, bool>? shouldStop = null);
}

/// <summary>Optional scan variant that walks a filtered list (used by --scan-verify --filter-*).</summary>
public interface IFilteredWarehouseScanSource : IWarehouseScanSource
{
    Task<WarehouseScanReport> ScanAsync(
        CancellationToken cancellationToken,
        IReadOnlyCollection<string> sets,
        IReadOnlyCollection<int> partitions,
        bool dryRun,
        Action<string>? log = null);
}

/// <summary>
/// Runs <see cref="WarehouseScanner"/> against the live game: finds the window, configures the
/// capture backend, brings the game to the front, loads PP-OCRv5 and scans. Opens Drive Disc
/// storage with B from the in-game screen (or leaves open menus with ESC first) when needed.
/// Presses no action keys; only navigation input, tile clicks and list scrolling are sent.
/// </summary>
public sealed class GameWarehouseScanSource : IFilteredWarehouseScanSource
{
    private readonly ScanOptions _options;
    private readonly GameCatalogs _catalogs;
    private readonly Action<string>? _log;

    public GameWarehouseScanSource(ScanOptions options, GameCatalogs catalogs, Action<string>? log = null)
    {
        _options = options;
        _catalogs = catalogs;
        _log = log;
    }

    public Task<WarehouseScanReport> ScanAsync(CancellationToken cancellationToken, Func<ScannedDisc, bool>? shouldStop = null)
    {
        return ScanCoreAsync(cancellationToken, shouldStop, Array.Empty<string>(), Array.Empty<int>(), false);
    }

    public Task<WarehouseScanReport> ScanAsync(
        CancellationToken cancellationToken,
        IReadOnlyCollection<string> sets,
        IReadOnlyCollection<int> partitions,
        bool dryRun,
        Action<string>? log = null)
    {
        var filteredSets = sets?.ToArray() ?? Array.Empty<string>();
        var filteredPartitions = partitions?.ToArray() ?? Array.Empty<int>();
        if (dryRun || (filteredSets.Length == 0 && filteredPartitions.Length == 0))
        {
            return ScanCoreAsync(cancellationToken, null, Array.Empty<string>(), Array.Empty<int>(), false);
        }

        return ScanFilteredCoreAsync(cancellationToken, filteredSets, filteredPartitions);
    }

    private async Task<WarehouseScanReport> ScanCoreAsync(
        CancellationToken cancellationToken,
        Func<ScannedDisc, bool>? shouldStop,
        string[] filterSets,
        int[] filterPartitions,
        bool useFilter)
    {
        var profiles = ScanProfileFile.Load();
        var profile = profiles.ResolveRequired(_options.ProfileName);
        var preflight = OcrModelPreflight.Check(loadSession: false);
        if (!preflight.Ok)
        {
            return WarehouseScanReport.Failed(WarehouseScanFailure.UiError, $"OCR model not ready: {preflight.Summary} {preflight.Detail}".Trim());
        }

        GameWindow? window = null;
        PaddleOcrRecognizer? recognizer = null;
        try
        {
            window = GameWindow.Find(_options.ProcessName);
            window.ConfigureCaptureMode(_options.CaptureMode, _log);
            if (_options.BringToFront)
            {
                window.BringToFront();
                await Task.Delay(200, cancellationToken).ConfigureAwait(false);
            }

            recognizer = new PaddleOcrRecognizer(AppPaths.ModelFile, AppPaths.CharacterDictFile, intraOpThreads: 2);
            var agentProfile = profiles.Find("agent-en-1920x1080") ?? profile;
            var navigator = new GameScreenNavigator(window, agentProfile, profile, _catalogs, recognizer, _log);
            var navError = await navigator.EnsureStorageOpenAsync(cancellationToken).ConfigureAwait(false);
            if (navError is not null)
            {
                return WarehouseScanReport.Failed(WarehouseScanFailure.UiError, navError);
            }

            var scanner = new WarehouseScanner(window, profile, _catalogs, recognizer, _log);
            return await scanner.ScanAsync(cancellationToken, shouldStop, useFilter).ConfigureAwait(false);
        }
        finally
        {
            recognizer?.Dispose();
            window?.Dispose();
        }
    }

    private async Task<WarehouseScanReport> ScanFilteredCoreAsync(
        CancellationToken cancellationToken,
        string[] sets,
        int[] partitions)
    {
        var profiles = ScanProfileFile.Load();
        var profile = profiles.ResolveRequired(_options.ProfileName);
        var agentProfile = profiles.Find("agent-en-1920x1080") ?? profile;
        var preflight = OcrModelPreflight.Check(loadSession: false);
        if (!preflight.Ok)
        {
            return WarehouseScanReport.Failed(WarehouseScanFailure.UiError, $"OCR model not ready: {preflight.Summary} {preflight.Detail}".Trim());
        }

        GameWindow? window = null;
        PaddleOcrRecognizer? recognizer = null;
        var filterApplied = false;
        try
        {
            window = GameWindow.Find(_options.ProcessName);
            window.ConfigureCaptureMode(_options.CaptureMode, _log);
            if (_options.BringToFront)
            {
                window.BringToFront();
                await Task.Delay(200, cancellationToken).ConfigureAwait(false);
            }

            recognizer = new PaddleOcrRecognizer(AppPaths.ModelFile, AppPaths.CharacterDictFile, intraOpThreads: 2);
            var navigator = new GameScreenNavigator(window, agentProfile, profile, _catalogs, recognizer, _log);
            var navError = await navigator.EnsureStorageOpenAsync(cancellationToken).ConfigureAwait(false);
            if (navError is not null)
            {
                return WarehouseScanReport.Failed(WarehouseScanFailure.UiError, navError);
            }

            var scanner = new WarehouseScanner(window, profile, _catalogs, recognizer, _log);
            var device = new GameFilterDevice(window, profile, recognizer);
            var controller = new DriveDiscFilterController(device, profile, agentProfile, _catalogs, _log);
            var applied = await controller.ApplyAsync(FilterContext.Warehouse, sets, partitions, cancellationToken)
                .ConfigureAwait(false);
            if (!applied.Applied && !applied.EmptyFilterVerified)
            {
                return WarehouseScanReport.Failed(
                    WarehouseScanFailure.UiError,
                    $"Filter could not be applied and the empty filter state could not be verified: {applied.Message}");
            }

            filterApplied = applied.Applied;
            if (!applied.Applied)
            {
                _log?.Invoke($"Filter apply failed ({applied.Message}); scanning unfiltered after verified reset.");
            }

            return await scanner.ScanAsync(cancellationToken, null, applied.Applied).ConfigureAwait(false);
        }
        finally
        {
            if (filterApplied && window is not null && recognizer is not null)
            {
                try
                {
                    var device = new GameFilterDevice(window, profile, recognizer);
                    var controller = new DriveDiscFilterController(device, profile, agentProfile, _catalogs, _log);
                    await controller.ResetAsync(FilterContext.Warehouse, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _log?.Invoke($"Filter cleanup after scan failed: {ex.Message}");
                }
            }

            recognizer?.Dispose();
            window?.Dispose();
        }
    }
}

/// <summary>
/// Verify-only executor. For a /lock or /dismantle job it scans the warehouse once per job and
/// reports what the fingerprint match found without sending action keys:
/// <list type="bullet">
/// <item>matched and already in the requested state → <c>already_correct</c>;</item>
/// <item>matched but the state differs → <c>ui_error</c> with a "would press T/R" note;</item>
/// <item>no match → <c>not_found</c>, or <c>ocr_error</c> when some panels could not be read;</item>
/// <item>scan failed → <c>ui_error</c> / <c>ocr_error</c> / <c>aborted</c>;</item>
/// <item>/equip → <c>ui_error</c> (equip recognition arrives in M4–M5).</item>
/// </list>
/// The live /lock and /dismantle path uses <see cref="WarehouseActionExecutor"/>, which presses T/R
/// and re-reads the panel to verify; this class is kept for the verify-only path and tests.
/// </summary>
public sealed class WarehouseVerifyExecutor : IInstructionExecutor, IDisposable
{
    private readonly GameCatalogs _catalogs;
    private readonly IWarehouseScanSource _source;
    private readonly object _gate = new();
    private string? _scanJobId;
    private Task<WarehouseScanReport>? _scanTask;

    public WarehouseVerifyExecutor(GameCatalogs catalogs, IWarehouseScanSource source)
    {
        _catalogs = catalogs;
        _source = source;
    }

    public async Task<InstructionExecutionResult> ExecuteAsync(
        JobInstruction instruction,
        InstructionExecutionContext context,
        CancellationToken cancellationToken)
    {
        if (instruction.Action == JobAction.Equip)
        {
            return InstructionExecutionResult.UiError(
                "Equip verification and execution arrive in M4-M5; M2 only scans the warehouse (no input sent).");
        }

        var report = await GetScanAsync(context.JobId, cancellationToken).ConfigureAwait(false);
        return WarehouseVerifier.Evaluate(report, instruction, context.DryRun);
    }

    private Task<WarehouseScanReport> GetScanAsync(string jobId, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (string.Equals(_scanJobId, jobId, StringComparison.Ordinal) && _scanTask is not null)
            {
                return _scanTask;
            }

            _scanJobId = jobId;
            _scanTask = _source.ScanAsync(cancellationToken);
            return _scanTask;
        }
    }

    public void Dispose()
    {
        // No unmanaged state; scans own their window and recognizer.
    }
}

/// <summary>Pure verification of a job instruction against a warehouse scan report.</summary>
public static class WarehouseVerifier
{
    public static InstructionExecutionResult Evaluate(
        WarehouseScanReport report,
        JobInstruction instruction,
        bool dryRun = false)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(instruction);

        if (report.Failure != WarehouseScanFailure.None)
        {
            var message = report.FailureMessage ?? "Warehouse scan failed.";
            return report.Failure switch
            {
                WarehouseScanFailure.Cancelled => InstructionExecutionResult.Aborted(message),
                WarehouseScanFailure.OcrError => InstructionExecutionResult.OcrError(message),
                _ => InstructionExecutionResult.UiError(message),
            };
        }

        var intent = IntentFor(instruction.Action);
        var match = FindCandidate(report, instruction.Disc, intent, instruction.TargetLocation);
        if (match is null)
        {
            if (report.FailedCount > 0)
            {
                return InstructionExecutionResult.OcrError(
                    $"No matching readable disc found; {report.ReadableCount} disc(s) read, {report.FailedCount} could not be read.");
            }

            return InstructionExecutionResult.NotFound(
                $"No matching disc found in Drive Disc storage ({report.ReadableCount} disc(s) scanned).");
        }

        var observed = match.Observation!;
        var label = Describe(match, observed);
        if (intent == DiscActionIntent.Dismantle && observed.Locked)
        {
            // The site unlocks first in a preceding /lock job; never press R on a locked disc.
            return InstructionExecutionResult.UiError(
                $"{label} matched at #{match.Index + 1} but is locked in game; refusing to mark it as discarded (unlock it first).");
        }

        if (!DiscMatcher.NeedsAction(observed, intent, instruction.TargetLocation))
        {
            return InstructionExecutionResult.AlreadyCorrect($"{label} at #{match.Index + 1}: {AlreadyStateText(intent, observed)}.");
        }

        var key = intent is DiscActionIntent.Lock or DiscActionIntent.Unlock ? "T" : "R";
        var action = intent switch
        {
            DiscActionIntent.Lock => "lock",
            DiscActionIntent.Unlock => "unlock",
            DiscActionIntent.Dismantle => "mark as discarded",
            DiscActionIntent.Unmark => "clear the discard mark",
            _ => intent.ToString().ToLowerInvariant(),
        };
        var prefix = dryRun ? "Dry run (verify-only): " : "Verify-only (M2): ";
        return InstructionExecutionResult.UiError(
            $"{prefix}{label} matched at #{match.Index + 1} (locked={observed.Locked}, discarded={observed.Discarded}) — would press {key} to {action}; no key was sent.");
    }

    public static ScannedDisc? FindCandidate(
        WarehouseScanReport report,
        DiscDto expected,
        DiscActionIntent intent,
        string? targetLocation = null)
    {
        ScannedDisc? firstMatch = null;
        foreach (var entry in report.Discs)
        {
            if (entry.Observation is null || !DiscMatcher.Matches(expected, entry.Observation))
            {
                continue;
            }

            firstMatch ??= entry;
            if (DiscMatcher.NeedsAction(entry.Observation, intent, targetLocation))
            {
                return entry;
            }
        }

        return firstMatch;
    }

    public static DiscActionIntent IntentFor(JobAction action)
    {
        return action switch
        {
            JobAction.Lock => DiscActionIntent.Lock,
            JobAction.Unlock => DiscActionIntent.Unlock,
            JobAction.Dismantle => DiscActionIntent.Dismantle,
            JobAction.Unmark => DiscActionIntent.Unmark,
            JobAction.Equip => DiscActionIntent.Equip,
            _ => DiscActionIntent.Lock,
        };
    }

    public static string Describe(ScannedDisc entry, ObservedDisc observed)
    {
        return $"{observed.SetKey} [{observed.SlotKey}] {observed.Rarity} Lv.{observed.Level} {observed.MainStatKey}";
    }

    public static string AlreadyStateText(DiscActionIntent intent, ObservedDisc observed)
    {
        return intent switch
        {
            DiscActionIntent.Lock => "already locked",
            DiscActionIntent.Unlock => "already unlocked",
            DiscActionIntent.Dismantle => observed.Discarded ? "already marked as discarded" : "already in the requested discarded state",
            DiscActionIntent.Unmark => "discard mark already cleared",
            DiscActionIntent.Equip => $"already equipped on {observed.Location}",
            DiscActionIntent.Unequip => "already unequipped",
            _ => "already in the requested state",
        };
    }

    /// <summary>Human-readable report of a scan for the app UI / CLI.</summary>
    public static string FormatReport(WarehouseScanReport report, ZodInventoryContext? feed = null)
    {
        var builder = new StringBuilder();
        builder.AppendLine($"Warehouse verify-only scan: {(report.Complete ? "COMPLETE" : "STOPPED")}" +
            (report.InventoryCount is { } count ? $" — inventory {count}/{report.InventoryCapacity}" : string.Empty) +
            $"; {report.Discs.Count} tile(s) read, {report.ReadableCount} readable, {report.FailedCount} unreadable.");
        if (!string.IsNullOrEmpty(report.FailureMessage))
        {
            builder.AppendLine($"  failure: {report.FailureMessage}");
        }

        if (feed is not null)
        {
            builder.AppendLine($"  ZOD live feed context: {feed.Discs.Count} disc(s)" +
                (feed.UpdatedAt is { } at ? $" (updated {at:HH:mm:ss})" : " (no snapshot yet)") + ".");
        }

        foreach (var entry in report.Discs)
        {
            if (entry.Observation is { } observed)
            {
                var substats = string.Join(", ", observed.Substats.Select(s => $"{s.Key}+{s.Upgrades}"));
                builder.AppendLine(string.Format(
                    CultureInfo.InvariantCulture,
                    "  #{0,-4} r{1}c{2} {3} [{4}] {5} Lv.{6} {7} | {8} | locked={9} discarded={10} | {11}",
                    entry.Index + 1,
                    entry.Row + 1,
                    entry.Column + 1,
                    observed.SetKey,
                    observed.SlotKey,
                    observed.Rarity,
                    observed.Level,
                    observed.MainStatKey,
                    substats,
                    observed.Locked,
                    observed.Discarded,
                    entry.RawTitle));
            }
            else
            {
                builder.AppendLine($"  #{entry.Index + 1,-4} r{entry.Row + 1}c{entry.Column + 1} UNREADABLE: {string.Join("; ", entry.Problems)}");
            }
        }

        return builder.ToString();
    }
}
