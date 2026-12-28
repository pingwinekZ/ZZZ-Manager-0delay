using System.Diagnostics;
using ZZZManager.Core;

namespace ZZZManager.Scanning;

public enum UpgradeStepOutcome
{
    Ok,
    UiError,
    OcrError,
}

/// <summary>Result of one Enhance (disc upgrade) UI step.</summary>
public sealed record UpgradeStepResult(UpgradeStepOutcome Outcome, string? Message = null)
{
    public bool Ok => Outcome == UpgradeStepOutcome.Ok;

    public static UpgradeStepResult Success(string? message = null) => new(UpgradeStepOutcome.Ok, message);
    public static UpgradeStepResult UiError(string message) => new(UpgradeStepOutcome.UiError, message);
    public static UpgradeStepResult OcrError(string message) => new(UpgradeStepOutcome.OcrError, message);
}

/// <summary>One EXP material counter in the Enhance menu (selected/owned, e.g. "243/343").</summary>
public sealed record UpgradeMaterialCounter(string Text, long? Selected, long? Owned);

/// <summary>OCR snapshot of the Enhance menu for one disc.</summary>
public sealed record UpgradeMenuSnapshot(
    string TitleText,
    string? SetKey,
    int? SlotNumber,
    int? CurrentLevel,
    int? PreviewLevel,
    string XpText,
    string StatusText,
    string AddButtonText,
    string UpgradeButtonText,
    bool AtLimit,
    IReadOnlyList<UpgradeMaterialCounter>? Materials = null,
    string CreditsText = "",
    long? CreditsOwned = null,
    long? CreditsRequired = null);

/// <summary>
/// UI operations needed by <see cref="DiscUpgradeExecutor"/> (fake-able for tests). Each method
/// verifies the result on screen and fails closed without further input when the state differs.
/// </summary>
public interface IUpgradeActionSource
{
    /// <summary>
    /// Opens the target agent's slot list for <paramref name="slotNumber"/>, selects the disc that
    /// matches <paramref name="target"/> (equipped or not) and leaves the slot list open. Reuses
    /// the equip flow navigation.
    /// </summary>
    Task<EquipTargetResult> FindTargetDiscAsync(
        string agentKey,
        int slotNumber,
        DiscDto target,
        bool applyFilter,
        CancellationToken cancellationToken);

    Task<EquipActionButton> ReadActionButtonAsync(CancellationToken cancellationToken);

    Task<bool> ClearFilterAsync(CancellationToken cancellationToken);

    /// <summary>Verifies the Enhance button label, clicks it and waits until the upgrade menu is shown.</summary>
    Task<UpgradeStepResult> OpenEnhanceMenuAsync(CancellationToken cancellationToken);

    /// <summary>Reads the Enhance menu; returns null when the menu is not on screen.</summary>
    Task<UpgradeMenuSnapshot?> ReadUpgradeMenuAsync(CancellationToken cancellationToken);

    /// <summary>Verifies the "Add until next stage" label and clicks it.</summary>
    Task<UpgradeStepResult> PressAddUntilNextStageAsync(CancellationToken cancellationToken);

    /// <summary>Verifies the "Upgrade" label and clicks it.</summary>
    Task<UpgradeStepResult> PressUpgradeAsync(CancellationToken cancellationToken);

    /// <summary>Clicks the menu close (X) button and waits until the menu is gone.</summary>
    Task<UpgradeStepResult> CloseUpgradeMenuAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Disc upgrade (Enhance) executor for <c>POST /upgrade</c>. Opens the target agent's equipment
/// screen, selects the matching disc of the slot (equipped or not) and clicks Enhance. In the upgrade menu it
/// verifies the disc title (set + slot), then repeatedly presses "Add until next stage" and
/// "Upgrade" until the disc reaches the target level (every stage is 3 levels: 3, 6, 9, 12, 15).
/// A disc at its level cap is reported as <c>already_correct</c>. Fail closed: every step is
/// verified on screen before the next input. Dry run sends no game input beyond navigation.
/// </summary>
public sealed class DiscUpgradeExecutor : IInstructionExecutor, IDisposable
{
    private const int MaxTargetFindAttempts = 3;

    private readonly IUpgradeActionSource _source;
    private readonly Func<int, CancellationToken, Task>? _delay;

    public DiscUpgradeExecutor(IUpgradeActionSource source, Func<int, CancellationToken, Task>? delay = null)
    {
        _source = source;
        _delay = delay;
    }

