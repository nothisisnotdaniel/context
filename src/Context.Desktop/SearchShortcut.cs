using System.Text;

namespace Context;

/// <summary>
/// Job 681: the search key (default Ctrl/Cmd+Shift+U) opens the top bar's search popover; text selected in the page
/// editor becomes its text.
/// </summary>
internal static class SearchShortcut
{
    /// <summary>The most UTF-16 chars the prefilled text keeps (the search input's <c>maxlength</c>).</summary>
    public const int MaxLength = 200;

    /// <summary>
    /// The selected text as one search line: every C0/C1 control (<c>\r</c>, <c>\n</c> and <c>\t</c> included) becomes a
    /// space, each run of whitespace one space, trimmed, then cut to <see cref="MaxLength"/> chars without splitting a
    /// surrogate pair (a pair that would be cut is dropped whole). Empty or whitespace-only text gives <c>""</c>.
    /// </summary>
    public static string Prefill(string selected)
    {
        StringBuilder line = new StringBuilder();
        bool space = false;
        foreach (char c in selected)
        {
            if (char.IsControl(c) || char.IsWhiteSpace(c))
            {
                space = line.Length > 0;
                continue;
            }

            if (space)
            {
                line.Append(' ');
                space = false;
            }

            line.Append(c);
        }

        if (line.Length <= MaxLength)
        {
            return line.ToString();
        }

        int length = char.IsHighSurrogate(line[MaxLength - 1]) ? MaxLength - 1 : MaxLength;
        return line.ToString(0, length).TrimEnd();
    }
}
