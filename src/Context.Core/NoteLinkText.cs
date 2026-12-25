using System.Text;

namespace Context;

/// <summary>
/// The escape inside a <c>[[link]]</c>: <c>\[</c>, <c>\]</c> and <c>\\</c> stand for <c>[</c>, <c>]</c> and
/// <c>\</c>, so a note named <c>Plan [draft]</c> is linked as <c>[[Plan \[draft\]]]</c>. Every other backslash is
/// literal. Every generated note link goes through <see cref="Format"/>.
/// </summary>
internal static class NoteLinkText
{
    /// <summary>
    /// <paramref name="name"/> as it is written inside <c>[[..]]</c>: unchanged when it has no <c>[</c> or <c>]</c>
    /// (so such links are written as before, byte for byte), else with <c>\</c> as <c>\\</c>, <c>[</c> as <c>\[</c>
    /// and <c>]</c> as <c>\]</c>.
    /// </summary>
    public static string Escape(string name)
    {
        if (name.IndexOfAny(['[', ']']) < 0)
        {
            return name;
        }

        StringBuilder escaped = new StringBuilder(name.Length + 8);
        foreach (char c in name)
        {
            if (c is '\\' or '[' or ']')
            {
                escaped.Append('\\');
            }

            escaped.Append(c);
        }

        return escaped.ToString();
    }

    /// <summary>The link to <paramref name="name"/>: <c>"[[" + Escape(name) + "]]"</c>.</summary>
    public static string Format(string name) => "[[" + Escape(name) + "]]";

    /// <summary>
    /// The text a written link target stands for: <c>\[</c>, <c>\]</c> and <c>\\</c> become <c>[</c>, <c>]</c> and
    /// <c>\</c>; every other backslash stays literal.
    /// </summary>
    public static string Unescape(string written)
    {
        if (written.IndexOf('\\', StringComparison.Ordinal) < 0)
        {
            return written;
        }

        StringBuilder text = new StringBuilder(written.Length);
        for (int i = 0; i < written.Length; i++)
        {
            char c = written[i];
            if (c == '\\' && i + 1 < written.Length && IsEscapable(written[i + 1]))
            {
                text.Append(written[i + 1]);
                i++;
                continue;
            }

            text.Append(c);
        }

        return text.ToString();
    }

    /// <summary>Whether <paramref name="c"/> may follow a backslash as an escape (<c>[</c>, <c>]</c> or <c>\</c>).</summary>
    public static bool IsEscapable(char c) => c is '[' or ']' or '\\';
}
