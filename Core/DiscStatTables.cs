namespace ZZZManager.Core;

/// <summary>
/// Display-value / roll tables for drive disc substats and main stats, mirroring
/// <c>packages/zzz/consts/src/disc.ts</c> in the zenless-optimizer repo. The website models a
/// substat's display value as <c>baseValue(statKey, rarity) * upgrades</c>, so the number of
/// rolls (<c>upgrades</c>) can be derived from the OCR'd display value.
/// </summary>
public static class DiscStatTables
{
    public readonly record struct RollData(int Low, int High, int NumUpgrades);

    public const double DefaultRelativeTolerance = 0.035;

    public static readonly IReadOnlyDictionary<string, RollData> RollByRarity = new Dictionary<string, RollData>(StringComparer.Ordinal)
    {
        ["S"] = new RollData(3, 4, 5),
        ["A"] = new RollData(2, 3, 4),
        ["B"] = new RollData(1, 2, 3),
    };

    public static readonly IReadOnlyDictionary<string, int> MaxLevelByRarity = JobValidation.MaxLevelByRarity;

    // Base (single-roll) substat value by rarity. Percent stats are fractions (0.048 = 4.8%).
    private static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, double>> SubstatBase =
        new Dictionary<string, IReadOnlyDictionary<string, double>>(StringComparer.Ordinal)
        {
            ["hp"] = RarityMap(39, 75, 112),
            ["atk"] = RarityMap(7, 13, 19),
            ["def"] = RarityMap(5, 10, 15),
            ["hp_"] = RarityMap(0.01, 0.02, 0.03),
            ["atk_"] = RarityMap(0.01, 0.02, 0.03),
            ["def_"] = RarityMap(0.016, 0.032, 0.048),
            ["pen"] = RarityMap(3, 6, 9),
            ["crit_"] = RarityMap(0.008, 0.016, 0.024),
            ["crit_dmg_"] = RarityMap(0.016, 0.032, 0.048),
            ["anomProf"] = RarityMap(3, 6, 9),
        };

    // Main-stat value at maximum level by rarity (fractions for percentages).
    private static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, double>> MainStatMax =
        new Dictionary<string, IReadOnlyDictionary<string, double>>(StringComparer.Ordinal)
        {
            ["hp"] = RarityMap(734, 1468, 2200),
            ["atk"] = RarityMap(104, 212, 316),
            ["def"] = RarityMap(60, 124, 184),
            ["hp_"] = RarityMap(0.1, 0.2, 0.3),
            ["atk_"] = RarityMap(0.1, 0.2, 0.3),
            ["def_"] = RarityMap(0.16, 0.32, 0.48),
            ["anomProf"] = RarityMap(32, 60, 92),
            ["crit_"] = RarityMap(0.08, 0.16, 0.24),
            ["crit_dmg_"] = RarityMap(0.16, 0.32, 0.48),
            ["pen_"] = RarityMap(0.08, 0.16, 0.24),
            ["electric_dmg_"] = RarityMap(0.1, 0.2, 0.3),
            ["fire_dmg_"] = RarityMap(0.1, 0.2, 0.3),
            ["ice_dmg_"] = RarityMap(0.1, 0.2, 0.3),
            ["physical_dmg_"] = RarityMap(0.1, 0.2, 0.3),
            ["ether_dmg_"] = RarityMap(0.1, 0.2, 0.3),
            ["wind_dmg_"] = RarityMap(0.1, 0.2, 0.3),
            ["anomMas_"] = RarityMap(0.1, 0.2, 0.3),
            ["enerRegen_"] = RarityMap(0.2, 0.4, 0.6),
            ["impact_"] = RarityMap(0.06, 0.12, 0.18),
        };

    private static IReadOnlyDictionary<string, double> RarityMap(double b, double a, double s) =>
        new Dictionary<string, double>(StringComparer.Ordinal) { ["B"] = b, ["A"] = a, ["S"] = s };

    public static bool TryGetRollData(string? rarity, out RollData rollData)
    {
        rollData = default;
        return rarity is not null && RollByRarity.TryGetValue(rarity, out rollData);
    }

    public static bool TryGetSubstatBaseValue(string? statKey, string? rarity, out double baseValue)
    {
        baseValue = 0;
        return statKey is not null
            && rarity is not null
            && SubstatBase.TryGetValue(statKey, out var byRarity)
            && byRarity.TryGetValue(rarity, out baseValue);
    }

