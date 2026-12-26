using System.Net;
using System.Text;

namespace Context;

/// <summary>
/// A mail's HTML body as plain text (job 1002): one hand-written pass over the text, no regex, no DOM, nothing
/// rendered or loaded. <c>script</c>, <c>style</c>, <c>head</c>, <c>title</c>, <c>noscript</c>, <c>template</c>,
/// <c>iframe</c>, <c>object</c> and <c>svg</c> go with their content, and so do comments; <c>br</c> and block tags
/// become line breaks, <c>li</c> becomes <c>- </c>; <c>img</c> gives nothing, <c>a</c> only its text (never its
/// <c>href</c>), and every other tag is removed. Entities are decoded with <see cref="WebUtility.HtmlDecode"/>,
/// whitespace collapses outside <c>pre</c>, and at most one empty line stays in a row.
/// </summary>
internal static class MailHtmlText
{
    private static readonly HashSet<string> Dropped = new(StringComparer.Ordinal)
    {
        "script", "style", "head", "title", "noscript", "template", "iframe", "object", "svg",
    };

    private static readonly HashSet<string> Blocks = new(StringComparer.Ordinal)
    {
        "p", "div", "h1", "h2", "h3", "h4", "h5", "h6", "tr", "table", "ul", "ol", "blockquote", "pre", "hr",
        "section", "article", "header", "footer", "address", "dl", "dt", "dd", "form", "fieldset", "nav", "aside",
        "main", "figure", "figcaption", "caption", "thead", "tbody", "tfoot", "center", "body", "html",
    };

    /// <summary>The plain text of <paramref name="html"/>, line ends <c>\n</c>, without leading or trailing empty lines.</summary>
    public static string ToText(string html)
    {
        StringBuilder text = new StringBuilder(html.Length);
        int pre = 0;
        int i = 0;
        while (i < html.Length)
        {
            int lt = html.IndexOf('<', i);
            int runEnd = lt < 0 ? html.Length : lt;
            if (runEnd > i)
            {
                AppendText(text, WebUtility.HtmlDecode(html[i..runEnd]), pre > 0);
            }

            if (lt < 0)
            {
                break;
            }

            i = Tag(html, lt, text, ref pre);
        }

        return Tidy(text.ToString());
    }

    // Reads the markup at html[lt] ('<') and returns the index after it.
    private static int Tag(string html, int lt, StringBuilder text, ref int pre)
    {
        if (string.CompareOrdinal(html, lt, "<!--", 0, 4) == 0)
        {
            int close = html.IndexOf("-->", lt + 4, StringComparison.Ordinal);
            return close < 0 ? html.Length : close + 3;
        }

        int at = lt + 1;
        bool closing = at < html.Length && html[at] == '/';
        if (closing)
        {
            at++;
        }

        bool declaration = !closing && at < html.Length && html[at] is '!' or '?';
        if (!declaration && (at >= html.Length || !char.IsAsciiLetter(html[at])))
        {
            // A '<' that opens no tag is text.
            AppendText(text, "<", pre > 0);
            return lt + 1;
        }

        int nameStart = at;
        while (at < html.Length && (char.IsAsciiLetterOrDigit(html[at]) || html[at] is '-' or ':'))
        {
            at++;
        }

        string name = html[nameStart..at].ToLowerInvariant();
        int end = TagEnd(html, at);
        if (declaration)
        {
            return end;
        }

        bool selfClosing = end - 2 >= lt && html[end - 2] == '/';
        if (!closing && !selfClosing && Dropped.Contains(name))
        {
            return SkipContent(html, end, name);
        }

        if (name == "br")
        {
            text.Append('\n');
        }
        else if (name == "li" && !closing)
        {
            text.Append('\n').Append("- ");
        }
        else if (name is "td" or "th" && closing)
        {
            text.Append(' ');
        }
        else if (Blocks.Contains(name) || name == "li")
        {
            text.Append('\n');
            if (name == "pre")
            {
                pre = closing ? Math.Max(0, pre - 1) : pre + 1;
            }
        }

        return end;
    }

    // The index after the tag's '>' (quoted attribute values may hold '>'); the end of the text when there is none.
    private static int TagEnd(string html, int at)
    {
        char quote = '\0';
        for (int i = at; i < html.Length; i++)
        {
            char c = html[i];
            if (quote != '\0')
            {
                if (c == quote)
                {
                    quote = '\0';
                }
            }
            else if (c is '"' or '\'')
            {
                quote = c;
            }
            else if (c == '>')
            {
                return i + 1;
            }
        }

        return html.Length;
    }

    // Skips a dropped element's content up to and past its closing tag; the rest of the text when there is none.
    private static int SkipContent(string html, int from, string name)
    {
        int close = html.IndexOf("</" + name, from, StringComparison.OrdinalIgnoreCase);
        return close < 0 ? html.Length : TagEnd(html, close + 2 + name.Length);
    }

    // Appends decoded text: outside pre every whitespace run is one space.
    private static void AppendText(StringBuilder text, string decoded, bool keepSpace)
    {
        foreach (char c in decoded)
        {
            if (keepSpace || !char.IsWhiteSpace(c))
            {
                text.Append(c == '\r' ? '\n' : c);
            }
            else if (text.Length > 0 && text[^1] is not (' ' or '\n'))
            {
                text.Append(' ');
            }
        }
    }

    // Each line trimmed of spaces, at most one empty line in a row, none at the start or end.
    private static string Tidy(string text)
    {
        StringBuilder result = new StringBuilder(text.Length);
        bool blank = false;
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim(' ', '\t', '\u00A0');
            if (line.Length == 0)
            {
                blank = result.Length > 0;
                continue;
            }

            if (result.Length > 0)
            {
                result.Append(blank ? "\n\n" : "\n");
            }

            result.Append(line);
            blank = false;
        }

        return result.ToString();
    }
}
