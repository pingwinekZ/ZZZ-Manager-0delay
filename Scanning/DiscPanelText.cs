using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ZZZManager.Scanning;

/// <summary>Disc name and drive-disc slot parsed from the detail-panel title.</summary>
public readonly record struct ParsedDiscTitle(string SetName, int? Slot, string Raw)
{
    /// <summary>Whitespace- and punctuation-insensitive key used to match OCR text to catalogs.</summary>
    public string NameKey => DiscPanelText.NameKey(SetName);
}

/// <summary>
/// One substat row: label (without the optional "+n" upgrade counter), displayed value and the
/// OCR'd upgrade counter when present (<c>+3</c> means three level-up rolls, so four total rolls).
/// </summary>
public readonly record struct ParsedSubStat(string Label, string Value, double NumericValue, bool IsPercent, int? Counter = null);

/// <summary>Structured view of an OCR'd disc detail panel.</summary>
public sealed record ParsedDiscPanel(
    ParsedDiscTitle Title,
    string Level,
    string MainStat,
    string MainStatValue,
    IReadOnlyList<ParsedSubStat> SubStats,
    bool ReachedSetEffectHeading);

/// <summary>
/// Normalizes English disc detail-panel OCR text. Handles the two recurring PP-OCRv5 issues:
/// <list type="bullet">
/// <item>The bracket slot suffix after the set name can lose or misread its closing bracket
/// (<c>Feathered Fate [51</c>, <c>Woodpecker Electro[6l</c>), so the trailing <c>]</c> is repaired
/// and the slot number extracted.</item>
/// <item>Level-0 discs can have only three substats. The fourth row then shows the
/// <c>Set Effect</c> heading and an empty value, which must be treated as "no fourth substat"
/// instead of a stat named "Set Effect".</item>
/// </list>
/// </summary>
public static class DiscPanelText
{
    private static readonly Regex UpgradeSuffix = new(
        @"^(?<name>.*?)\s*\+\s*(?<upgrades>\d{1,2})\s*[^\p{L}\p{N}]*\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex NumberValue = new(
        @"^(?<number>\d+(?:[.,]\d+)?)\s*(?<percent>%)?$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex Whitespace = new(
        @"\s+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex ThousandsSeparator = new(
        @"^\d{1,3}(?:,\d{3})+$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // Stray punctuation PP-OCRv5 sometimes puts around a value (" :550 ", "550|", full-width
    // "：550"). Only non-numeric punctuation is stripped; digits, signs, decimal/thousands
    // separators and '%' stay untouched so malformed values still fail closed.
    private static readonly char[] ValueEdgeNoise =
    [
        ':', ';', '\'', '"', '|', '!', '`', '~', '^', '_', '*', '=', '[', ']', '{', '}',
        '(', ')', '、', '。', '·', '•', '–', '—', '―', '“', '”', '‘', '’', '«', '»',
    ];

    public static string Clean(string? text)
    {
        return string.IsNullOrWhiteSpace(text) ? string.Empty : Whitespace.Replace(text, " ").Trim();
    }

    /// <summary>Lowercase letters/digits only; OCR word-spacing differences ("Bunnyin" vs "Bunny in") disappear.</summary>
    public static string NameKey(string? text)
    {
        var cleaned = Clean(text);
        if (cleaned.Length == 0)
        {
            return string.Empty;
        }

        var builder = new StringBuilder(cleaned.Length);
        foreach (var character in cleaned)
        {
            if (char.IsLetterOrDigit(character))
            {
                builder.Append(char.ToLowerInvariant(character));
            }
        }

        return builder.ToString();
    }

    /// <summary>
    /// Parses the detail-panel title into the set name and its bracketed slot number.
    /// OCR may read the closing bracket as <c>1</c>, <c>l</c> or <c>|</c>, or drop it.
    /// </summary>
    public static ParsedDiscTitle ParseTitle(string? raw)
    {
        var text = Clean(raw);
        if (text.Length == 0)
        {
            return new ParsedDiscTitle(string.Empty, null, text);
        }

        var open = text.LastIndexOfAny(['[', '(']);
        if (open < 0)
        {
            // OCR sometimes drops only the opening bracket ("FeatheredFate 1]") or the slot digit
            // inside it ("FeatheredFate ]"). Handle a surviving closing bracket without an opening.
            if (text.Length > 1 && text[^1] is ']' or ')' or '}' or '】')
            {
                var beforeClose = text[..^1].TrimEnd();
                var tokenStart = FindTrailingSlotTokenStart(beforeClose);
                if (tokenStart >= 0
                    && TryParseSlotToken(beforeClose[tokenStart..], out var trailingSlot))
                {
                    var trailingName = beforeClose[..tokenStart].TrimEnd();
                    if (trailingName.Length > 0)
                    {
                        return new ParsedDiscTitle(trailingName, trailingSlot, text);
                    }
                }

                if (beforeClose.Length > 0 && tokenStart < 0)
                {
                    return new ParsedDiscTitle(beforeClose, null, text);
                }
            }

            return new ParsedDiscTitle(text, null, text);
        }

        var name = text[..open].TrimEnd();
        var tail = text[(open + 1)..].Trim();
        if (tail.Length == 0)
        {
            return new ParsedDiscTitle(name.Length > 0 ? name : text, null, text);
        }

        // Strip a real closing bracket, or a closing bracket misread as a trailing 1/l/I/| after
        // at least one digit. A lone trailing '1' (e.g. "[1" with no closing bracket) is kept as
        // the slot digit.
        var body = tail;
        var last = body[^1];
        if (last is ']' or ')' or '}' or '】')
        {
            body = body[..^1].TrimEnd();
        }
        else if (body.Length >= 2 && last is ('1' or 'l' or 'I' or '|' or 'i') && IsSlotDigit(body[^2]))
        {
            body = body[..^1].TrimEnd();
        }

        int? slot = null;
        if (TryParseSlotToken(body, out var parsed))
        {
            slot = parsed;
        }
        else if (body.Any(character => !char.IsWhiteSpace(character)))
        {
            // Not a numeric bracket suffix: keep the whole title as the set name.
            return new ParsedDiscTitle(text, null, text);
        }

        return new ParsedDiscTitle(name.Length > 0 ? name : text, slot, text);
    }

    /// <summary>
    /// Finds the start of a trailing slot token before a stray closing bracket, e.g. the "1" in
    /// "FeatheredFate 1". Rejects tokens glued to an ordinary word that are not digits, so a name
    /// ending in "l" is not mistaken for slot 1.
    /// </summary>
    private static int FindTrailingSlotTokenStart(string text)
    {
        var end = text.Length - 1;
        while (end >= 0 && char.IsWhiteSpace(text[end]))
        {
            end--;
        }

        if (end < 0)
        {
            return -1;
        }

        var start = end;
        while (start >= 0 && end - start + 1 < 2 && IsSlotTokenChar(text[start]))
        {
            start--;
        }

        start++;
        var length = end - start + 1;
        if (length <= 0 || !IsSlotTokenChar(text[start]))
        {
            return -1;
        }

        if (start > 0 && !char.IsWhiteSpace(text[start - 1]) && !char.IsDigit(text[start]))
        {
            return -1;
        }

        return start;
    }

    private static bool TryParseSlotToken(string body, out int slot)
    {
        slot = 0;
        var digits = new StringBuilder(body.Length);
        foreach (var character in body)
        {
            if (char.IsWhiteSpace(character))
            {
                continue;
            }

            if (character is >= '0' and <= '9')
            {
                digits.Append(character);
            }
            else if (character is 'O' or 'o' or 'Q')
            {
                digits.Append('0');
            }
            else if (character is 'l' or 'I' or '|' or 'i')
            {
                digits.Append('1');
            }
            else
            {
                return false;
            }
        }

        return digits.Length is >= 1 and <= 2
            && int.TryParse(digits.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
            && parsed is >= 1 and <= 6
            && (slot = parsed) != 0;
    }

    private static bool IsSlotTokenChar(char character)
        => char.IsDigit(character) || character is 'O' or 'o' or 'Q' or 'l' or 'I' or '|' or 'i';

    /// <summary>Removes the orange upgrade counter suffix (e.g. "HP +2" → "HP") from a substat label.</summary>
    public static string StripUpgradeCounter(string? label)
    {
        var cleaned = Clean(label);
        if (cleaned.Length == 0)
        {
            return string.Empty;
        }

        var match = UpgradeSuffix.Match(cleaned);
        return match.Success ? match.Groups["name"].Value.TrimEnd() : cleaned;
    }

    /// <summary>Reads the orange "+n" upgrade counter from a substat label when OCR kept it.</summary>
    public static bool TryParseUpgradeCounter(string? label, out int counter)
    {
        counter = 0;
        var cleaned = Clean(label);
        if (cleaned.Length == 0)
        {
            return false;
        }

        var match = UpgradeSuffix.Match(cleaned);
        return match.Success
            && int.TryParse(match.Groups["upgrades"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out counter);
    }

    /// <summary>True when the OCR text is the "Set Effect" heading (including truncated "et Effect").</summary>
    public static bool IsSetEffectHeading(string? label)
    {
        var key = NameKey(label);
        return key.Length > 0 && key.Contains("effect", StringComparison.Ordinal);
    }

    public static bool TryParseStatValue(string? text, out double value, out bool percent)
    {
        value = 0;
        percent = false;
        var cleaned = Clean(text);
        if (cleaned.Length == 0)
        {
            return false;
        }

        // The Chinese PP-OCRv5 model occasionally emits full-width digits or punctuation
        // (U+FF1A '：' before "550", U+FF05 '％'). NFKC maps those to their ASCII forms.
        cleaned = Clean(cleaned.Normalize(NormalizationForm.FormKC)).Trim(ValueEdgeNoise);
        if (cleaned.Length == 0)
        {
            return false;
        }

        var match = NumberValue.Match(cleaned);
        if (!match.Success)
        {
            return false;
        }

        percent = match.Groups["percent"].Success;
        var number = match.Groups["number"].Value;
        // The game writes thousands with a comma ("2,200"), while a decimal comma is rare OCR
        // noise ("4,8%"). A comma followed by exactly three digits is a thousands separator.
        if (ThousandsSeparator.IsMatch(number))
        {
            number = number.Replace(",", string.Empty);
        }
        else
        {
            number = number.Replace(',', '.');
        }

        return double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    /// <summary>
    /// Parses the four substat rows in display order. Rows after the first invalid/absent row are
    /// ignored, so a level-0 disc with three substats (fourth row = "Set Effect" heading and an
    /// empty value) yields exactly three substats.
    /// </summary>
    public static IReadOnlyList<ParsedSubStat> ParseSubStats(IEnumerable<(string Label, string Value)> rows)
    {
        var result = new List<ParsedSubStat>(4);
        foreach (var (label, value) in rows)
        {
            if (IsSetEffectHeading(label) || !TryParseStatValue(value, out var number, out var percent))
            {
                break;
            }

            var baseLabel = StripUpgradeCounter(label);
            if (baseLabel.Length == 0)
            {
                break;
            }

            int? counter = TryParseUpgradeCounter(label, out var parsedCounter) ? parsedCounter : null;
            result.Add(new ParsedSubStat(baseLabel, Clean(value), number, percent, counter));
        }

        return result;
    }

    /// <summary>Parses the whole detail panel from a key → OCR text lookup (keys as in scan_profiles.json).</summary>
    public static ParsedDiscPanel ParsePanel(Func<string, string?> textForKey)
    {
        string Get(string key) => Clean(textForKey(key));
        var rows = new List<(string Label, string Value)>(4);
        for (var index = 1; index <= 4; index++)
        {
            rows.Add((Get($"subStat{index}"), Get($"subStatValue{index}")));
        }

        var reachedSetEffect = IsSetEffectHeading(Get("subStat4"));
        return new ParsedDiscPanel(
            ParseTitle(textForKey("name")),
            Get("level"),
            Get("mainStat"),
            Get("mainStatValue"),
            ParseSubStats(rows),
            reachedSetEffect);
    }

    private static bool IsSlotDigit(char character) => character is >= '0' and <= '9' or 'O' or 'o' or 'l' or 'I' or '|';
}
