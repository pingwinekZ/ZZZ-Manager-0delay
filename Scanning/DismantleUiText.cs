using System.Text;
using System.Text.RegularExpressions;

namespace ZZZManager.Scanning;

/// <summary>Parsing helpers for OCR text on the Dismantle Drive Discs screens.</summary>
public static class DismantleUiText
{
    private static readonly Regex CountPattern = new(
        @"(?<sel>\d+)\s*/\s*(?<cap>\d+)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex TrailingCountPattern = new(
        @"(?<count>\d+)\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>
    /// True when OCR reads a storage tab title, such as "Drive Disc Storage [2003/3000]" or
    /// "W-Engine Storage [312/2000]".
    /// </summary>
    public static bool LooksLikeStorageTabTitle(string? text)
    {
        var compact = Compact(text);
        if (compact.Length == 0)
        {
            return false;
        }

        return compact.Contains("storag", StringComparison.Ordinal)
            || compact.Contains("starag", StringComparison.Ordinal);
    }

    /// <summary>
    /// True when OCR reads a storage tab title other than Drive Disc Storage (for example
    /// "W-Engine Storage"). The Drive Disc tab must be clicked to reach the Drive Disc storage.
    /// </summary>
    public static bool LooksLikeOtherStorageTitle(string? text)
    {
        if (!LooksLikeStorageTabTitle(text))
        {
            return false;
        }

        var compact = Compact(text);
        return !compact.Contains("drivedisc", StringComparison.Ordinal)
            && !compact.Contains("discstorag", StringComparison.Ordinal);
    }

    /// <summary>
    /// Dismantle Drive Discs screen title, e.g. "Dismantle Drive Discs 19/300". Parses the selected
    /// count and the capacity from the title.
    /// </summary>
    public static bool LooksLikeDismantleScreenTitle(string? text, out int selected, out int capacity)
    {
        selected = 0;
        capacity = 0;
        var compact = Compact(text);
        if (compact.Length == 0
            || !compact.Contains("dismant", StringComparison.Ordinal)
            || !compact.Contains("disc", StringComparison.Ordinal))
        {
            return false;
        }

        var match = CountPattern.Match(text ?? string.Empty);
        if (!match.Success
            || !int.TryParse(match.Groups["sel"].Value, out selected)
            || !int.TryParse(match.Groups["cap"].Value, out capacity))
        {
            selected = 0;
            capacity = 0;
            return false;
        }

        return capacity > 0 && selected >= 0;
    }

    /// <summary>
    /// Bottom-left button on the Dismantle Drive Discs screen: "Quick Select" (or "Deselect" when
    /// discs are selected). Only "Quick Select" opens the dialog.
    /// </summary>
    public static bool LooksLikeQuickSelectButton(string? text)
    {
        var compact = Compact(text);
        if (compact.Length == 0 || compact.StartsWith("deselect", StringComparison.Ordinal))
        {
            return false;
        }

        if (!compact.Contains("select", StringComparison.Ordinal) && !compact.Contains("selec", StringComparison.Ordinal))
        {
            return false;
        }

        return compact.Contains("quick", StringComparison.Ordinal)
            || compact.Contains("auick", StringComparison.Ordinal)
            || compact.Contains("qulck", StringComparison.Ordinal)
            || HasWord(Tokens(text), "quick", 1);
    }

    /// <summary>The "Dismantle" button label (entry buttons and the bottom-right dismantle button).</summary>
    public static bool LooksLikeDismantleButton(string? text)
    {
        var compact = Compact(text);
        if (compact.Length == 0)
        {
            return false;
        }

        if (compact.Contains("dismant", StringComparison.Ordinal))
        {
            return true;
        }

        foreach (var token in Tokens(text))
        {
            if (Math.Abs(token.Length - 9) <= 2 && Distance(token, "dismantle") <= 2)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Title of the Quick Select dialog ("Quick Select").</summary>
    public static bool LooksLikeQuickSelectDialogTitle(string? text)
    {
        var compact = Compact(text);
        if (compact.Length == 0 || compact.StartsWith("deselect", StringComparison.Ordinal))
        {
            return false;
        }

        return (compact.Contains("quick", StringComparison.Ordinal)
                || compact.Contains("auick", StringComparison.Ordinal)
                || HasWord(Tokens(text), "quick", 2))
            && (compact.Contains("select", StringComparison.Ordinal) || compact.Contains("selec", StringComparison.Ordinal));
    }

    /// <summary>Button inside the Quick Select dialog: "Select all discarded".</summary>
    public static bool LooksLikeSelectAllDiscarded(string? text)
    {
        var compact = Compact(text);
        if (compact.Length == 0)
        {
            return false;
        }

        if (!compact.Contains("select", StringComparison.Ordinal) && !compact.Contains("selec", StringComparison.Ordinal))
        {
            return false;
        }

        if (compact.Contains("discard", StringComparison.Ordinal)
            || compact.Contains("icard", StringComparison.Ordinal)
            || compact.Contains("carded", StringComparison.Ordinal))
        {
            return true;
        }

        foreach (var token in Tokens(text))
        {
            if (Distance(token, "discarded") <= 2 || Distance(token, "discard") <= 2)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Parses "Drive Discs that meet the above conditions: 19" in the Quick Select dialog. Returns
    /// the number at the end of the line; false when the line is not that counter.
    /// </summary>
    public static bool TryParseConditionCount(string? text, out int count)
    {
        count = 0;
        var compact = Compact(text);
        if (compact.Length == 0 || !compact.Contains("disc", StringComparison.Ordinal))
        {
            return false;
        }

        var match = TrailingCountPattern.Match((text ?? string.Empty).Trim());
        return match.Success
            && int.TryParse(match.Groups["count"].Value, out count)
            && count >= 0;
    }

    /// <summary>
    /// Confirmation prompt shown after pressing Dismantle when S-Rank discs are selected:
    /// line 1 "There are S-Rank Drive Discs among those selected." and line 2 "Dismantle?".
    /// </summary>
    public static bool LooksLikeConfirmPrompt(string? line1, string? line2)
    {
        var first = Compact(line1);
        var second = Compact(line2);
        var all = first + second;
        if (all.Length == 0 || !all.Contains("dismant", StringComparison.Ordinal))
        {
            return false;
        }

        return all.Contains("selected", StringComparison.Ordinal)
            || all.Contains("among", StringComparison.Ordinal)
            || (second.Length > 0 && second.StartsWith("dismant", StringComparison.Ordinal));
    }

    /// <summary>Confirm button label ("Confirm", also accepts OCR slips such as "confim" or "confi").</summary>
    public static bool LooksLikeConfirmButton(string? text)
    {
        var compact = Compact(text);
        if (compact.Length == 0 || compact.StartsWith("cancel", StringComparison.Ordinal))
        {
            return false;
        }

        if (compact.StartsWith("conf", StringComparison.Ordinal))
        {
            return compact.Length >= 4;
        }

        foreach (var token in Tokens(text))
        {
            if (Distance(token, "confirm") <= 2)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>"Obtained" title shown after the discs are dismantled.</summary>
    public static bool LooksLikeObtainedTitle(string? text)
    {
        var compact = Compact(text);
        if (compact.Length == 0)
        {
            return false;
        }

        if (compact.Contains("obtain", StringComparison.Ordinal) || compact.Contains("obtam", StringComparison.Ordinal))
        {
            return true;
        }

        foreach (var token in Tokens(text))
        {
            if (Distance(token, "obtained") <= 2)
            {
                return true;
            }
        }

        return false;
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
