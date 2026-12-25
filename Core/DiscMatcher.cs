namespace ZZZManager.Core;

/// <summary>One OCR-observed substat on a disc tile / detail panel.</summary>
public sealed record ObservedSubstat(string Key, int? Upgrades = null, double? Value = null);

/// <summary>
/// A disc as observed on screen (M2 fills this from the OCR'd detail panel). <see cref="Location"/>,
/// <see cref="Locked"/> and <see cref="Discarded"/> are never part of identity; they only break
/// ties between otherwise identical discs and drive the action decision.
/// </summary>
public sealed record ObservedDisc(
    string SetKey,
    string SlotKey,
    string Rarity,
    int Level,
    string MainStatKey,
    IReadOnlyList<ObservedSubstat> Substats,
    string Location = "",
    bool Locked = false,
    bool Discarded = false);

public enum DiscActionIntent
{
    Lock,
    Unlock,
    Dismantle,
    Unmark,
    Equip,
    Unequip,
}

/// <summary>
/// Fingerprint matcher for the website's <see cref="DiscDto"/> against OCR observations.
/// Identity requires set, slot, rarity, level, main stat, exact substat count and every substat
/// key with its upgrades (or, when supplied instead, display value within ±0.15), unordered.
/// </summary>
public static class DiscMatcher
{
    public const double ValueTolerance = 0.15;

    public static bool Matches(DiscDto? expected, ObservedDisc? observed)
    {
        if (expected is null || observed is null)
        {
            return false;
        }

        if (!string.Equals(expected.SetKey, observed.SetKey, StringComparison.Ordinal)
            || !string.Equals(expected.SlotKey, observed.SlotKey, StringComparison.Ordinal)
            || !string.Equals(expected.Rarity, observed.Rarity, StringComparison.Ordinal)
            || expected.Level != observed.Level
            || !string.Equals(expected.MainStatKey, observed.MainStatKey, StringComparison.Ordinal))
        {
            return false;
        }

        return SubstatsMatch(
            expected.Substats ?? new List<DiscSubstatDto>(),
            observed.Substats ?? Array.Empty<ObservedSubstat>());
    }

    /// <summary>
    /// Upgrade fingerprint: set, slot, rarity and main stat must match. When the target lists
    /// substats, the observed disc must have the same substat count and matching substats
    /// (unordered); an empty substat list matches any substats. The level is not compared: the
    /// Enhance menu shows the real current level, so a stale level in the request still finds the
    /// disc (and may report already_correct).
    /// </summary>
    public static bool MatchesForUpgrade(DiscDto? expected, ObservedDisc? observed)
    {
        if (expected is null || observed is null)
        {
            return false;
        }

        if (!string.Equals(expected.SetKey, observed.SetKey, StringComparison.Ordinal)
            || !string.Equals(expected.SlotKey, observed.SlotKey, StringComparison.Ordinal)
            || !string.Equals(expected.Rarity, observed.Rarity, StringComparison.Ordinal)
            || !string.Equals(expected.MainStatKey, observed.MainStatKey, StringComparison.Ordinal))
        {
            return false;
        }

        var expectedSubstats = expected.Substats ?? new List<DiscSubstatDto>();
        if (expectedSubstats.Count == 0)
        {
            return true;
        }

        return SubstatsMatch(expectedSubstats, observed.Substats ?? Array.Empty<ObservedSubstat>());
    }

    private static bool SubstatsMatch(
        IReadOnlyList<DiscSubstatDto> expectedSubstats,
        IReadOnlyList<ObservedSubstat> observedSubstats)
    {
        if (expectedSubstats.Count != observedSubstats.Count)
        {
            return false;
        }

        var used = new bool[observedSubstats.Count];

        bool Assign(int index)
        {
            if (index == expectedSubstats.Count)
            {
                return true;
            }

            for (var i = 0; i < observedSubstats.Count; i++)
            {
                if (used[i] || !SubstatMatches(expectedSubstats[index], observedSubstats[i]))
                {
                    continue;
                }

                used[i] = true;
                if (Assign(index + 1))
                {
                    return true;
                }

                used[i] = false;
            }

            return false;
        }

        return Assign(0);
    }

    public static bool SubstatMatches(DiscSubstatDto? expected, ObservedSubstat? observed)
    {
        if (expected is null || observed is null)
        {
            return false;
        }

        if (!string.Equals(expected.Key, observed.Key, StringComparison.Ordinal))
        {
            return false;
        }

        if (expected.Upgrades is { } upgrades)
        {
            if (!observed.Upgrades.HasValue || observed.Upgrades.Value != upgrades)
            {
                return false;
            }
        }

        if (expected.Value is { } value)
        {
            if (!observed.Value.HasValue
                || double.IsNaN(observed.Value.Value)
                || Math.Abs(observed.Value.Value - value) > ValueTolerance + 1e-9)
            {
                return false;
            }
        }

        return true;
    }

    public static IReadOnlyList<T> FindMatches<T>(
        IEnumerable<T> inventory,
        Func<T, ObservedDisc> observe,
        DiscDto expected)
    {
        var matches = new List<T>();
        foreach (var item in inventory)
        {
            if (Matches(expected, observe(item)))
            {
                matches.Add(item);
            }
        }

        return matches;
    }

    /// <summary>
    /// Picks the disc to act on in inventory order, preferring a tied identical disc whose
    /// on-screen state still differs for the action (the on-screen state is authoritative when
    /// the executor verifies it). Returns null when nothing matches.
    /// </summary>
    public static T? SelectCandidate<T>(
        IEnumerable<T> inventory,
        Func<T, ObservedDisc> observe,
        DiscDto expected,
        DiscActionIntent intent,
        string? targetLocation = null)
    {
        T? firstMatch = default;
        var hasFirst = false;
        foreach (var item in inventory)
        {
            var observed = observe(item);
            if (!Matches(expected, observed))
            {
                continue;
            }

            if (!hasFirst)
            {
                firstMatch = item;
                hasFirst = true;
            }

            if (NeedsAction(observed, intent, targetLocation))
            {
                return item;
            }
        }

        return hasFirst ? firstMatch : default;
    }

    public static bool NeedsAction(ObservedDisc observed, DiscActionIntent intent, string? targetLocation = null)
    {
        return intent switch
        {
            DiscActionIntent.Lock => !observed.Locked,
            DiscActionIntent.Unlock => observed.Locked,
            DiscActionIntent.Dismantle => !observed.Discarded && !observed.Locked,
            DiscActionIntent.Unmark => observed.Discarded,
            DiscActionIntent.Equip => !string.Equals(
                observed.Location ?? string.Empty,
                targetLocation ?? string.Empty,
                StringComparison.Ordinal),
            DiscActionIntent.Unequip => !string.IsNullOrEmpty(observed.Location),
            _ => false,
        };
    }
}
