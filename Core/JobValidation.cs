namespace ZZZManager.Core;

/// <summary>
/// Validation rules mirrored from the website's <c>toDiscDto.ts</c> checks plus the manager's own
/// limits. A request that fails validation is rejected with <c>400</c> before any job is queued.
/// </summary>
public static class JobValidation
{
    public const int MaxSubstats = 4;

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

        var count = (request.Lock?.Count ?? 0) + (request.Unlock?.Count ?? 0);
        if (count == 0)
        {
            errors.Add("at least one lock or unlock instruction is required");
            return errors;
        }

        ValidateBatchSize(errors, count);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        ValidateDiscList(errors, ids, "lock", request.Lock, catalogs);
        ValidateDiscList(errors, ids, "unlock", request.Unlock, catalogs);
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
        GameCatalogs catalogs)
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
            errors.Add($"{label}: at least one substat is required");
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
