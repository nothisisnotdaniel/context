using System.Globalization;

namespace Context;

/// <summary>
/// The colours a custom theme (job 579) can change, and the built-in themes' values for them, as in <c>app.css</c>
/// (the light <c>:root</c> block, the dark block, Cream's frame block and Cream's card block). A key is the CSS variable
/// without <c>--</c>; a colour is <c>#rrggbb</c>, lower-case. <c>DesktopSourceTests</c> checks the table against
/// <c>app.css</c>, so the editor's start values never drift from the CSS. Job 583: <c>sidebar-text</c> and
/// <c>todo-text</c> are derived keys: <c>app.css</c> sets them to <c>var(--text)</c>, so without a value of their own
/// they follow the same set's <c>text</c>.
/// </summary>
internal static class ThemeColours
{
    /// <summary>The keys, in the editor's order.</summary>
    public static readonly IReadOnlyList<string> Keys =
    [
        "background", "panel", "frame", "text", "sidebar-text", "todo-text", "grey", "line", "accent", "accent-strong",
        "on-accent", "selected-row", "tag-bg", "tag-text", "red", "yellow",
    ];

    /// <summary>The key every derived key follows while it has no value of its own (job 583).</summary>
    public const string DerivedSource = "text";

    /// <summary>The derived keys (job 583): their built-in value is the same set's <c>text</c>, and they follow it.</summary>
    public static readonly IReadOnlyList<string> DerivedKeys = ["sidebar-text", "todo-text"];

    /// <summary>Whether <paramref name="key"/> is a derived key, which follows <see cref="DerivedSource"/>.</summary>
    public static bool IsDerived(string key) => DerivedKeys.Contains(key, StringComparer.Ordinal);

    // The values of each block, in the order of Keys without the derived keys (Table gives those the set's text).
    private static readonly IReadOnlyDictionary<string, string> Light = Table(
        "#ffffff", "#f5f5f7", "#f2f2f4", "#1d1d1f", "#6e6e73", "#d2d2d7", "#63b8ff", "#1a70bc", "#ffffff", "#e4e4e8",
        "#e3ecfa", "#1f4f99", "#d70015", "#8a6100");

    // The dark block sets no --accent, so it keeps the light one.
    private static readonly IReadOnlyDictionary<string, string> Dark = Table(
        "#1c1c1e", "#242426", "#111113", "#f5f5f7", "#98989d", "#3a3a3c", "#63b8ff", "#63b8ff", "#1c1c1e", "#2c2c2e",
        "#1a2a3c", "#a5d6ff", "#ff453a", "#ffd60a");

    private static readonly IReadOnlyDictionary<string, string> CreamFrame = Table(
        "#0d0d0f", "#1e1e20", "#0d0d0f", "#e5e5e7", "#9a9a9e", "#2a2a2c", "#ff6a5c", "#ff6a5c", "#0d0d0f", "#2a2a2c",
        "#1a2a3c", "#a5d6ff", "#ff453a", "#ffd60a");

    private static readonly IReadOnlyDictionary<string, string> CreamCard = Table(
        "#fefdfb", "#f0efec", "#f0efec", "#111111", "#6b6b70", "#e2e0dc", "#c4392b", "#c4392b", "#ffffff", "#e6e4df",
        "#e3ecfa", "#1f4f99", "#b8321f", "#8a6100");

    /// <summary>
    /// The built-in values of <paramref name="theme"/>: System gives the light set; <paramref name="card"/> picks
    /// Cream's card set (any other theme has one set only).
    /// </summary>
    public static IReadOnlyDictionary<string, string> BuiltIn(AppTheme theme, bool card = false) => theme switch
    {
        AppTheme.Dark => Dark,
        AppTheme.Cream => card ? CreamCard : CreamFrame,
        _ => Light,
    };