    /// <summary>Use the in-game set filter while scanning the agent slot list (settings default: on).</summary>
    public bool UseInGameFilters { get; set; } = true;

    /// <summary>
    /// Supplies the latest material balances from the packet-capture live export. The Enhance menu
    /// OCR only provides the selected/required amounts for this upgrade; owned balances (EXP
    /// materials and Credits) come from the live export, never from the on-screen counters.
    /// Returns null when no live balance is available.
    /// </summary>
    public Func<ZodMaterials?>? LiveMaterialsProvider { get; set; }

    public Action<string>? Log { get; set; }

    public int InitialReadTimeoutMs { get; set; } = 2500;

    public int MenuTimeoutMs { get; set; } = 5000;

    public int AddChangeTimeoutMs { get; set; } = 3000;

    public int UpgradeResultTimeoutMs { get; set; } = 15000;

    /// <summary>How long a missing menu read is treated as a transition (animation) before the menu is assumed closed.</summary>
    public int MenuClosedConfirmMs { get; set; } = 2000;

    public int PollIntervalMs { get; set; } = 25;

    /// <summary>Pause between the two agreeing reads of a settled menu (covers count-up animations).</summary>
    public int StableConfirmDelayMs { get; set; } = 80;

    /// <summary>Maximum "Add until next stage" presses per upgrade round (guards against a stuck button).</summary>
    public int MaxAddPressesPerRound { get; set; } = 10;

    /// <summary>Maximum Upgrade rounds (stages) per instruction.</summary>
    public int MaxUpgradeRounds { get; set; } = 8;

