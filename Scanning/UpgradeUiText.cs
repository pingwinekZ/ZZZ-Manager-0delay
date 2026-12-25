using System.Text;
using System.Text.RegularExpressions;

namespace ZZZManager.Scanning;

/// <summary>Parsing helpers for OCR text on the Enhance (disc upgrade) menu.</summary>
public static class UpgradeUiText
{
    private static readonly Regex XpPattern = new(
        @"(?<have>\d[\d,]*)\s*/\s*(?<need>\d[\d,]*)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>Slot-list bottom-right button that opens the upgrade menu.</summary>
    public static bool LooksLikeEnhanceButton(string? text)
    {
        var compact = Compact(text);
        if (compact.Length == 0)
        {
            return false;
        }

        return compact.Contains("enhanc", StringComparison.Ordinal)
            || HasWord(Tokens(text), "enhance", 2);
    }

    /// <summary>True when OCR reads the "Add until next stage" button (or a broken two-line OCR of it).</summary>
    public static bool LooksLikeAddUntilNextStage(string? text)
    {
        var compact = Compact(text);
        if (compact.Length == 0)
        {
            return false;
        }

        if (compact.Contains("until", StringComparison.Ordinal) && compact.Contains("stage", StringComparison.Ordinal))
        {
            return true;
        }

        if (compact.Contains("adduntil", StringComparison.Ordinal)
            || compact.Contains("nextstage", StringComparison.Ordinal))
        {
            return true;
        }

        var tokens = Tokens(text);
        return HasWord(tokens, "add", 1) && HasWord(tokens, "stage", 1)
            || HasWord(tokens, "until", 1) && HasWord(tokens, "next", 1);
    }

    /// <summary>True when OCR reads the "Upgrade" button label (and not the limit message or Add button).</summary>
    public static bool LooksLikeUpgradeButton(string? text)
    {
        var compact = Compact(text);
        if (compact.Length == 0)
        {
            return false;
        }

        if (LooksLikeAddUntilNextStage(text) || LooksLikeUpgradeLimit(text))
        {
            return false;
        }

        if (compact.Contains("upgrad", StringComparison.Ordinal) || compact.Contains("upgade", StringComparison.Ordinal))
        {
            return true;
        }

        // "Upgrade" is a single word; allow a small OCR slip.
        return compact.Length <= 9 && (compact.StartsWith("upg", StringComparison.Ordinal) || compact.StartsWith("ugp", StringComparison.Ordinal));
    }

    /// <summary>The grey message shown when the disc is at the level cap: "The Drive Disc has reached its upgrade limit."</summary>
    public static bool LooksLikeUpgradeLimit(string? text)
    {
        var compact = Compact(text);
        if (compact.Length == 0)
        {
            return false;
        }

        if (compact.Contains("upgradelimit", StringComparison.Ordinal)
            || compact.Contains("reacheditsupgrade", StringComparison.Ordinal)
            || compact.Contains("reachedthelimit", StringComparison.Ordinal))
        {
            return true;
        }

        var tokens = Tokens(text);
        return (HasWord(tokens, "reached", 2) || HasWord(tokens, "reach", 2))
            && (HasWord(tokens, "limit", 2) || HasWord(tokens, "upgrade", 2))
            || (HasWord(tokens, "upgrade", 2) && HasWord(tokens, "limit", 2));
    }

    /// <summary>
    /// Hint line under the stat list: "Hold to add materials continuously" (nothing added yet),
    /// "Randomly boost 4 stat(s)" / "1 new stat(s). Randomly boost 5 stat(s)" (materials added).
    /// </summary>
    public static bool LooksLikeUpgradeHint(string? text)
    {
        var compact = Compact(text);
        if (compact.Length == 0)
        {
            return false;
        }

        if (compact.Contains("holdtoadd", StringComparison.Ordinal)
            || compact.Contains("continuously", StringComparison.Ordinal)
            || compact.Contains("randomlyboost", StringComparison.Ordinal)
            || compact.Contains("newstat", StringComparison.Ordinal)
            || compact.Contains("boost", StringComparison.Ordinal))
        {
            return true;
        }

        var tokens = Tokens(text);
        return HasWord(tokens, "boost", 2) || HasWord(tokens, "materials", 2) || HasWord(tokens, "continuously", 4);
    }

    /// <summary>
    /// Recognises the Enhance menu from its controls: the Add button label, the Upgrade button
    /// label or the status/hint line. Used to decide whether the menu is on screen.
    /// </summary>
    public static bool LooksLikeUpgradeMenu(string? addText, string? upgradeText, string? statusText)
    {
        return LooksLikeAddUntilNextStage(addText)
            || LooksLikeUpgradeButton(upgradeText)
            || LooksLikeUpgradeLimit(statusText)
            || LooksLikeUpgradeHint(statusText);
    }

    public static bool LooksLikeMax(string? text)
    {
        var compact = Compact(text);
        return compact.Contains("max", StringComparison.Ordinal) || HasWord(Tokens(text), "max", 1);
    }

    /// <summary>Parses the level shown in the progress bar (left = current level, right = level after upgrade).</summary>
    public static bool TryParseLevel(string? text, out int level)
    {
        level = 0;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var normalized = NormalizeText(text);
        var digits = new StringBuilder();
        foreach (var ch in normalized)
        {
            if (char.IsDigit(ch))
            {
                digits.Append(ch);
            }
            else if (digits.Length > 0)
            {
                // Stop at the first separator so "3 / 1440" does not become 31440.
                break;
            }
        }

        if (digits.Length is < 1 or > 2)
        {
            return false;
        }

        if (!int.TryParse(digits.ToString(), out var value) || value is < 0 or > 15)
        {
            return false;
        }

        level = value;
        return true;
    }

    /// <summary>Parses the XP text in the middle of the bar ("0 / 1440", "45800 / 7200").</summary>
    public static bool TryParseXp(string? text, out long have, out long need)
    {
        have = 0;
        need = 0;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var normalized = NormalizeText(text);
        var match = XpPattern.Match(normalized);
        if (!match.Success)
        {
            return false;
        }

        var haveText = match.Groups["have"].Value.Replace(",", string.Empty);
        var needText = match.Groups["need"].Value.Replace(",", string.Empty);
        return long.TryParse(haveText, out have) && long.TryParse(needText, out need);
    }

    /// <summary>
    /// Parses an Enhance menu counter "left/right". EXP materials show selected/owned; Credits
    /// show owned/required. Returns false when the two numbers cannot be read.
    /// </summary>
    public static bool TryParseCounter(string? text, out long left, out long right)
    {
        left = 0;
        right = 0;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var match = XpPattern.Match(NormalizeText(text));
        if (!match.Success)
        {
            return false;
        }

        return long.TryParse(match.Groups["have"].Value.Replace(",", string.Empty), out left)
            && long.TryParse(match.Groups["need"].Value.Replace(",", string.Empty), out right);
    }

    private static string NormalizeText(string text)
    {
        string normalized;
        try
        {
            normalized = text.Normalize(NormalizationForm.FormKC);
        }
        catch (ArgumentException)
        {
            normalized = text;
        }

        return normalized.Trim();
    }

    private static string Compact(string? text)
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
        // Length mismatch is never a small OCR slip. Return a sentinel far above every caller's
        // tolerance so a short noise token (for example "for") cannot match a long word such as
        // "continuously".
        if (Math.Abs(a.Length - b.Length) > 2)
        {
            return 99;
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
