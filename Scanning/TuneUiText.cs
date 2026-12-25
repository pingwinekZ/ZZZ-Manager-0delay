using System.Text;
using System.Text.RegularExpressions;
using ZZZManager.Core;

namespace ZZZManager.Scanning;

public enum TrackDialogButton
{
    Unknown,
    Cancel,
    Replace,
}

/// <summary>Parsing helpers for OCR text on the Drive Disc Customization (tuning) screens.</summary>
public static class TuneUiText
{
    public static TrackDialogButton ParseTrackDialogButton(string? text)
    {
        var compact = Compact(text);
        if (compact.Length == 0)
        {
            return TrackDialogButton.Unknown;
        }

        if (compact.Contains("replace", StringComparison.Ordinal))
        {
            return TrackDialogButton.Replace;
        }

        if (compact.Contains("cancel", StringComparison.Ordinal))
        {
            return TrackDialogButton.Cancel;
        }

        return TrackDialogButton.Unknown;
    }

    public static bool LooksLikeTrackSettings(string? text)
    {
        var tokens = Tokens(text);
        return HasWord(tokens, "track", 1) && HasWord(tokens, "settings", 2)
            || Compact(text).Contains("tracksettings", StringComparison.Ordinal);
    }

    public static bool LooksLikeStatsSelection(string? text)
    {
        var tokens = Tokens(text);
        return HasWord(tokens, "stats", 1) && (HasWord(tokens, "selection", 2) || HasWord(tokens, "select", 2));
    }

    public static bool LooksLikeCustomizationMain(string? text)
    {
        var compact = Compact(text);
        var tokens = Tokens(text);
        return compact.Contains("partition", StringComparison.Ordinal) || HasWord(tokens, "partition", 2);
    }

    /// <summary>
    /// Confirmation prompt shown after pressing Tune with an oriented main stat:
    /// "Main Stat Oriented: CRIT Rate" / "Consume the above materials to obtain ...".
    /// </summary>
    public static bool LooksLikeMainStatConfirm(string? text)
    {
        var compact = Compact(text);
        if (compact.Length == 0)
        {
            return false;
        }

        if (compact.Contains("oriented", StringComparison.Ordinal)
            || compact.Contains("mainstatorient", StringComparison.Ordinal))
        {
            return true;
        }

        return compact.Contains("consume", StringComparison.Ordinal)
            && compact.Contains("materials", StringComparison.Ordinal);
    }

    public static bool LooksLikeTuningResults(string? text)
    {
        var tokens = Tokens(text);
        return HasWord(tokens, "results", 1)
            || Compact(text).Contains("tuningresults", StringComparison.Ordinal);
    }

    public static bool LooksLikeSkip(string? text)
    {
        var compact = Compact(text);
        if (compact.Length == 0 || compact.Length > 8)
        {
            return false;
        }

        var tokens = Tokens(text);
        return string.Equals(compact, "skip", StringComparison.Ordinal) || HasWord(tokens, "skip", 1);
    }

    public static bool IsRandomPartition(string? text)
    {
        var compact = Compact(text);
        if (compact.Contains("random", StringComparison.Ordinal))
        {
            return true;
        }

        return HasWord(Tokens(text), "random", 1);
    }

    /// <summary>True when OCR text on a result button reads "Return" (allows a small OCR slip).</summary>
    public static bool LooksLikeReturnButton(string? text)
    {
        var compact = Compact(text);
        if (compact.Length == 0)
        {
            return false;
        }

        if (compact.Contains("return", StringComparison.Ordinal)
            || compact.Contains("retum", StringComparison.Ordinal)
            || compact.Contains("retur", StringComparison.Ordinal))
        {
            return true;
        }

        return compact.Length <= 8 && compact.StartsWith("ret", StringComparison.Ordinal);
    }

    /// <summary>True when OCR text on the bottom-left result button reads "Tune ... x 01" (Tune Again).</summary>
    public static bool LooksLikeRepeatButton(string? text)
    {
        var compact = Compact(text);
        if (compact.Length == 0 || LooksLikeReturnButton(text))
        {
            return false;
        }

        return compact.Contains("tune", StringComparison.Ordinal)
            || compact.Contains("partit", StringComparison.Ordinal)
            || compact.Contains("01", StringComparison.Ordinal)
            || compact.Contains("again", StringComparison.Ordinal);
    }

    /// <summary>Sanity check for the partition description line under the wheel.</summary>
    public static bool LooksLikePartitionDescription(string? text)
    {
        var compact = Compact(text);
        if (compact.Contains("partition", StringComparison.Ordinal)
            || compact.Contains("guaranteed", StringComparison.Ordinal))
        {
            return true;
        }

        var tokens = Tokens(text);
        return HasWord(tokens, "partition", 2)
            || (HasWord(tokens, "drive", 1) && HasWord(tokens, "disc", 1));
    }

    /// <summary>Parses the "Sub-Stats n/2" counter; returns null when it cannot be read.</summary>
    public static int? ParseSubstatCount(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var match = Regex.Match(text, @"([0-2])\s*/\s*2");
        if (match.Success)
        {
            return int.Parse(match.Groups[1].Value);
        }

        var compact = Compact(text);
        var compactMatch = Regex.Match(compact, @"([0-2])/2");
        return compactMatch.Success ? int.Parse(compactMatch.Groups[1].Value) : null;
    }