    public async Task<InstructionExecutionResult> ExecuteAsync(
        JobInstruction instruction,
        InstructionExecutionContext context,
        CancellationToken cancellationToken)
    {
        if (instruction.Action != JobAction.Upgrade)
        {
            return InstructionExecutionResult.UiError($"Not an upgrade instruction: {instruction.Action}");
        }

        var disc = instruction.Disc;
        if (disc is null)
        {
            return InstructionExecutionResult.UiError("Upgrade instruction has no disc.");
        }

        if (!int.TryParse(disc.SlotKey, out var slotNumber) || slotNumber < 1 || slotNumber > 6)
        {
            return InstructionExecutionResult.UiError($"Upgrade instruction has an invalid slot: '{disc.SlotKey}'");
        }

        var agentKey = string.IsNullOrWhiteSpace(instruction.TargetLocation)
            ? (disc.Location ?? string.Empty).Trim()
            : instruction.TargetLocation.Trim();
        if (agentKey.Length == 0)
        {
            return InstructionExecutionResult.UiError(
                "Upgrade instruction has no agent location; set location to the agent whose Equipment screen is opened.");
        }

        if (!JobValidation.MaxLevelByRarity.TryGetValue(disc.Rarity ?? string.Empty, out var maxLevel))
        {
            return InstructionExecutionResult.UiError($"Upgrade instruction has an unknown rarity: '{disc.Rarity}'");
        }

        var targetLevel = instruction.UpgradeTargetLevel > 0 ? instruction.UpgradeTargetLevel : maxLevel;
        if (targetLevel > maxLevel || targetLevel % 3 != 0)
        {
            return InstructionExecutionResult.UiError(
                $"Upgrade instruction has an invalid target level {targetLevel} for rarity {disc.Rarity} (stage levels 3-{maxLevel}).");
        }

        var setKey = (disc.SetKey ?? string.Empty).Trim();
        if (setKey.Length == 0)
        {
            return InstructionExecutionResult.UiError("Upgrade instruction has no set key.");
        }

        var description = $"{setKey}[{slotNumber}] on {agentKey} to level {targetLevel}";
        var applyFilter = UseInGameFilters && !context.DryRun;
        var menuOpen = false;
        try
        {
            var targetResult = EquipTargetResult.UiError("target search was not attempted");
            for (var attempt = 1; attempt <= MaxTargetFindAttempts; attempt++)
            {
                targetResult = await _source.FindTargetDiscAsync(agentKey, slotNumber, disc, applyFilter, cancellationToken)
                    .ConfigureAwait(false);
                if (targetResult.Outcome == EquipTargetOutcome.Found || attempt >= MaxTargetFindAttempts)
                {
                    break;
                }

                Log?.Invoke($"upgrade: target search attempt {attempt}/{MaxTargetFindAttempts} failed ({targetResult.Outcome}: {targetResult.Message}); retrying");
                await DelayAsync(300, cancellationToken).ConfigureAwait(false);
            }

            switch (targetResult.Outcome)
            {
                case EquipTargetOutcome.Found:
                    break;
                case EquipTargetOutcome.NotFound:
                    return InstructionExecutionResult.NotFound(targetResult.Message ?? "disc not found in the slot list.");
                case EquipTargetOutcome.OcrError:
                    return InstructionExecutionResult.OcrError(targetResult.Message ?? "OCR failed while scanning the slot list.");
                default:
                    return InstructionExecutionResult.UiError(targetResult.Message ?? "could not open the target slot list.");
            }

            Log?.Invoke($"upgrade: target {setKey}[{slotNumber}] found in {agentKey}'s slot list");

            var initial = await WaitForButtonAsync(
                b => b != EquipActionButton.Unknown,
                InitialReadTimeoutMs,
                cancellationToken).ConfigureAwait(false);
            var lastButton = initial.Last;
            if (!initial.Ok)
            {
                return InstructionExecutionResult.OcrError(
                    $"could not read the Equip/Replace/Remove button for slot {slotNumber} of {agentKey} (OCR showed '{lastButton}').");
            }

            // Any disc of the slot can be upgraded, equipped or not: Enhance acts on the selected
            // disc. The action button only confirms that a disc is selected in the slot list.
            Log?.Invoke($"upgrade: selected {setKey}[{slotNumber}] in {agentKey}'s slot list (action button shows {lastButton})");

            if (context.DryRun)
            {
                // Cost check: open the Enhance menu (no materials are added and no Upgrade is
                // clicked), read the disc level and the material balances, then close the menu.
                var dryOpen = await _source.OpenEnhanceMenuAsync(cancellationToken).ConfigureAwait(false);
                if (dryOpen.Ok)
                {
                    menuOpen = true;
                }

                var drySnapshot = menuOpen ? await WaitForMenuAsync(MenuTimeoutMs, cancellationToken).ConfigureAwait(false) : null;
                var dryNote = "Enhance menu could not be read for the cost check";
                if (drySnapshot is not null)
                {
                    var dryVerifyError = VerifyMenuDisc(drySnapshot, setKey);
                    if (dryVerifyError.HasValue)
                    {
                        return dryVerifyError.Value;
                    }

                    dryNote = $"level {drySnapshot.CurrentLevel?.ToString() ?? "?"} (target {targetLevel}); {DescribeBalances(drySnapshot, GetLiveMaterials())}";
                }
                else if (!dryOpen.Ok)
                {
                    dryNote = $"Enhance menu did not open for the cost check ({dryOpen.Message})";
                }

                await CloseMenuQuietlyAsync(cancellationToken).ConfigureAwait(false);
                menuOpen = false;
                Log?.Invoke($"upgrade: dry-run: target verified in slot {slotNumber} of {agentKey} (action button shows {lastButton}); would click Enhance and upgrade to level {targetLevel}; {dryNote}; no button was clicked");
                return InstructionExecutionResult.UiError(
                    $"Dry run (verify-only): target verified in slot {slotNumber} of {agentKey} (action button shows {lastButton}); would click Enhance and upgrade to level {targetLevel}; {dryNote}; no Upgrade was clicked.");
            }

            Log?.Invoke($"upgrade: clicking Enhance to upgrade {description}");
            var openWatch = Stopwatch.StartNew();
            var open = await _source.OpenEnhanceMenuAsync(cancellationToken).ConfigureAwait(false);
            if (!open.Ok)
            {
                return Fail(open);
            }

            menuOpen = true;
            var snapshot = await WaitForMenuAsync(MenuTimeoutMs, cancellationToken).ConfigureAwait(false);
            if (snapshot is null)
            {
                return InstructionExecutionResult.UiError(
                    $"Enhance upgrade menu did not open or could not be read for {setKey}[{slotNumber}].");
            }
            var openElapsedMs = openWatch.ElapsedMilliseconds;

            var verifyError = VerifyMenuDisc(snapshot, setKey);
            if (verifyError.HasValue)
            {
                return verifyError.Value;
            }

            if (snapshot.CurrentLevel is not { } startLevel)
            {
                return InstructionExecutionResult.OcrError(
                    $"could not read the disc level in the Enhance menu (OCR level '{snapshot.TitleText}', XP '{snapshot.XpText}').");
            }

            Log?.Invoke($"upgrade: Enhance menu shows {setKey}[{slotNumber}] at level {startLevel} (preview {snapshot.PreviewLevel?.ToString() ?? "?"}, limit={snapshot.AtLimit}; {openElapsedMs} ms)");

            if (snapshot.AtLimit || startLevel >= maxLevel)
            {
                if (startLevel >= targetLevel)
                {
                    await CloseMenuQuietlyAsync(cancellationToken).ConfigureAwait(false);
                    menuOpen = false;
                    return InstructionExecutionResult.AlreadyCorrect(
                        $"disc {setKey}[{slotNumber}] is already at level {startLevel} (maximum for {disc.Rarity}-rank); nothing was upgraded.");
                }

                return InstructionExecutionResult.UiError(
                    $"Enhance menu reports the upgrade limit at level {startLevel}, but the target level is {targetLevel}.");
            }

            if (startLevel >= targetLevel)
            {
                await CloseMenuQuietlyAsync(cancellationToken).ConfigureAwait(false);
                menuOpen = false;
                return InstructionExecutionResult.AlreadyCorrect(
                    $"disc {setKey}[{slotNumber}] is already at level {startLevel} (target level {targetLevel}); nothing was upgraded.");
            }

            var level = startLevel;
            var usedMaterials = new long?[] { null, null, null };
            long? usedCredits = null;
            for (var round = 1; round <= MaxUpgradeRounds; round++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (level >= targetLevel)
                {
                    break;
                }

                // Press "Add until next stage" repeatedly. Each accepted press raises the preview
                // level (the right bar number) toward the next stage; repeated presses fill several
                // stages so a low-level disc can be prepared in one Upgrade (for example 0 -> 15).
                var addOutcome = await FillMaterialsAsync(snapshot, level, targetLevel, cancellationToken).ConfigureAwait(false);
                if (addOutcome.Snapshot is null)
                {
                    return InstructionExecutionResult.UiError(addOutcome.Error ?? "Enhance menu could not be read while adding materials.");
                }

                snapshot = addOutcome.Snapshot;
                var preview = snapshot.PreviewLevel ?? level;
                if (preview > targetLevel + 1)
                {
                    // Allow at most one level above the target: Add until next stage can
                    // occasionally land one level higher, which is acceptable. Stop before
                    // clicking Upgrade for larger overshoots.
                    return InstructionExecutionResult.UiError(
                        $"Add until next stage filled materials to preview level {preview}, above the target level {targetLevel}; no Upgrade was clicked.");
                }

                if (preview <= level)
                {
                    if (addOutcome.Error is not null)
                    {
                        return InstructionExecutionResult.UiError(addOutcome.Error);
                    }

                    return InstructionExecutionResult.UiError(
                        $"could not add EXP materials for {setKey}[{slotNumber}] (disc stays at level {level}; target level {targetLevel}). EXP materials or Credits may be exhausted.");
                }

                // Cost check before spending: the filled menu shows how many EXP materials are
                // selected and the Credits needed; owned balances come from the live export.
                var costError = CheckUpgradeCost(snapshot, setKey, slotNumber);
                if (costError is not null)
                {
                    return InstructionExecutionResult.UiError(costError);
                }

                for (var i = 0; i < usedMaterials.Length; i++)
                {
                    if (i < (snapshot.Materials?.Count ?? 0) && snapshot.Materials![i].Selected is { } selected)
                    {
                        usedMaterials[i] = (usedMaterials[i] ?? 0) + selected;
                    }
                }

                if (snapshot.CreditsRequired is { } creditsRequired)
                {
                    usedCredits = (usedCredits ?? 0) + creditsRequired;
                }

                // Press Upgrade until the current level (left bar number) rises.
                var upgraded = false;
                var lastSnapshot = snapshot;
                for (var attempt = 1; attempt <= 2 && !upgraded; attempt++)
                {
                    Log?.Invoke($"upgrade: clicking Upgrade for {description} (level {level} -> preview {preview}; attempt {attempt}/2)");
                    var upgradeWatch = Stopwatch.StartNew();
                    var press = await _source.PressUpgradeAsync(cancellationToken).ConfigureAwait(false);
                    if (!press.Ok)
                    {
                        return Fail(press);
                    }

                    var after = await WaitForLevelChangeAsync(level, UpgradeResultTimeoutMs, cancellationToken).ConfigureAwait(false);
                    var upgradeElapsedMs = upgradeWatch.ElapsedMilliseconds;
                    if (after is null)
                    {
                        // The menu closed after Upgrade. Re-open Enhance and read the disc level.
                        Log?.Invoke("upgrade: Enhance menu closed after Upgrade; re-opening to verify the new level");
                        menuOpen = false;
                        var reopen = await _source.OpenEnhanceMenuAsync(cancellationToken).ConfigureAwait(false);
                        if (!reopen.Ok)
                        {
                            return Fail(reopen);
                        }

                        menuOpen = true;
                        after = await WaitForMenuAsync(MenuTimeoutMs, cancellationToken).ConfigureAwait(false);
                        if (after is null)
                        {
                            return InstructionExecutionResult.UiError(
                                $"Enhance menu did not reappear after Upgrade for {setKey}[{slotNumber}].");
                        }

                        verifyError = VerifyMenuDisc(after, setKey);
                        if (verifyError.HasValue)
                        {
                            return verifyError.Value;
                        }
                    }

                    lastSnapshot = after;
                    var newLevel = after.CurrentLevel;
                    if (newLevel is null)
                    {
                        return InstructionExecutionResult.OcrError(
                            $"could not read the disc level after clicking Upgrade (XP '{after.XpText}').");
                    }

                    if (newLevel.Value > level)
                    {
                        Log?.Invoke($"upgrade: {setKey}[{slotNumber}] level {level} -> {newLevel.Value} ({upgradeElapsedMs} ms)");
                        snapshot = after;
                        level = newLevel.Value;
                        upgraded = true;
                    }
                    else if (attempt < 2)
                    {
                        Log?.Invoke($"upgrade: Upgrade click did not raise the level (still {newLevel.Value}); clicking again");
                        await DelayAsync(300, cancellationToken).ConfigureAwait(false);
                    }
                }

                if (!upgraded)
                {
                    return InstructionExecutionResult.UiError(
                        $"Upgrade did not raise the disc level for {setKey}[{slotNumber}] (still level {lastSnapshot.CurrentLevel?.ToString() ?? "unreadable"}; target level {targetLevel}).");
                }

                if (level < targetLevel && lastSnapshot.AtLimit)
                {
                    return InstructionExecutionResult.UiError(
                        $"disc {setKey}[{slotNumber}] reached its upgrade limit at level {level}, but the target level is {targetLevel}.");
                }
            }

            if (level < targetLevel)
            {
                return InstructionExecutionResult.UiError(
                    $"upgraded {setKey}[{slotNumber}] to level {level}, but the target level {targetLevel} was not reached (EXP materials or Credits may be exhausted).");
            }

            var closeWatch = Stopwatch.StartNew();
            var close = await _source.CloseUpgradeMenuAsync(cancellationToken).ConfigureAwait(false);
            var closeElapsedMs = closeWatch.ElapsedMilliseconds;
            if (close.Ok)
            {
                menuOpen = false;
            }
            else
            {
                Log?.Invoke($"upgrade: warning: the Enhance menu did not close: {close.Message}");
            }

            Log?.Invoke($"upgrade: {description} done (level {startLevel} -> {level}; close {closeElapsedMs} ms)");
            return InstructionExecutionResult.Success(
                $"upgraded {setKey}[{slotNumber}] on {agentKey} from level {startLevel} to level {level} (target {targetLevel}); {DescribeConsumption(usedMaterials, usedCredits)}.");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log?.Invoke($"upgrade: failed: {ex.Message}");
            return InstructionExecutionResult.UiError($"upgrade failed: {ex.Message}");
        }
        finally
        {
            if (menuOpen)
            {
                await CloseMenuQuietlyAsync(CancellationToken.None).ConfigureAwait(false);
            }

            if (applyFilter)
            {
                try
                {
                    var cleared = await _source.ClearFilterAsync(CancellationToken.None).ConfigureAwait(false);
                    if (!cleared)
                    {
                        Log?.Invoke("upgrade: warning: in-game filter reset failed");
                    }
                }
                catch (Exception ex)
                {
                    Log?.Invoke($"upgrade: warning: in-game filter reset failed: {ex.Message}");
                }
            }
        }
    }

