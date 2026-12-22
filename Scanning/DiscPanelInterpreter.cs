using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ZZZManager.Core;

namespace ZZZManager.Scanning;

/// <summary>
/// Result of turning an OCR'd English disc detail panel plus the on-screen rarity into an
/// <see cref="ObservedDisc"/>. <see cref="Disc"/> is null when any check failed; the problems say
/// why (fail closed: a partially read panel is never matched).
/// </summary>
public sealed record DiscPanelInterpretation(
    ObservedDisc? Disc,
    string Rarity,
    IReadOnlyList<string> Problems)
{
    public bool IsReadable => Disc is not null;

    public string ProblemSummary => Problems.Count == 0 ? string.Empty : string.Join("; ", Problems);
}

/// <summary>
/// Interprets an English warehouse detail panel: resolves the OCR'd set name, slot, level, main
/// stat and substat labels against the English catalogs, converts displayed substat values into
/// roll counts (<c>upgrades</c>) with the game's roll tables, and cross-checks the values (the
/// orange "+n" counter, main-stat expected value and total roll bounds).
/// </summary>
public static class DiscPanelInterpreter
{
    private static readonly Regex LevelFraction = new(
        @"(?<level>\d{1,2})\s*/\s*(?<max>\d{1,2})",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex LevelOnly = new(
        @"(?:Lv\.?|LEVEL)?\s*(?<level>\d{1,2})",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    public static DiscPanelInterpretation Interpret(
        GameCatalogs catalogs,
        ParsedDiscPanel panel,
        string? rarity,
        int? expectedSlot = null)
    {
        ArgumentNullException.ThrowIfNull(catalogs);
        ArgumentNullException.ThrowIfNull(panel);
        var problems = new List<string>();
        var rarityText = DiscPanelText.Clean(rarity).ToUpperInvariant();
        if (rarityText is not ("S" or "A" or "B"))
        {
            problems.Add($"rarity not recognised ('{DiscPanelText.Clean(rarity)}')");
        }

        // --- Set name + slot from the title. In the agent Equipment tab the list is opened by
        // clicking a specific drive-disc slot, so every disc in it has that slot even when OCR
        // drops the bracketed suffix from the title.
        var title = panel.Title;
        var setKey = ResolveSetKey(catalogs, title.SetName);
        if (setKey is null)
        {
            problems.Add($"unknown disc set '{title.SetName}'");
        }

        string? slotKey = null;
        if (expectedSlot is >= 1 and <= 6)
        {
            // In the agent Equipment tab the list is filtered by the clicked slot, so the
            // caller's slot is authoritative even when title OCR drops or misreads the bracket.
            slotKey = expectedSlot.Value.ToString(CultureInfo.InvariantCulture);
        }
        else if (title.Slot is >= 1 and <= 6)
        {
            slotKey = title.Slot.Value.ToString(CultureInfo.InvariantCulture);
        }
        else
        {
            problems.Add($"slot not recognised in title '{title.Raw}'");
        }

        // --- Level (e.g. "Lv. 15/15").
        var level = ParseLevel(panel.Level, rarityText, problems);

        // --- Main stat. The English panel shows "DEF" / "ATK" / "HP" without a % sign even
        // for percent stats; the % on the value disambiguates flat vs percent keys. When the
        // value itself was not read, the slot's allowed main-stat keys can disambiguate
        // "HP" -> hp (slot 1) vs hp_ (slot 4-6); the missing value still fails closed below.
        var mainValueParsed = DiscPanelText.TryParseStatValue(panel.MainStatValue, out var mainValue, out var mainPercent);
        var mainStatKey = ResolveStatKey(catalogs, panel.MainStat, mainValueParsed ? mainPercent : null);
        if (mainStatKey is null
            && slotKey is not null
            && catalogs.SlotMainStatKeys.TryGetValue(slotKey, out var slotAllowed))
        {
            mainStatKey = ResolveStatKey(catalogs, panel.MainStat, mainValueParsed ? mainPercent : null, slotAllowed);
        }

        if (mainStatKey is null)
        {
            problems.Add($"unknown main stat '{panel.MainStat}'");
        }
        else
        {
            if (slotKey is not null
                && catalogs.SlotMainStatKeys.TryGetValue(slotKey, out var allowed)
                && !allowed.Contains(mainStatKey, StringComparer.Ordinal))
            {
                problems.Add($"main stat '{mainStatKey}' is not valid for slot {slotKey}");
            }

            if (!mainValueParsed)
            {
                problems.Add($"main stat value '{panel.MainStatValue}' not recognised");
            }
            else if (CheckPercentFlag(catalogs, mainStatKey, mainPercent, problems, "main stat")
                && level is not null
                && rarityText is "S" or "A" or "B"
                && !DiscStatTables.MainStatValueMatches(rarityText, mainStatKey, level.Value, mainValue, mainPercent))
            {
                problems.Add($"main stat value '{panel.MainStatValue}' does not match {rarityText}-rank '{mainStatKey}' at level {level.Value}");
            }
        }

        // --- Substats.
        var substats = new List<ObservedSubstat>(panel.SubStats.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in panel.SubStats)
        {
            var key = ResolveStatKey(catalogs, row.Label, row.IsPercent, catalogs.SubStatKeys);
            if (key is null)
            {
                problems.Add($"unknown substat '{row.Label}'");
                continue;
            }

            if (!catalogs.IsKnownSubStatKey(key))
            {
                problems.Add($"'{key}' is not a valid substat");
                continue;
            }

            if (!seen.Add(key))
            {
                problems.Add($"duplicate substat '{key}'");
                continue;
            }

            if (mainStatKey is not null && string.Equals(key, mainStatKey, StringComparison.Ordinal))
            {
                problems.Add($"substat '{key}' equals the main stat");
                continue;
            }

            if (!CheckPercentFlag(catalogs, key, row.IsPercent, problems, $"substat '{key}'"))
            {
                continue;
            }

            if (rarityText is not ("S" or "A" or "B"))
            {
                continue;
            }

            if (!DiscStatTables.TryInferUpgrades(key, rarityText, row.NumericValue, row.IsPercent, out var upgrades))
            {
                problems.Add($"substat '{row.Label}' value '{row.Value}' does not fit {rarityText}-rank roll values");
                continue;
            }

            if (row.Counter is { } counter && counter + 1 != upgrades)
            {
                problems.Add($"substat '{row.Label}' shows +{counter} but '{row.Value}' implies {upgrades - 1} upgrade(s)");
                continue;
            }

            substats.Add(new ObservedSubstat(key, upgrades, row.NumericValue));
        }

        // --- Substats block sanity: a panel with missing rows is unreadable (fail closed).
        if (panel.SubStats.Count == 0)
        {
            problems.Add("no substats read");
        }
        else if (!panel.ReachedSetEffectHeading && panel.SubStats.Count < 4)
        {
            problems.Add($"only {panel.SubStats.Count} substat row(s) read and the Set Effect heading was not reached");
        }
        else if (!panel.ReachedSetEffectHeading && panel.SubStats.Count == 4)
        {
            // Four full rows read: the Set Effect heading cannot be looked for (it is below them).
        }
        else if (panel.ReachedSetEffectHeading && panel.SubStats.Count < 2)
        {
            problems.Add($"only {panel.SubStats.Count} substat row(s) read before the Set Effect heading");
        }

        if (substats.Count > 0 && rarityText is "S" or "A" or "B" && level is not null)
        {
            var total = 0;
            foreach (var substat in substats)
            {
                total += substat.Upgrades ?? 0;
            }

            var lower = DiscStatTables.TotalRollsLowerBound(rarityText, level.Value);
            var upper = DiscStatTables.TotalRollsUpperBound(rarityText, level.Value);
            if (lower is not null && upper is not null && (total < lower || total > upper))
            {
                problems.Add($"total substat rolls {total} outside expected {lower}..{upper} for {rarityText}-rank level {level.Value}");
            }
        }

        ObservedDisc? disc = null;
        if (problems.Count == 0
            && setKey is not null
            && slotKey is not null
            && level is not null
            && mainStatKey is not null
            && rarityText is "S" or "A" or "B")
        {
            disc = new ObservedDisc(
                setKey,
                slotKey,
                rarityText,
                level.Value,
                mainStatKey,
                substats,
                Location: string.Empty,
                Locked: false,
                Discarded: false);
        }

        return new DiscPanelInterpretation(disc, rarityText, problems);
    }

    /// <summary>
    /// Resolves an English set name to its catalog key. Exact (case/punctuation/space-insensitive)
    /// matches win; otherwise a conservative edit-distance match repairs OCR slips such as
    /// "Bloodwingo Nocturne" for "Bloodwing Nocturne". The closest catalog entry must be within
    /// the edit budget and at least two edits clearer than the runner-up, otherwise null is
    /// returned so unknown or ambiguous sets fail closed.
    /// </summary>
    public static string? ResolveSetKey(GameCatalogs catalogs, string? setName)
    {
        var key = DiscPanelText.NameKey(setName);
        if (key.Length == 0)
        {
            return null;
        }

        var candidates = new List<(string SetKey, int Distance)>(catalogs.DiscSetNames.Count);
        string? exact = null;
        var exactCount = 0;
        foreach (var (setKey, label) in catalogs.DiscSetNames)
        {
            var candidateKey = DiscPanelText.NameKey(label);
            if (candidateKey.Length == 0)
            {
                continue;
            }

            if (string.Equals(candidateKey, key, StringComparison.Ordinal))
            {
                exact = setKey;
                exactCount++;
            }

            candidates.Add((setKey, EditDistance(key, candidateKey)));
        }

        if (exactCount > 0)
        {
            // Ambiguous exact catalog entry: fail closed.
            return exactCount == 1 ? exact : null;
        }

        if (candidates.Count == 0)
        {
            return null;
        }

        candidates.Sort(static (left, right) =>
        {
            var byDistance = left.Distance.CompareTo(right.Distance);
            return byDistance != 0 ? byDistance : StringComparer.Ordinal.Compare(left.SetKey, right.SetKey);
        });
        var best = candidates[0];
        var maxEdits = key.Length >= 10 ? 2 : 1;
        if (best.Distance > maxEdits)
        {
            return null;
        }

        if (candidates.Count > 1 && candidates[1].Distance - best.Distance < 2)
        {
            return null;
        }

        return best.SetKey;
    }

    private static int EditDistance(string left, string right)
    {
        if (left.Length == 0)
        {
            return right.Length;
        }

        if (right.Length == 0)
        {
            return left.Length;
        }

        var previous = new int[right.Length + 1];
        var current = new int[right.Length + 1];
        for (var column = 0; column <= right.Length; column++)
        {
            previous[column] = column;
        }

        for (var row = 1; row <= left.Length; row++)
        {
            current[0] = row;
            for (var column = 1; column <= right.Length; column++)
            {
                var cost = left[row - 1] == right[column - 1] ? 0 : 1;
                current[column] = Math.Min(
                    Math.Min(previous[column] + 1, current[column - 1] + 1),
                    previous[column - 1] + cost);
            }

            (previous, current) = (current, previous);
        }

        return previous[right.Length];
    }

    /// <summary>
    /// Resolves an English stat label (e.g. "CRIT Rate", "HP%", "PEN", "DEF") to its stat key.
    /// The English detail panel omits the % on percent stat labels ("DEF" with value
    /// "14.4%" is <c>def_</c>), so <paramref name="isPercent"/> from the displayed value is
    /// used to tell flat and percent keys apart.
    /// </summary>
    /// <param name="restrictToKeys">
    /// Optional allowed key set (for example the slot's valid main stats) used to disambiguate
    /// labels such as "HP" that map to both a flat and a percent key.
    /// </param>
    public static string? ResolveStatKey(
        GameCatalogs catalogs,
        string? label,
        bool? isPercent = null,
        IReadOnlyCollection<string>? restrictToKeys = null)
    {
        var key = NormalizeStatLabel(label);
        if (key.Length == 0)
        {
            return null;
        }

        var keyWithoutPercent = key.TrimEnd('%');
        string? match = null;
        var exactAmbiguous = false;
        var candidates = new List<(string StatKey, int Distance)>();
        foreach (var (statKey, statLabel) in catalogs.StatLabels)
        {
            if (restrictToKeys is not null && !restrictToKeys.Contains(statKey, StringComparer.Ordinal))
            {
                continue;
            }

            var statIsPercent = statKey.EndsWith('_');
            if (isPercent is { } hint && hint != statIsPercent)
            {
                continue;
            }

            var normalizedLabel = NormalizeStatLabel(statLabel);
            var labelWithoutPercent = statIsPercent ? normalizedLabel.TrimEnd('%') : normalizedLabel;
            var labelMatches = string.Equals(normalizedLabel, key, StringComparison.Ordinal)
                || (statIsPercent && string.Equals(labelWithoutPercent, keyWithoutPercent, StringComparison.Ordinal));
            if (labelMatches)
            {
                if (match is not null)
                {
                    // Ambiguous catalog entry: fail closed.
                    exactAmbiguous = true;
                }
                else
                {
                    match = statKey;
                }

                continue;
            }

            candidates.Add((statKey, EditDistance(keyWithoutPercent, labelWithoutPercent)));
        }

        if (exactAmbiguous)
        {
            return null;
        }

        if (match is not null)
        {
            return match;
        }

        // Conservative OCR repair for stat labels ("AnomaiyProtlclency" -> Anomaly Proficiency).
        // Only when the displayed value's percent flag is known, so flat/percent pairs cannot be
        // confused, and only when one catalog label is clearly closest.
        if (!isPercent.HasValue || candidates.Count == 0)
        {
            return null;
        }

        candidates.Sort(static (left, right) =>
        {
            var byDistance = left.Distance.CompareTo(right.Distance);
            return byDistance != 0 ? byDistance : StringComparer.Ordinal.Compare(left.StatKey, right.StatKey);
        });
        var maxEdits = keyWithoutPercent.Length switch
        {
            >= 12 => 4,
            >= 8 => 2,
            >= 6 => 1,
            _ => 0
        };
        var best = candidates[0];
        if (best.Distance > maxEdits)
        {
            return null;
        }

        if (candidates.Count > 1 && candidates[1].Distance - best.Distance < 2)
        {
            return null;
        }

        return best.StatKey;
    }

    /// <summary>Lowercase letters/digits plus '%' (percent labels must stay distinct from flat labels).</summary>
    public static string NormalizeStatLabel(string? label)
    {
        var cleaned = DiscPanelText.Clean(label);
        if (cleaned.Length == 0)
        {
            return string.Empty;
        }

        var builder = new StringBuilder(cleaned.Length);
        foreach (var character in cleaned)
        {
            if (char.IsLetterOrDigit(character) || character == '%')
            {
                builder.Append(char.ToLowerInvariant(character));
            }
        }

        return builder.ToString();
    }

    private static int? ParseLevel(string text, string rarity, List<string> problems)
    {
        var cleaned = DiscPanelText.Clean(text);
        if (cleaned.Length == 0)
        {
            problems.Add("level not read");
            return null;
        }

        int level;
        var fraction = LevelFraction.Match(cleaned);
        if (fraction.Success
            && int.TryParse(fraction.Groups["level"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out level))
        {
            if (int.TryParse(fraction.Groups["max"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var maxLevel)
                && rarity is "S" or "A" or "B"
                && JobValidation.MaxLevelByRarity.TryGetValue(rarity, out var expectedMax)
                && maxLevel != expectedMax)
            {
                problems.Add($"level max {maxLevel} does not match {rarity}-rank cap {expectedMax}");
                return null;
            }
        }
        else
        {
            var single = LevelOnly.Match(cleaned);
            if (!single.Success
                || !int.TryParse(single.Groups["level"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out level))
            {
                problems.Add($"level '{cleaned}' not recognised");
                return null;
            }
        }

        if (rarity is "S" or "A" or "B"
            && JobValidation.MaxLevelByRarity.TryGetValue(rarity, out var cap)
            && level > cap)
        {
            problems.Add($"level {level} exceeds {rarity}-rank cap {cap}");
            return null;
        }

        return level;
    }

    private static bool CheckPercentFlag(GameCatalogs catalogs, string statKey, bool isPercent, List<string> problems, string what)
    {
        // Every percent stat key in the catalog ends with '_' and every flat stat key does not.
        var expectsPercent = statKey.EndsWith('_');
        if (expectsPercent != isPercent)
        {
            problems.Add($"{what} '{catalogs.StatLabel(statKey) ?? statKey}' has {(isPercent ? "a percent" : "no percent")} sign in the panel");
            return false;
        }

        return true;
    }
}
