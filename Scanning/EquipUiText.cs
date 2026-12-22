using System.Drawing;
using ZZZManager.Calibration;

namespace ZZZManager.Scanning;

/// <summary>Bottom middle action button label in the agent Equipment slot list.</summary>
public enum EquipActionButton
{
    Unknown,
    Equip,
    Replace,
    Remove,
}

/// <summary>Parsing helpers for OCR text used by M5 equip execution.</summary>
public static class EquipUiText
{
    public static EquipActionButton ParseActionButton(string? text)
    {
        var compact = Compact(text);
        if (compact.Length == 0)
        {
            return EquipActionButton.Unknown;
        }

        if (compact.Contains("remove", StringComparison.Ordinal))
        {
            return EquipActionButton.Remove;
        }

        if (compact.Contains("replace", StringComparison.Ordinal))
        {
            return EquipActionButton.Replace;
        }

        if (compact.Contains("equip", StringComparison.Ordinal)
            && !compact.Contains("equipment", StringComparison.Ordinal)
            && !compact.Contains("unequip", StringComparison.Ordinal))
        {
            return EquipActionButton.Equip;
        }

        return EquipActionButton.Unknown;
    }

    public static bool LooksLikeBottomTabs(string? text)
    {
        var compact = Compact(text);
        return compact.Contains("basestats", StringComparison.Ordinal)
            && compact.Contains("equipment", StringComparison.Ordinal);
    }

    /// <summary>
    /// C menu opened by the C hotkey: vertical Base / Skills / Equipment buttons (no Base Stats
    /// tab). Token matching tolerates OCR slips (e.g. "Skils", "Eqripment").
    /// </summary>
    public static bool LooksLikeCharacterMenu(string? text)
    {
        var tokens = Tokens(text);
        return HasWord(tokens, "base", 1)
            && HasWord(tokens, "skills", 2)
            && HasWord(tokens, "equipment", 2)
            && !HasWord(tokens, "stats", 1);
    }

    /// <summary>In-game world screen key hints (L Camera, Tab Shortcut Wheel).</summary>
    public static bool LooksLikeInGameScreen(string? text)
    {
        var tokens = Tokens(text);
        return HasWord(tokens, "camera", 2)
            && (HasWord(tokens, "shortcut", 2) || HasWord(tokens, "wheel", 2));
    }

    private static List<string> Tokens(string? text)
    {
        var tokens = new List<string>();
        if (string.IsNullOrEmpty(text))
        {
            return tokens;
        }

        var current = new System.Text.StringBuilder();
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

    public static bool LooksLikeSlotListBar(string? text)
    {
        var compact = Compact(text);
        return compact.Contains("enhance", StringComparison.Ordinal)
            || compact.Contains("compare", StringComparison.Ordinal)
            || (compact.Contains("unequip", StringComparison.Ordinal) && compact.Contains("remove", StringComparison.Ordinal));
    }

    public static bool IsOwnerSwitchPromptText(string? text)
    {
        var compact = Compact(text);
        if (compact.Contains("equippedby", StringComparison.Ordinal))
        {
            return true;
        }

        return compact.Contains("switch", StringComparison.Ordinal) && compact.Contains("equipped", StringComparison.Ordinal);
    }

    private static string Compact(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var builder = new System.Text.StringBuilder(text.Length);
        foreach (var ch in text)
        {
            if (char.IsLetterOrDigit(ch))
            {
                builder.Append(char.ToLowerInvariant(ch));
            }
        }

        return builder.ToString();
    }
}

/// <summary>Pixel probes for the agent Equipment screens.</summary>
public static class EquipScreenProbe
{
    private const int OwnerSwitchHalfBox = 30;

    /// <summary>
    /// True when the green Confirm icon of the owner-switch prompt is visible at the profile's
    /// <c>ownerSwitchConfirmIcon</c> point. Calibrated on the 2026-12-20 prompt capture (0.176
    /// green fraction) against other equipment captures (0.0).
    /// </summary>
    public static bool IsOwnerSwitchPromptShown(Bitmap frame, ScanProfile profile)
    {
        if (!profile.Points.TryGetValue("ownerSwitchConfirmIcon", out var center) || center.Length < 2)
        {
            return false;
        }

        var sx = frame.Width / (double)profile.StandardScreen[0];
        var sy = frame.Height / (double)profile.StandardScreen[1];
        var cx = (int)Math.Round(center[0] * sx);
        var cy = (int)Math.Round(center[1] * sy);
        var halfX = Math.Max(2, (int)Math.Round(OwnerSwitchHalfBox * sx));
        var halfY = Math.Max(2, (int)Math.Round(OwnerSwitchHalfBox * sy));
        var green = 0;
        var total = 0;
        for (var y = Math.Max(0, cy - halfY); y < Math.Min(frame.Height, cy + halfY); y++)
        {
            for (var x = Math.Max(0, cx - halfX); x < Math.Min(frame.Width, cx + halfX); x++)
            {
                var pixel = frame.GetPixel(x, y);
                total++;
                if (IsConfirmGreen(pixel))
                {
                    green++;
                }
            }
        }

        return total > 0 && green / (double)total >= 0.05;
    }

    public static bool IsConfirmGreen(Color pixel)
    {
        return pixel.G >= 130 && pixel.G - pixel.R >= 60 && pixel.G - pixel.B >= 40;
    }
}