    /// <summary>
    /// Parses a non-negative balance or cost number from OCR text. Accepts digits separated by
    /// spaces (leading zeros are ignored, as on the top-bar balances); returns null for any
    /// other character or when the number is too long.
    /// </summary>
    public static long? ParseNumber(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var digits = new StringBuilder();
        foreach (var ch in text.Trim())
        {
            if (ch is >= '0' and <= '9')
            {
                digits.Append(ch);
            }
            else if (!char.IsWhiteSpace(ch) && ch != ',')
            {
                return null;
            }
        }

        if (digits.Length is < 1 or > 9)
        {
            return null;
        }

        return long.TryParse(digits.ToString(), out var value) ? value : null;
    }

    /// <summary>English button label shown in the game's Stats Selection grids for a stat key.</summary>
    public static string StatDisplayLabel(GameCatalogs catalogs, string key)
    {
        var label = catalogs.StatLabel(key) ?? key;
        return label.EndsWith("%", StringComparison.Ordinal)
            ? "Percent " + label[..^1]
            : label;
    }

    /// <summary>
    /// Matches an OCR'd stat button label to a catalog stat key. Handles the game's "Percent X"
    /// labels for percent stats and small OCR slips; returns null when ambiguous or unreadable.
    /// </summary>
    public static string? MatchStatKey(GameCatalogs catalogs, string? text, IEnumerable<string>? allowedKeys = null)
    {
        var normalized = Normalize(text);
        if (normalized.Length == 0)
        {
            return null;
        }

        var keys = (allowedKeys ?? catalogs.StatLabels.Keys)
            .Where(key => catalogs.StatLabels.ContainsKey(key))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        foreach (var key in keys)
        {
            foreach (var alias in Aliases(catalogs, key))
            {
                if (string.Equals(normalized, alias, StringComparison.Ordinal))
                {
                    return key;
                }
            }
        }

        string? bestKey = null;
        var bestDistance = int.MaxValue;
        var bestLength = 0;
        var tie = false;
        foreach (var key in keys)
        {
            foreach (var alias in Aliases(catalogs, key))
            {
                if (alias.Length < 4)
                {
                    continue;
                }

                var distance = Distance(normalized, alias);
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    bestKey = key;
                    bestLength = alias.Length;
                    tie = false;
                }
                else if (distance == bestDistance && !string.Equals(key, bestKey, StringComparison.Ordinal))
                {
                    tie = true;
                }
            }
        }

        var limit = bestLength >= 12 ? 2 : bestLength >= 8 ? 1 : 0;
        if (bestKey is not null && !tie && bestDistance <= limit)
        {
            return bestKey;
        }

        // Partial OCR: one side contains the other, unique and long enough (e.g. "Anomaly" lines).
        if (normalized.Length >= 5)
        {
            string? partialKey = null;
            var partialCount = 0;
            foreach (var key in keys)
            {
                foreach (var alias in Aliases(catalogs, key))
                {
                    if (alias.Length < 5)
                    {
                        continue;
                    }

                    if (alias.Contains(normalized, StringComparison.Ordinal)
                        || normalized.Contains(alias, StringComparison.Ordinal))
                    {
                        if (!string.Equals(key, partialKey, StringComparison.Ordinal))
                        {
                            partialKey = key;
                            partialCount++;
                        }
                    }
                }
            }

            if (partialCount == 1)
            {
                return partialKey;
            }
        }

        return null;
    }

    private static IEnumerable<string> Aliases(GameCatalogs catalogs, string key)
    {
        yield return Normalize(StatDisplayLabel(catalogs, key));
        var label = catalogs.StatLabel(key);
        if (!string.IsNullOrWhiteSpace(label) && !label.EndsWith("%", StringComparison.Ordinal))
        {
            yield return Normalize(label);
        }
    }

    private static string Normalize(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            if (char.IsLetterOrDigit(ch))
            {
                builder.Append(char.ToLowerInvariant(ch));
            }
        }

        return builder.ToString();
    }

    private static string Compact(string? text)
    {
        return Normalize(text);
    }

    private static List<string> Tokens(string? text)
    {
        var tokens = new List<string>();
        if (string.IsNullOrEmpty(text))
        {
            return tokens;
        }

        var current = new StringBuilder();
        foreach (var ch in text)
        {
            if (char.IsLetter(ch))
            {
                current.Append(char.ToLowerInvariant(ch));
            }
            else if (current.Length > 0)
            {
                tokens.Add(current.ToString());
                current.Clear();
            }
        }

        if (current.Length > 0)
        {
            tokens.Add(current.ToString());
        }

        return tokens;
    }

    private static bool HasWord(IReadOnlyList<string> tokens, string word, int maxDistance)
    {
        foreach (var token in tokens)
        {
            if (string.Equals(token, word, StringComparison.Ordinal) || Distance(token, word) <= maxDistance)
            {
                return true;
            }
        }

        return false;
    }

    private static int Distance(string a, string b)
    {
        if (Math.Abs(a.Length - b.Length) > 2)
        {
            return 3;
        }

        var previous = new int[b.Length + 1];
        var current = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++)
        {
            previous[j] = j;
        }

        for (var i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + cost);
            }

            (previous, current) = (current, previous);
        }

        return previous[b.Length];
    }
}
