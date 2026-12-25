namespace ZZZManager.Core;

/// <summary>
/// Validation rules mirrored from the website's <c>toDiscDto.ts</c> checks plus the manager's own
/// limits. A request that fails validation is rejected with <c>400</c> before any job is queued.
/// </summary>
public static class JobValidation
{
    public const int MaxSubstats = 4;
    public const int MaxTuneSubstats = 2;

    public static readonly IReadOnlyDictionary<string, int> MaxLevelByRarity = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["S"] = 15,
        ["A"] = 12,
        ["B"] = 9,
    };

    public static List<string> ValidateLock(LockRequest? request, GameCatalogs catalogs)
    {
        var errors = new List<string>();
        if (request is null)
        {
            errors.Add("request body must be a JSON object");
            return errors;
        }

        var count = (request.Lock?.Count ?? 0)
            + (request.Unlock?.Count ?? 0)
            + (request.Dismantle?.Count ?? 0)
            + (request.Unmark?.Count ?? 0);
        if (count == 0)
        {
            errors.Add("at least one lock, unlock or dismantle instruction is required");
            return errors;
        }

        ValidateBatchSize(errors, count);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        ValidateDiscList(errors, ids, "lock", request.Lock, catalogs);
        ValidateDiscList(errors, ids, "unlock", request.Unlock, catalogs);
        ValidateDiscList(errors, ids, "dismantle", request.Dismantle, catalogs);
        ValidateDiscList(errors, ids, "unmark", request.Unmark, catalogs);
        if (request.Dismantle is not null)
        {
            for (var i = 0; i < request.Dismantle.Count; i++)
            {
                if (request.Dismantle[i]?.Lock == true)
                {
                    errors.Add($"dismantle[{i}]: locked discs cannot be marked as discarded; unlock first");
                }
            }
        }

        return errors;
    }

    public static List<string> ValidateDismantle(DismantleRequest? request, GameCatalogs catalogs)
    {
        var errors = new List<string>();
        if (request is null)
        {
            errors.Add("request body must be a JSON object");
            return errors;
        }

        var count = (request.Dismantle?.Count ?? 0) + (request.Unmark?.Count ?? 0);
        if (count == 0)
        {
            errors.Add("at least one dismantle instruction is required");
            return errors;
        }

        ValidateBatchSize(errors, count);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        ValidateDiscList(errors, ids, "dismantle", request.Dismantle, catalogs);
        ValidateDiscList(errors, ids, "unmark", request.Unmark, catalogs);
        if (request.Dismantle is not null)
        {
            for (var i = 0; i < request.Dismantle.Count; i++)
            {
                if (request.Dismantle[i]?.Lock == true)
                {
                    errors.Add($"dismantle[{i}]: locked discs cannot be marked as discarded; unlock first");
                }
            }
        }

        return errors;
    }

    /// <summary>
    /// Validates a dismantle-discarded request: the body must be a JSON object. The optional id is
    /// echoed in the result and must not be longer than 128 characters.
    /// </summary>
    public static List<string> ValidateDismantleDiscarded(DismantleDiscardedRequest? request)
    {
        var errors = new List<string>();
        if (request is null)
        {
            errors.Add("request body must be a JSON object");
            return errors;
        }

        var id = (request.Id ?? string.Empty).Trim();
        if (id.Length > 128)
        {
            errors.Add("id must be at most 128 characters");
        }

        return errors;
    }

    public static List<string> ValidateEquip(EquipRequest? request, GameCatalogs catalogs)
    {
        var errors = new List<string>();
        if (request is null)
        {
            errors.Add("request body must be a JSON object");
            return errors;
        }

        var instructions = request.Equip ?? new List<EquipInstruction>();
        if (instructions.Count == 0)
        {
            errors.Add("at least one equip instruction is required");
            return errors;
        }

        ValidateBatchSize(errors, instructions.Count);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < instructions.Count; i++)
        {
            var instruction = instructions[i];
            var label = $"equip[{i}]";
            if (instruction is null)
            {
                errors.Add($"{label}: instruction is required");
                continue;
            }

            if (instruction.Disc is null)
            {
                errors.Add($"{label}: disc is required");
            }
            else
            {
                ValidateDisc(errors, ids, label, instruction.Disc, catalogs);
            }

            var location = instruction.Location ?? string.Empty;
            if (location.Length > 0 && !catalogs.IsKnownAgentKey(location))
            {
                errors.Add($"{label}: unknown location agent key '{location}'");
            }
        }

        return errors;
    }

    /// <summary>
    /// Validates a Drive Disc upgrade (Enhance) request: known agent location (explicit or the
    /// disc owner), a valid disc fingerprint and an optional target level that must be a stage
    /// level (multiple of 3) within the rarity cap. 0 or absent means the rarity cap.
    /// </summary>
    public static List<string> ValidateUpgrade(UpgradeRequest? request, GameCatalogs catalogs)
    {
        var errors = new List<string>();
        if (request is null)
        {
            errors.Add("request body must be a JSON object");
            return errors;
        }

        var instructions = request.Upgrade ?? new List<UpgradeInstruction>();
        if (instructions.Count == 0)
        {
            errors.Add("at least one upgrade instruction is required");
            return errors;
        }

        ValidateBatchSize(errors, instructions.Count);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < instructions.Count; i++)
        {
            var instruction = instructions[i];
            var label = $"upgrade[{i}]";
            if (instruction is null)
            {
                errors.Add($"{label}: instruction is required");
                continue;
            }

            var disc = instruction.Disc;
            if (disc is null)
            {
                errors.Add($"{label}: disc is required");
            }
            else
            {
                // Upgrade identifies the disc by set, slot, rarity, main stat and (optional)
                // substats, so the substat list may be empty; the Enhance menu shows the real
                // current level.
                ValidateDisc(errors, ids, label, disc, catalogs, requireSubstats: false);
            }

            var location = (instruction.Location ?? string.Empty).Trim();
            if (location.Length == 0 && disc is not null)
            {
                location = (disc.Location ?? string.Empty).Trim();
            }

            if (location.Length == 0)
            {
                errors.Add($"{label}: location is required (the agent key whose Equipment screen is opened)");
            }
            else if (!catalogs.IsKnownAgentKey(location))
            {
                errors.Add($"{label}: unknown location agent key '{location}'");
            }

            var maxLevel = disc is not null && MaxLevelByRarity.TryGetValue(disc.Rarity ?? string.Empty, out var cap)
                ? cap
                : 0;
            var targetLevel = instruction.TargetLevel ?? 0;
            if (targetLevel < 0)
            {
                errors.Add($"{label}: targetLevel must be 0 (max) or a stage level (got {targetLevel})");
            }
            else if (targetLevel > 0)
            {
                if (targetLevel % 3 != 0)
                {
                    errors.Add($"{label}: targetLevel {targetLevel} is not a stage level (use 3, 6, 9, 12 or 15)");
                }
                else if (maxLevel > 0 && targetLevel > maxLevel)
                {
                    errors.Add($"{label}: targetLevel {targetLevel} exceeds the {disc!.Rarity}-rank cap of {maxLevel}");
                }
            }
        }

        return errors;
    }

    /// <summary>
    /// Validates a Drive Disc Customization (tuning) request: known set, partition 1-6 or random,
    /// optional main stat (fixed key or empty on partitions 1-3; selectable key or empty on
    /// partitions 4-6), 0-2 distinct substat keys, Tune count 1 or 10 (Tune x10 only with a random
    /// main stat) and an after action of "return" or "again".
    /// </summary>
    public static List<string> ValidateTune(TuneRequest? request, GameCatalogs catalogs)
    {
        var errors = new List<string>();
        if (request is null)
        {
            errors.Add("request body must be a JSON object");
            return errors;
        }

        var instructions = request.Tune ?? new List<TuneInstruction>();
        if (instructions.Count == 0)
        {
            errors.Add("at least one tune instruction is required");
            return errors;
        }

        ValidateBatchSize(errors, instructions.Count);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < instructions.Count; i++)
        {
            var instruction = instructions[i];
            var label = $"tune[{i}]";
            if (instruction is null)
            {
                errors.Add($"{label}: instruction is required");
                continue;
            }

            if (string.IsNullOrWhiteSpace(instruction.Id))
            {
                errors.Add($"{label}: id is required");
            }
            else if (!ids.Add(instruction.Id))
            {
                errors.Add($"{label}: duplicate instruction id '{instruction.Id}'");
            }

            if (string.IsNullOrWhiteSpace(instruction.SetKey))
            {
                errors.Add($"{label}: setKey is required");
            }
            else if (!catalogs.IsKnownDiscSet(instruction.SetKey.Trim()))
            {
                errors.Add($"{label}: unknown disc set key '{instruction.SetKey}'");
            }

            var slotText = (instruction.SlotKey ?? string.Empty).Trim();
            var randomSlot = slotText.Length == 0 || string.Equals(slotText, "random", StringComparison.OrdinalIgnoreCase);
            var slotNumber = 0;
            if (!randomSlot && (!int.TryParse(slotText, out slotNumber) || slotNumber < 1 || slotNumber > 6))
            {
                errors.Add($"{label}: slotKey must be 1-6 or empty/random");
                slotNumber = 0;
            }

            var mainStat = (instruction.MainStatKey ?? string.Empty).Trim();
            var fixedSlotMainStat = slotNumber is >= 1 and <= 3
                && catalogs.SlotMainStatKeys.TryGetValue(slotNumber.ToString(), out var fixedKeys)
                ? fixedKeys.FirstOrDefault() ?? string.Empty
                : string.Empty;
            if (mainStat.Length > 0)
            {
                if (!catalogs.StatLabels.ContainsKey(mainStat))
                {
                    errors.Add($"{label}: unknown main stat key '{mainStat}'");
                }
                else if (slotNumber is >= 1 and <= 3)
                {
                    if (!string.Equals(mainStat, fixedSlotMainStat, StringComparison.Ordinal))
                    {
                        errors.Add($"{label}: partition {slotNumber} has only one main stat ('{fixedSlotMainStat}'); main stat can be chosen only for partitions 4-6");
                    }
                }
                else if (!IsSelectableMainStatForSlot(catalogs, mainStat, slotNumber))
                {
                    errors.Add(slotNumber > 0
                        ? $"{label}: main stat '{mainStat}' is not a main stat option for partition {slotNumber}"
                        : $"{label}: main stat '{mainStat}' is not a main stat option for partitions 4-6");
                }
            }

            // Partitions 1-3 have a fixed main stat (HP / ATK / DEF); treat it as the effective
            // main stat for substat checks even when the request leaves mainStatKey empty.
            var effectiveMainStat = mainStat.Length > 0 ? mainStat : fixedSlotMainStat;

            var substats = instruction.Substats ?? new List<string>();
            if (substats.Count > MaxTuneSubstats)
            {
                errors.Add($"{label}: at most {MaxTuneSubstats} tune substats are allowed (got {substats.Count})");
            }

            var seenSubstats = new HashSet<string>(StringComparer.Ordinal);
            for (var s = 0; s < substats.Count; s++)
            {
                var key = (substats[s] ?? string.Empty).Trim();
                if (key.Length == 0)
                {
                    errors.Add($"{label}: substats[{s}] is required");
                    continue;
                }

                if (!catalogs.IsKnownSubStatKey(key))
                {
                    errors.Add($"{label}: unknown substat key '{key}'");
                }

                if (!seenSubstats.Add(key))
                {
                    errors.Add($"{label}: duplicate substat key '{key}'");
                }

                if (effectiveMainStat.Length > 0 && string.Equals(key, effectiveMainStat, StringComparison.Ordinal))
                {
                    errors.Add($"{label}: substat '{key}' equals the main stat");
                }
            }

            if (instruction.Count is not (1 or 10))
            {
                errors.Add($"{label}: count must be 1 or 10 (got {instruction.Count})");
            }
            else if (instruction.Count == 10
                && mainStat.Length > 0
                && (slotNumber == 0 || slotNumber is >= 4 and <= 6))
            {
                errors.Add($"{label}: count must be 1 when a main stat is selected (Tune x10 is only available with a random main stat)");
            }

            var after = (instruction.After ?? string.Empty).Trim();
            if (after.Length > 0
                && !string.Equals(after, "return", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(after, "again", StringComparison.OrdinalIgnoreCase))
            {
                errors.Add($"{label}: after must be 'return' or 'again' (got '{after}')");
            }
        }

        return errors;
    }

    /// <summary>
    /// Main stats can be chosen only on partitions 4, 5 and 6. Partitions 1-3 have fixed main
    /// stats (HP, ATK, DEF) and are not selectable. With a random partition (<paramref name="slotNumber"/> 0)
    /// the key must be selectable on at least one of partitions 4-6.
    /// </summary>
    private static bool IsSelectableMainStatForSlot(GameCatalogs catalogs, string mainStatKey, int slotNumber)
    {
        if (slotNumber is >= 4 and <= 6)
        {
            return catalogs.SlotMainStatKeys.TryGetValue(slotNumber.ToString(), out var keys)
                && keys.Contains(mainStatKey);
        }

        if (slotNumber == 0)
        {
            return new[] { "4", "5", "6" }.Any(slot =>
                catalogs.SlotMainStatKeys.TryGetValue(slot, out var keys) && keys.Contains(mainStatKey));
        }

        return false;
    }

    private static void ValidateBatchSize(List<string> errors, int count)
    {
        if (count > JobLimits.MaxBatch)
        {
            errors.Add($"at most {JobLimits.MaxBatch} instructions are allowed per job (got {count})");
        }
    }

    private static void ValidateDiscList(
        List<string> errors,
        HashSet<string> ids,
        string listName,
        List<DiscDto>? discs,
        GameCatalogs catalogs)
    {
        if (discs is null)
        {
            return;
        }

        for (var i = 0; i < discs.Count; i++)
        {
            var label = $"{listName}[{i}]";
            if (discs[i] is null)
            {
                errors.Add($"{label}: disc is required");
                continue;
            }

            ValidateDisc(errors, ids, label, discs[i], catalogs);
        }
    }

    private static void ValidateDisc(
        List<string> errors,
        HashSet<string> ids,
        string label,
        DiscDto disc,
        GameCatalogs catalogs,
        bool requireSubstats = true)
    {
        if (string.IsNullOrWhiteSpace(disc.Id))
        {
            errors.Add($"{label}: id is required");
        }
        else if (!ids.Add(disc.Id))
        {
            errors.Add($"{label}: duplicate instruction id '{disc.Id}'");
        }

        if (string.IsNullOrWhiteSpace(disc.SetKey))
        {
            errors.Add($"{label}: setKey is required");
        }

        if (string.IsNullOrWhiteSpace(disc.MainStatKey))
        {
            errors.Add($"{label}: mainStatKey is required");
        }

        if (disc.SlotKey is not ("1" or "2" or "3" or "4" or "5" or "6"))
        {
            errors.Add($"{label}: slotKey must be 1-6");
        }

        if (!MaxLevelByRarity.TryGetValue(disc.Rarity ?? string.Empty, out var maxLevel))
        {
            errors.Add($"{label}: rarity must be S, A or B");
        }
        else if (disc.Level < 0)
        {
            errors.Add($"{label}: level must be 0 or greater");
        }
        else if (disc.Level > maxLevel)
        {
            errors.Add($"{label}: level {disc.Level} exceeds the {disc.Rarity}-rank cap of {maxLevel}");
        }

        var substats = disc.Substats ?? new List<DiscSubstatDto>();
        if (substats.Count == 0)
        {
            if (requireSubstats)
            {
                errors.Add($"{label}: at least one substat is required");
            }
        }
        else if (substats.Count > MaxSubstats)
        {
            errors.Add($"{label}: at most {MaxSubstats} substats are allowed (got {substats.Count})");
        }

        var seenKeys = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < substats.Count; i++)
        {
            var substat = substats[i];
            if (substat is null || string.IsNullOrWhiteSpace(substat.Key))
            {
                errors.Add($"{label}: substats[{i}].key is required");
                continue;
            }

            if (!seenKeys.Add(substat.Key))
            {
                errors.Add($"{label}: duplicate substat key '{substat.Key}'");
            }

            if (string.Equals(substat.Key, disc.MainStatKey, StringComparison.Ordinal))
            {
                errors.Add($"{label}: substat '{substat.Key}' equals the main stat");
            }

            if (substat.Upgrades is { } upgrades && upgrades < 1)
            {
                errors.Add($"{label}: substat '{substat.Key}' upgrades must be at least 1");
            }

            if (substat.Value is { } value && (double.IsNaN(value) || double.IsInfinity(value) || value < 0))
            {
                errors.Add($"{label}: substat '{substat.Key}' value must be a finite non-negative number");
            }
        }
    }
}
