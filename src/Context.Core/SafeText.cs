using System.Globalization;
using System.Text;

namespace Context;

/// <summary>
/// Makes text from disk or the OS safe to render: control characters never reach the terminal, and
/// invisible characters (see <see cref="IsInvisible"/>) can't make text look different from what it is.
/// Each one becomes a visible <see cref="Placeholder"/>, so the user can see something was there.
/// </summary>
internal static class SafeText
{
    /// <summary>Shown in place of each control or invisible character (U+FFFD REPLACEMENT CHARACTER).</summary>
    public const char Placeholder = '�';

    private const string Tab = "    ";

    private const char ZeroWidthJoiner = '\u200D';

    /// <summary>
    /// Keeps <c>\n</c>, turns <c>\r\n</c> into <c>\n</c> and <c>\t</c> into 4 spaces, and replaces
    /// every other C0 control (U+0000–U+001F, including a lone <c>\r</c>), DEL (U+007F) and C1
    /// control (U+0080–U+009F) with one <see cref="Placeholder"/>. Each invisible character
    /// (<see cref="IsInvisible"/>; a whole supplementary pair counts once) becomes one
    /// <see cref="Placeholder"/> too. All other characters are kept.
    /// </summary>
    public static string Clean(string text)
    {
        if (!NeedsCleaning(text))
        {
            return text;
        }

        StringBuilder builder = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
            {
                continue;
            }

            if (c == '\n')
            {
                builder.Append('\n');
            }
            else if (c == '\t')
            {
                builder.Append(Tab);
            }
            else if (IsControl(c))
            {
                builder.Append(Placeholder);
            }
            else if (IsInvisible(text, i))
            {
                builder.Append(Placeholder);
                if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                {
                    i++;
                }
            }
            else
            {
                builder.Append(c);
            }
        }

        return builder.ToString();
    }

    /// <summary>
    /// The one rule for what counts as an invisible character: true for a lone high or low surrogate at
    /// <paramref name="index"/>, for U+2028 and U+2029, and for a code point starting at
    /// <paramref name="index"/> whose <see cref="UnicodeCategory"/> is <see cref="UnicodeCategory.Format"/>,
    /// except U+200D (the zero width joiner that emoji sequences need). The low half of a valid surrogate
    /// pair is never invisible on its own; its pair is judged at the high half. The editor's link check
    /// (<c>markdown.js</c> <c>webHref</c>) and mention check (<c>normalizePerson</c>) mirror this rule.
    /// </summary>
    public static bool IsInvisible(string text, int index)
    {
        char c = text[index];
        if (char.IsHighSurrogate(c))
        {
            if (index + 1 >= text.Length || !char.IsLowSurrogate(text[index + 1]))
            {
                return true;
            }

            return CharUnicodeInfo.GetUnicodeCategory(char.ConvertToUtf32(c, text[index + 1]))
                == UnicodeCategory.Format;
        }

        if (char.IsLowSurrogate(c))
        {
            return index == 0 || !char.IsHighSurrogate(text[index - 1]);
        }

        if (c == '\u2028' || c == '\u2029')
        {
            return true;
        }

        return c != ZeroWidthJoiner && CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.Format;
    }

    /// <summary>True when <paramref name="text"/> holds at least one invisible character (<see cref="IsInvisible"/>).</summary>
    public static bool HasInvisible(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            if (IsInvisible(text, i))
            {
                return true;
            }
        }

        return false;
    }

    private static bool NeedsCleaning(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c != '\n' && IsControl(c))
            {
                return true;
            }

            if (c > '\u009F' && IsInvisible(text, i))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsControl(char c) => c <= '\u001F' || (c >= '\u007F' && c <= '\u009F');
}