    private sealed record FillOutcome(UpgradeMenuSnapshot? Snapshot, string? Error);

    /// <summary>
    /// Presses "Add until next stage" until the preview level (right bar number) reaches the target
    /// level, the game reports MAX, or a press stops changing the menu (no materials left).
    /// </summary>
    private async Task<FillOutcome> FillMaterialsAsync(
        UpgradeMenuSnapshot snapshot,
        int currentLevel,
        int targetLevel,
        CancellationToken cancellationToken)
    {
        var noChangeStreak = 0;
        for (var press = 1; press <= MaxAddPressesPerRound; press++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var before = snapshot;
            Log?.Invoke($"upgrade: clicking Add until next stage (press {press}/{MaxAddPressesPerRound}; level {currentLevel}, preview {before.PreviewLevel?.ToString() ?? "?"})");
            var addWatch = Stopwatch.StartNew();
            var add = await _source.PressAddUntilNextStageAsync(cancellationToken).ConfigureAwait(false);
            if (!add.Ok)
            {
                return new FillOutcome(null, add.Message ?? "could not click Add until next stage.");
            }

            var updated = await WaitForMenuChangeAsync(before, AddChangeTimeoutMs, cancellationToken).ConfigureAwait(false);
            var addElapsedMs = addWatch.ElapsedMilliseconds;
            if (updated is null)
            {
                return new FillOutcome(null, "Enhance menu could not be read after clicking Add until next stage.");
            }

            var preview = updated.PreviewLevel ?? currentLevel;
            var changed = updated.CurrentLevel != before.CurrentLevel
                || updated.PreviewLevel != before.PreviewLevel
                || !string.Equals(updated.XpText, before.XpText, StringComparison.Ordinal)
                || updated.AtLimit != before.AtLimit;
            snapshot = updated;
            if (updated.AtLimit)
            {
                Log?.Invoke($"upgrade: Enhance bar shows MAX (preview level {preview})");
                break;
            }

            if (changed)
            {
                noChangeStreak = 0;
                Log?.Invoke($"upgrade: after Add until next stage: level {updated.CurrentLevel?.ToString() ?? "?"}, preview {updated.PreviewLevel?.ToString() ?? "?"}, XP '{updated.XpText}' ({addElapsedMs} ms)");
                if (preview >= targetLevel)
                {
                    break;
                }

                continue;
            }

            noChangeStreak++;
            if (noChangeStreak >= 2)
            {
                Log?.Invoke($"upgrade: Add until next stage did not change the menu twice in a row (preview {preview}); assuming materials are exhausted");
                break;
            }
        }

        var finalPreview = snapshot.PreviewLevel ?? currentLevel;
        if (finalPreview <= currentLevel)
        {
            return new FillOutcome(snapshot, $"no EXP materials could be added (preview level stays {finalPreview})");
        }

        return new FillOutcome(snapshot, null);
    }

