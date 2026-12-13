namespace Context;

/// <summary>
/// The colours the theme editor (job 579) shows while the user edits them: a base theme and its overrides, applied to
/// the window by <c>Main</c> without being saved. Public only because a component's event callback carries it; nothing
/// outside this assembly can create or read one.
/// </summary>
public sealed class ThemePreview
{
    internal ThemePreview(
        AppTheme baseTheme, IReadOnlyDictionary<string, string> colours, IReadOnlyDictionary<string, string> cardColours)
    {
        Base = baseTheme;
        Colours = colours;
        CardColours = cardColours;
    }

    internal AppTheme Base { get; }

    internal IReadOnlyDictionary<string, string> Colours { get; }

    internal IReadOnlyDictionary<string, string> CardColours { get; }

    public override string ToString() => nameof(ThemePreview);
}