    /// <summary>Whether <paramref name="value"/> is exactly <c>#rrggbb</c> (hex digits in any case).</summary>
    public static bool IsColour(string? value)
    {
        if (value is null || value.Length != 7 || value[0] != '#')
        {
            return false;
        }

        for (int i = 1; i < 7; i++)
        {
            if (!char.IsAsciiHexDigit(value[i]))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Only the known keys of <paramref name="colours"/> whose value is a colour, lower-cased, in the order of
    /// <see cref="Keys"/>. Never throws; null gives an empty set.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Checked(IReadOnlyDictionary<string, string>? colours)
    {
        Dictionary<string, string> result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (colours is null)
        {
            return result;
        }

        foreach (string key in Keys)
        {
            if (colours.TryGetValue(key, out string? value) && IsColour(value))
            {
                result[key] = value!.ToLowerInvariant();
            }
        }

        return result;
    }

    /// <summary>
    /// The checked colours of <paramref name="colours"/> that differ from <paramref name="builtIn"/>, so a theme file
    /// holds only what its base doesn't. A derived key is kept only when it differs from the merged <c>text</c> of the
    /// same set (job 583), so one that equals it keeps following <c>text</c>.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Differing(
        IReadOnlyDictionary<string, string>? colours, IReadOnlyDictionary<string, string> builtIn)
    {
        Dictionary<string, string> result = new Dictionary<string, string>(StringComparer.Ordinal);
        string text = Merged(colours, builtIn)[DerivedSource];
        foreach ((string key, string value) in Checked(colours))
        {
            string start = IsDerived(key) ? text : builtIn[key];
            if (!string.Equals(start, value, StringComparison.Ordinal))
            {
                result[key] = value;
            }
        }

        return result;
    }

    /// <summary>
    /// The full set a picker starts from: each key's override in <paramref name="colours"/>, or else the built-in
    /// value; a derived key without an override (job 583) takes the merged <c>text</c> of the same set.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Merged(
        IReadOnlyDictionary<string, string>? colours, IReadOnlyDictionary<string, string> builtIn)
    {
        IReadOnlyDictionary<string, string> overrides = Checked(colours);
        Dictionary<string, string> result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string key in Keys)
        {
            result[key] = overrides.TryGetValue(key, out string? value) ? value : builtIn[key];
        }

        foreach (string key in DerivedKeys)
        {
            if (!overrides.ContainsKey(key))
            {
                result[key] = result[DerivedSource];
            }
        }

        return result;
    }

    /// <summary>The pairs the contrast warning checks: text, background and the pair's words.</summary>
    public static readonly (string Text, string Background, string Label)[] ContrastPairs =
    [
        ("text", "background", "Text on Background"),
        ("text", "panel", "Text on Panel"),
        ("grey", "background", "Muted text on Background"),
        ("grey", "panel", "Muted text on Panel"),
        ("accent-strong", "background", "Links on Background"),
        ("on-accent", "accent-strong", "Text on accent on Links"),
        ("sidebar-text", "background", "Sidebar text on Background"),
        ("todo-text", "background", "Todo text on Background"),
        ("red", "background", "Red on Background"),
        ("red", "panel", "Red on Panel"),
        ("yellow", "background", "Yellow on Background"),
        ("yellow", "panel", "Yellow on Panel"),
    ];

    /// <summary>The lowest contrast ratio a checked pair should have.</summary>
    public const double MinimumContrast = 4.5;

    /// <summary>
    /// The theme editor's warnings: one fixed-text line per pair below 4.5:1 (the ratio cut, not rounded, to one
    /// decimal), for the full frame set and, for Cream, the full card set (each holds every key of <see cref="Keys"/>).
    /// </summary>
    public static IReadOnlyList<string> ContrastWarnings(
        AppTheme baseTheme, IReadOnlyDictionary<string, string> colours, IReadOnlyDictionary<string, string> cardColours)
    {
        List<string> warnings = [];
        void Check(IReadOnlyDictionary<string, string> set, string prefix)
        {
            foreach ((string text, string background, string label) in ContrastPairs)
            {
                double ratio = ThemeColours.Contrast(set[text], set[background]);
                if (ratio < MinimumContrast)
                {
                    string shown = (Math.Floor(ratio * 10) / 10).ToString("0.0", CultureInfo.InvariantCulture);
                    warnings.Add($"Low contrast{prefix}: {label} {shown}:1 (needs 4.5:1).");
                }
            }
        }

        bool cream = baseTheme == AppTheme.Cream;
        Check(colours, cream ? " (frame)" : string.Empty);
        if (cream)
        {
            Check(cardColours, " (cards)");
        }

        return warnings;
    }

    /// <summary>The WCAG 2 contrast ratio of two colours (each <c>#rrggbb</c>), from 1 to 21.</summary>
    public static double Contrast(string a, string b)
    {
        double la = Luminance(a);
        double lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static double Luminance(string colour)
    {
        if (!IsColour(colour))
        {
            throw new ArgumentException("Not a #rrggbb colour.", nameof(colour));
        }

        double Channel(int at)
        {
            double c = int.Parse(colour.AsSpan(at, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255.0;
            return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }

        return (0.2126 * Channel(1)) + (0.7152 * Channel(3)) + (0.0722 * Channel(5));
    }

    // A built-in set from the values of the keys that are not derived, in Keys order; each derived key (after text in
    // Keys) gets the set's text.
    private static IReadOnlyDictionary<string, string> Table(params string[] values)
    {
        Dictionary<string, string> table = new Dictionary<string, string>(StringComparer.Ordinal);
        int at = 0;
        foreach (string key in Keys)
        {
            table[key] = IsDerived(key) ? table[DerivedSource] : values[at++];
        }

        return table;
    }
}