    /// <summary>Largest roll count a single substat can hold (initial roll + every level-up roll).</summary>
    public static int MaxRollsPerSubstat(string? rarity)
    {
        return TryGetRollData(rarity, out var data) ? data.NumUpgrades + 1 : 0;
    }

    /// <summary>Lower bound on the sum of <c>upgrades</c> for a disc with at least 3 (S) / 2 (A, B) substats.</summary>
    public static int? TotalRollsLowerBound(string? rarity, int level)
    {
        return TryGetRollData(rarity, out var data) ? data.Low + Math.Max(0, level / 3) : null;
    }

    /// <summary>Upper bound on the sum of <c>upgrades</c> for any disc of this rarity and level.</summary>
    public static int? TotalRollsUpperBound(string? rarity, int level)
    {
        return TryGetRollData(rarity, out var data) ? data.High + Math.Max(0, level / 3) : null;
    }

    /// <summary>
    /// Converts an OCR'd display value (for example <c>4.8</c> with <paramref name="isPercent"/>,
    /// or <c>36</c> for PEN) into the substat's roll count. Returns false when the value is not a
    /// plausible multiple of the base value for that stat and rarity.
    /// </summary>
    public static bool TryInferUpgrades(
        string? statKey,
        string? rarity,
        double numericValue,
        bool isPercent,
        out int upgrades,
        double relativeTolerance = DefaultRelativeTolerance)
    {
        upgrades = 0;
        if (!TryGetSubstatBaseValue(statKey, rarity, out var baseValue) || baseValue <= 0)
        {
            return false;
        }

        if (double.IsNaN(numericValue) || double.IsInfinity(numericValue) || numericValue <= 0)
        {
            return false;
        }

        var value = isPercent ? numericValue / 100.0 : numericValue;
        var ratio = value / baseValue;
        var nearest = (int)Math.Round(ratio, MidpointRounding.AwayFromZero);
        var maxRolls = MaxRollsPerSubstat(rarity);
        if (nearest < 1 || nearest > maxRolls)
        {
            return false;
        }

        var expected = nearest * baseValue;
        if (Math.Abs(value - expected) > Math.Abs(expected) * relativeTolerance)
        {
            return false;
        }

        upgrades = nearest;
        return true;
    }

    /// <summary>Display value (fraction for percentages) of a substat with the given roll count.</summary>
    public static bool TryGetSubstatDisplayFraction(string? statKey, string? rarity, int upgrades, out double value)
    {
        value = 0;
        if (upgrades < 1 || !TryGetSubstatBaseValue(statKey, rarity, out var baseValue))
        {
            return false;
        }

        value = baseValue * upgrades;
        return true;
    }

    public static bool TryGetMainStatMaxValue(string? rarity, string? mainStatKey, out double maxValue)
    {
        maxValue = 0;
        return rarity is not null
            && mainStatKey is not null
            && MainStatMax.TryGetValue(mainStatKey, out var byRarity)
            && byRarity.TryGetValue(rarity, out maxValue);
    }

    /// <summary>
    /// Expected main-stat display value at a level: max value × (0.25 + 0.75 × level / maxLevel),
    /// matching the website's <c>getDiscMainStatVal</c>.
    /// </summary>
    public static bool TryGetExpectedMainStatValue(
        string? rarity,
        string? mainStatKey,
        int level,
        out double value)
    {
        value = 0;
        if (!TryGetMainStatMaxValue(rarity, mainStatKey, out var maxValue)
            || rarity is null
            || !MaxLevelByRarity.TryGetValue(rarity, out var maxLevel)
            || maxLevel <= 0
            || level < 0
            || level > maxLevel)
        {
            return false;
        }

        value = maxValue * (0.25 + 0.75 * level / maxLevel);
        return true;
    }

    /// <summary>Consistency check of an OCR'd main-stat display value against rarity, stat key and level.</summary>
    public static bool MainStatValueMatches(
        string? rarity,
        string? mainStatKey,
        int level,
        double numericValue,
        bool isPercent,
        double relativeTolerance = DefaultRelativeTolerance)
    {
        if (!TryGetExpectedMainStatValue(rarity, mainStatKey, level, out var expected) || expected <= 0)
        {
            return false;
        }

        if (double.IsNaN(numericValue) || double.IsInfinity(numericValue) || numericValue < 0)
        {
            return false;
        }

        var value = isPercent ? numericValue / 100.0 : numericValue;
        return Math.Abs(value - expected) <= Math.Abs(expected) * relativeTolerance;
    }
}