    private ZodMaterials? GetLiveMaterials()
    {
        try
        {
            return LiveMaterialsProvider?.Invoke();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Describes the balances from the live export: EXP materials owned and Credits owned, plus
    /// the Credits needed for the current upgrade as read from the menu.
    /// </summary>
    private static string DescribeBalances(UpgradeMenuSnapshot snapshot, ZodMaterials? liveMaterials)
    {
        var parts = new List<string>();
        var owned = Enumerable.Range(0, 3).Select(index => liveMaterials?.DriveDiscExpOwned(index)).ToArray();
        if (liveMaterials is not null && owned.Any(count => count is not null))
        {
            parts.Add("EXP materials owned [" + string.Join(", ", owned.Select(count => count?.ToString() ?? "?")) + "]");
        }
        else
        {
            parts.Add("EXP materials balance unavailable (live feed)");
        }

        if (liveMaterials?.Dennies is { } creditsOwned)
        {
            parts.Add($"Credits owned {creditsOwned}");
        }
        else
        {
            parts.Add("Credits balance unavailable (live feed)");
        }

        if (snapshot.CreditsRequired is { } creditsRequired && creditsRequired > 0)
        {
            parts.Add($"Credits needed for this upgrade {creditsRequired}");
        }

        return string.Join("; ", parts);
    }

    /// <summary>
    /// Cost check before clicking Upgrade: the menu shows how many EXP materials are selected and
    /// the Credits needed; the owned balances come from the live export, never from OCR of the
    /// on-screen balances. Returns an error message when a selected/required amount is above the
    /// live balance. Missing live balances or unreadable required amounts never block an upgrade.
    /// </summary>
    private string? CheckUpgradeCost(UpgradeMenuSnapshot snapshot, string setKey, int slotNumber)
    {
        var liveMaterials = GetLiveMaterials();
        var shortages = new List<string>();
        var materials = snapshot.Materials ?? Array.Empty<UpgradeMaterialCounter>();
        for (var i = 0; i < materials.Count; i++)
        {
            var needed = materials[i].Selected;
            var owned = liveMaterials?.DriveDiscExpOwned(i);
            if (needed is { } neededValue && owned is { } ownedValue && neededValue > ownedValue)
            {
                shortages.Add($"EXP material {i + 1} needs {neededValue} but only {ownedValue} is owned");
            }
        }

        if (snapshot.CreditsRequired is { } creditsNeeded
            && liveMaterials?.Dennies is { } creditsOwned
            && creditsNeeded > creditsOwned)
        {
            shortages.Add($"Credits need {creditsNeeded} but only {creditsOwned} is owned");
        }

        return shortages.Count == 0
            ? null
            : $"not enough materials for {setKey}[{slotNumber}]: {string.Join(", ", shortages)}; Upgrade was not clicked.";
    }

    /// <summary>Reports the EXP materials and Credits consumed by the Upgrade clicks.</summary>
    private static string DescribeConsumption(long?[] usedMaterials, long? usedCredits)
    {
        var parts = new List<string>();
        if (usedMaterials.Any(value => value is not null))
        {
            parts.Add("EXP materials used [" + string.Join(", ", usedMaterials.Select(value => value?.ToString() ?? "?")) + "]");
        }

        if (usedCredits is { } credits)
        {
            parts.Add($"Credits used {credits}");
        }

        return parts.Count == 0 ? "material balance not reported" : string.Join("; ", parts);
    }

    private InstructionExecutionResult? VerifyMenuDisc(UpgradeMenuSnapshot snapshot, string setKey)
    {
        // The slot list only shows discs of the selected slot, so the title slot is not
        // verified here: OCR often loses the bracketed slot number in the Enhance menu.
        if (snapshot.SetKey is null
            || !string.Equals(snapshot.SetKey, setKey, StringComparison.OrdinalIgnoreCase))
        {
            return InstructionExecutionResult.UiError(
                $"Enhance menu shows '{snapshot.TitleText}' ({snapshot.SetKey ?? "unrecognized set"}) instead of {setKey}.");
        }

        return null;
    }

    private async Task<UpgradeMenuSnapshot?> WaitForMenuAsync(int timeoutMs, CancellationToken cancellationToken)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var snapshot = await ReadStableMenuAsync(cancellationToken).ConfigureAwait(false);
            if (snapshot is not null)
            {
                return snapshot;
            }

            if (watch.ElapsedMilliseconds >= timeoutMs)
            {
                return null;
            }

            await DelayAsync(PollIntervalMs, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Reads the Enhance menu until two consecutive reads agree. The XP and level numbers count
    /// up during the Add/Upgrade animations; a single read can catch an intermediate frame and
    /// cause an extra Add press or an Upgrade click before the menu settles. When
    /// <paramref name="first"/> is given, it is used as the first read of the settle check.
    /// </summary>
    private async Task<UpgradeMenuSnapshot?> ReadStableMenuAsync(
        CancellationToken cancellationToken,
        UpgradeMenuSnapshot? first = null)
    {
        const int MaxSettleReads = 8;
        var previous = first ?? await _source.ReadUpgradeMenuAsync(cancellationToken).ConfigureAwait(false);
        if (previous is null)
        {
            return null;
        }

        for (var read = 1; read <= MaxSettleReads; read++)
        {
            await DelayAsync(StableConfirmDelayMs, cancellationToken).ConfigureAwait(false);
            var current = await _source.ReadUpgradeMenuAsync(cancellationToken).ConfigureAwait(false);
            if (current is null)
            {
                return null;
            }

            if (current == previous)
            {
                return current;
            }

            previous = current;
        }

        return previous;
    }

    private static bool MenuChanged(UpgradeMenuSnapshot snapshot, UpgradeMenuSnapshot before)
    {
        return snapshot.CurrentLevel != before.CurrentLevel
            || snapshot.PreviewLevel != before.PreviewLevel
            || !string.Equals(snapshot.XpText, before.XpText, StringComparison.Ordinal)
            || snapshot.AtLimit != before.AtLimit;
    }

    /// <summary>
    /// Polls until the menu snapshot differs from <paramref name="before"/> or the timeout elapses.
    /// Polls with single reads and only pays for a settle read pair once the menu starts changing.
    /// </summary>
    private async Task<UpgradeMenuSnapshot?> WaitForMenuChangeAsync(
        UpgradeMenuSnapshot before,
        int timeoutMs,
        CancellationToken cancellationToken)
    {
        var watch = Stopwatch.StartNew();
        UpgradeMenuSnapshot? last = null;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var snapshot = await _source.ReadUpgradeMenuAsync(cancellationToken).ConfigureAwait(false);
            if (snapshot is not null)
            {
                last = snapshot;
                if (MenuChanged(snapshot, before))
                {
                    // The animation started: wait until the menu stops changing.
                    var settled = await ReadStableMenuAsync(cancellationToken, snapshot).ConfigureAwait(false);
                    if (settled is not null && MenuChanged(settled, before))
                    {
                        return settled;
                    }
                }
            }

            if (watch.ElapsedMilliseconds >= timeoutMs)
            {
                return last ?? before;
            }

            await DelayAsync(PollIntervalMs, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Polls until the current level rises above <paramref name="previousLevel"/>. Returns the
    /// snapshot with the new level, the last snapshot at the timeout, or null when the menu stayed
    /// closed for <see cref="MenuClosedConfirmMs"/> (for example the game closed it after Upgrade).
    /// Polls with single reads and only pays for a settle read pair once the level rises.
    /// </summary>
    private async Task<UpgradeMenuSnapshot?> WaitForLevelChangeAsync(
        int previousLevel,
        int timeoutMs,
        CancellationToken cancellationToken)
    {
        var watch = Stopwatch.StartNew();
        UpgradeMenuSnapshot? last = null;
        long missingSince = -1;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var snapshot = await _source.ReadUpgradeMenuAsync(cancellationToken).ConfigureAwait(false);
            if (snapshot is not null)
            {
                missingSince = -1;
                last = snapshot;
                if (snapshot.CurrentLevel is { } level && level > previousLevel)
                {
                    // The level cell is counting up: wait until the menu stops changing.
                    var settled = await ReadStableMenuAsync(cancellationToken, snapshot).ConfigureAwait(false);
                    if (settled is null)
                    {
                        return null;
                    }

                    if (settled.CurrentLevel is { } settledLevel && settledLevel > previousLevel)
                    {
                        return settled;
                    }

                    last = settled;
                }
            }
            else
            {
                missingSince = missingSince < 0 ? watch.ElapsedMilliseconds : missingSince;
                if (watch.ElapsedMilliseconds - missingSince >= MenuClosedConfirmMs)
                {
                    return null;
                }
            }

            if (watch.ElapsedMilliseconds >= timeoutMs)
            {
                return last;
            }

            await DelayAsync(PollIntervalMs, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task CloseMenuQuietlyAsync(CancellationToken cancellationToken)
    {
        try
        {
            var close = await _source.CloseUpgradeMenuAsync(cancellationToken).ConfigureAwait(false);
            if (!close.Ok)
            {
                Log?.Invoke($"upgrade: warning: the Enhance menu did not close: {close.Message}");
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Log?.Invoke($"upgrade: warning: closing the Enhance menu failed: {ex.Message}");
        }
    }

    private async Task<(bool Ok, EquipActionButton Last)> WaitForButtonAsync(
        Func<EquipActionButton, bool> accept,
        int timeoutMs,
        CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        var last = EquipActionButton.Unknown;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            last = await _source.ReadActionButtonAsync(cancellationToken).ConfigureAwait(false);
            if (accept(last))
            {
                return (true, last);
            }

            if (stopwatch.ElapsedMilliseconds >= timeoutMs)
            {
                return (false, last);
            }

            await DelayAsync(PollIntervalMs, cancellationToken).ConfigureAwait(false);
        }
    }

    private Task DelayAsync(int milliseconds, CancellationToken cancellationToken)
    {
        return _delay is not null
            ? _delay(milliseconds, cancellationToken)
            : Task.Delay(milliseconds, cancellationToken);
    }

    private static InstructionExecutionResult Fail(UpgradeStepResult result)
    {
        var message = result.Message ?? "upgrade step failed.";
        return result.Outcome == UpgradeStepOutcome.OcrError
            ? InstructionExecutionResult.OcrError(message)
            : InstructionExecutionResult.UiError(message);
    }

    public void Dispose()
    {
        // The action source owns the game window and OCR session and is disposed by its owner.
    }
}
