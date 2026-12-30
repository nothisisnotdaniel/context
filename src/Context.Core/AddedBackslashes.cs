using System.Text;

namespace Context;

/// <summary>
/// The backslashes the note editor adds on save before a lone backtick that would else pair with later code (job 1122,
/// <c>loneTicks</c> in the editor's markdown.js), found in a note's Markdown the way the editor finds the ones it hides
/// when it opens the note. Used by <see cref="NoteHtml"/>, so the exported page hides the same ones.
/// </summary>
internal static class AddedBackslashes
{
    // How many parentheses of a link address, and how many list and quote markers of a line, are read.
    private const int MaxNesting = 32;

    private const int MaxLabelLength = 999;

    /// <summary>
    /// For each 0-based line of <paramref name="markdown"/> that holds such a backslash: which of the line's backticks
    /// (counted from 0) follow one. Backticks pair across the lines of a paragraph, as in the editor. The work is linear
    /// in the text.
    /// </summary>
    public static IReadOnlyDictionary<int, HashSet<int>> Find(string markdown)
    {
        Dictionary<int, HashSet<int>> found = [];
        if (!markdown.Contains("\\`", StringComparison.Ordinal))
        {
            return found;
        }

        BlockReader reader = new BlockReader();
        reader.Read(markdown);
        foreach (List<Segment> block in reader.Blocks)
        {
            if (block.Any(s => s.Text.Contains("\\`", StringComparison.Ordinal)))
            {
                new InlineReader(block, reader.Labels).Find(found);
            }
        }

        return found;
    }

    private static string Label(string text) => TagParser.CollapseWhitespace(text).ToUpperInvariant();

    // The part of a line that belongs to a block's text: the line without its list and quote markers.
    private readonly record struct Segment(int Line, string Text);

    // Splits a note into the text blocks the editor makes of it: a heading, or the lines of one paragraph (in a list
    // item or a quote too). Fenced and indented code, attribute lines and link definitions are none.
    private sealed class BlockReader
    {
        // The columns at which the contents of the open list items start, outermost first.
        private readonly List<int> items = [];
        private List<Segment>? open;
        private int openQuotes;
        private int openBase;

        public List<List<Segment>> Blocks { get; } = [];

        // The labels of the note's link definitions.
        public HashSet<string> Labels { get; } = new(StringComparer.Ordinal);

        public void Read(string markdown)
        {
            int last = 0;
            bool head = true;
            bool attributes = false;
            foreach ((int number, int _, string line) in TagParser.IndexedLinesOutsideFences(markdown))
            {
                if (number != last + 1)
                {
                    open = null;
                }

                last = number;
                if (head || attributes)
                {
                    attributes = AttributeParser.IsAttributeShaped(line);
                    head = !attributes && head && (line.Trim().Length == 0 || (number == 1 && line.StartsWith("# ", StringComparison.Ordinal)));
                    if (attributes)
                    {
                        continue;
                    }
                }

                ReadLine(number - 1, line);
            }
        }

        private void ReadLine(int number, string line)
        {
            int at = 0;
            int column = 0;
            int start = 0;
            int quotes = 0;
            bool item = false;
            int markers = 0;
            while (true)
            {
                SkipSpace(line, ref at, ref column);
                if (at >= line.Length)
                {
                    open = null;
                    return;
                }

                foreach (int content in items)
                {
                    start = content <= column ? Math.Max(start, content) : start;
                }

                if (column - start >= 4 || markers++ == MaxNesting)
                {
                    break;
                }

                if (line[at] == '>')
                {
                    quotes++;
                    at++;
                    column++;
                    if (at < line.Length && line[at] == ' ')
                    {
                        at++;
                        column++;
                    }

                    start = column;
                    continue;
                }

                if (IsRule(line, at))
                {
                    open = null;
                    return;
                }

                int marker = MarkerLength(line, at);
                bool inOpen = open is not null && !item && quotes <= openQuotes && column >= openBase;
                if (marker == 0 || (inOpen && !Interrupts(line, at, marker)))
                {
                    break;
                }

                items.RemoveAll(content => content > column);
                item = true;
                at += marker;
                column += marker;
                int contentAt = at;
                int contentColumn = column;
                SkipSpace(line, ref contentAt, ref contentColumn);
                start = contentAt >= line.Length || contentColumn - column > 4 ? column + 1 : contentColumn;
                items.Add(start);
            }

            AddText(number, line, at, column, start, quotes, item);
        }

        private void AddText(int number, string line, int at, int column, int start, int quotes, bool item)
        {
            string text = line[at..];
            bool indented = column - start >= 4;
            bool heading = !indented && IsHeading(text);
            if (open is not null && !item && quotes <= openQuotes && !heading)
            {
                bool lazy = quotes < openQuotes || column < openBase;
                if (!indented && !lazy && text.TrimEnd() is { } underline && (underline.All(c => c == '=') || underline.All(c => c == '-')))
                {
                    open = null;
                    return;
                }

                open.Add(new Segment(number, text));
                return;
            }

            open = null;
            items.RemoveAll(content => content > column);
            if (indented)
            {
                return;
            }

            if (DefinitionLabel(text) is { } label)
            {
                Labels.Add(label);
                return;
            }

            List<Segment> block = [new Segment(number, text)];
            Blocks.Add(block);
            if (!heading)
            {
                open = block;
                openQuotes = quotes;
                openBase = start;
            }
        }

        private static void SkipSpace(string line, ref int at, ref int column)
        {
            while (at < line.Length && line[at] is ' ' or '\t')
            {
                column += line[at] == '\t' ? 4 - (column % 4) : 1;
                at++;
            }
        }

        private static bool IsHeading(string text)
        {
            int level = 0;
            while (level < text.Length && text[level] == '#')
            {
                level++;
            }

            return level is >= 1 and <= 6 && (level == text.Length || text[level] is ' ' or '\t');
        }

        // A thematic break: three or more of one of '-', '*', '_', with only spaces between.
        private static bool IsRule(string line, int at)
        {
            char mark = line[at];
            if (mark is not ('-' or '*' or '_'))
            {
                return false;
            }

            int count = 0;
            for (int i = at; i < line.Length; i++)
            {
                if (line[i] == mark)
                {
                    count++;
                }
                else if (line[i] is not (' ' or '\t'))
                {
                    return false;
                }
            }

            return count >= 3;
        }

        // The length of the list marker at at ("-", "*", "+", "1.", "1)"), or 0.
        private static int MarkerLength(string line, int at)
        {
            int end = at;
            if (line[at] is '-' or '*' or '+')
            {
                end++;
            }
            else
            {
                while (end < line.Length && end - at < 9 && char.IsAsciiDigit(line[end]))
                {
                    end++;
                }

                if (end == at || end >= line.Length || line[end] is not ('.' or ')'))
                {
                    return 0;
                }

                end++;
            }

            return end == line.Length || line[end] is ' ' or '\t' ? end - at : 0;
        }

        // Whether a list marker may end the paragraph it stands in: only with text after it, and a number only as 1.
        private static bool Interrupts(string line, int at, int marker) =>
            line.AsSpan(at + marker).Trim().Length > 0
            && (marker == 1 || int.Parse(line.AsSpan(at, marker - 1), System.Globalization.CultureInfo.InvariantCulture) == 1);

        // The label of a link definition ("[label]: url"), or null.
        private static string? DefinitionLabel(string text)
        {
            if (text[0] != '[')
            {
                return null;
            }

            int end = 1;
            while (end < text.Length && text[end] is not (']' or '['))
            {
                end += text[end] == '\\' ? 2 : 1;
            }

            return end > 1 && end + 2 < text.Length && text[end] == ']' && text[end + 1] == ':' && text.AsSpan(end + 2).Trim().Length > 0
                ? Label(text[1..end])
                : null;
        }
    }

    // A backtick run as the editor writes it. Text: it stands in plain text; Code: it is a code span's fence or content;
    // neither: it is in a chip, a link's address or an image, where it can close a span but never open one.
    private sealed class Run
    {
        public Run(int length, bool code = false, bool text = false)
        {
            Length = length;
            Code = code;
            Text = text;
        }

        public int Length { get; set; }

        public bool Code { get; set; }

        public bool Text { get; set; }

        public bool Escaped { get; init; }

        public bool Lone { get; init; }

        // It touches the fence of the code before or after it.
        public bool Before { get; init; }

        public bool After { get; init; }

        public int Position { get; init; }

        public int Next { get; set; } = -1;

        public bool CodeFollows { get; set; }
    }

    // A code span's fences among the runs, and the length they have in the file.
    private readonly record struct Fences(Run Open, Run Close, int Normal, int Written);

    // Reads one block's text as the editor's parser does and decides on its escaped lone backticks.
    private sealed class InlineReader
    {
        private readonly List<Segment> block;
        private readonly HashSet<string> labels;
        private readonly string text;
        private readonly List<int> lineStarts = [];

        // The backtick runs of the text, and for each the next run as long as it, and as long as it without its first one.
        private readonly List<(int Start, int End)> ticks = [];
        private readonly Dictionary<int, int> tickAt = [];
        private readonly int[] closeWhole;
        private readonly int[] closeRest;
        private readonly List<Run> runs = [];
        private readonly List<Fences> codes = [];
        private readonly Stack<(int Position, int Runs, int Codes, bool Image)> brackets = new();
        private int lastCodeEnd = -1;

        // The runs each image holds, as [From, To) in runs.
        private readonly List<(int From, int To)> images = [];

        // A link holds no other link: no "[" before this position opens one.
        private int noLinkBefore;

        public InlineReader(List<Segment> block, HashSet<string> labels)
        {
            this.block = block;
            this.labels = labels;
            StringBuilder joined = new StringBuilder();
            foreach (Segment segment in block)
            {
                lineStarts.Add(joined.Length);
                joined.Append(segment.Text).Append('\n');
            }

            text = joined.ToString();
            for (int i = text.IndexOf('`'); i >= 0; i = text.IndexOf('`', ticks[^1].End))
            {
                int end = i;
                while (text[end] == '`')
                {
                    end++;
                }

                tickAt[i] = ticks.Count;
                ticks.Add((i, end));
            }

            closeWhole = new int[ticks.Count];
            closeRest = new int[ticks.Count];
            Dictionary<int, int> later = [];
            for (int i = ticks.Count - 1; i >= 0; i--)
            {
                int length = ticks[i].End - ticks[i].Start;
                closeWhole[i] = later.GetValueOrDefault(length, -1);
                closeRest[i] = later.GetValueOrDefault(length - 1, -1);
                later[length] = i;
            }
        }

        public void Find(Dictionary<int, HashSet<int>> found)
        {
            ReadRuns();
            CoverImages();
            int line = 0;
            int counted = 0;
            int ordinal = 0;
            foreach (int position in NeededAt())
            {
                while (line + 1 < lineStarts.Count && lineStarts[line + 1] <= position)
                {
                    line++;
                    counted = lineStarts[line];
                    ordinal = 0;
                }

                for (; counted < position; counted++)
                {
                    ordinal += text[counted] == '`' ? 1 : 0;
                }

                if (!found.TryGetValue(block[line].Line, out HashSet<int>? ordinals))
                {
                    ordinals = [];
                    found[block[line].Line] = ordinals;
                }

                ordinals.Add(ordinal);
            }
        }

        // The positions of the escaped lone backticks whose backslash the editor would write again.
        private IEnumerable<int> NeededAt()
        {
            Dictionary<int, int> later = [];
            bool codeFollows = false;
            for (int i = runs.Count - 1; i >= 0; i--)
            {
                Run run = runs[i];
                run.Next = later.GetValueOrDefault(run.Escaped && run.Length > 1 ? run.Length - 1 : run.Length, -1);
                run.CodeFollows = codeFollows;
                codeFollows |= run.Code;
                if (!run.After)
                {
                    later[run.Length] = i;
                }
            }

            for (int i = 0; i < runs.Count; i++)
            {
                Run run = runs[i];
                if (!run.Text)
                {
                    continue;
                }

                if (run.Lone && run.CodeFollows && (run.Before || run.After || (run.Next >= 0 && runs[run.Next].Code)))
                {
                    if (run.Escaped)
                    {
                        yield return run.Position;
                    }
                }
                else if (run.Next >= 0 && !(run.Length == 1 && run.Escaped))
                {
                    i = run.Next;
                }
            }
        }

        private void ReadRuns()
        {
            List<(int From, int To)> chips = Chips();
            int chip = 0;
            int at = 0;
            while (at < text.Length)
            {
                while (chip < chips.Count && chips[chip].From < at)
                {
                    chip++;
                }

                if (chip < chips.Count && chips[chip].From == at)
                {
                    AddOther(at, chips[chip].To);
                    at = chips[chip].To;
                    continue;
                }

                at = text[at] switch
                {
                    '\\' => Escape(at),
                    '`' => Ticks(at),
                    '!' when text[at + 1] == '[' => OpenBracket(at + 1, true),
                    '[' => OpenBracket(at, false),
                    ']' => CloseBracket(at),
                    '<' => Autolink(at),
                    _ => at + 1,
                };
            }
        }

        // The runs in an image, however deep it is nested, are neither code nor text.
        private void CoverImages()
        {
            int[] change = new int[runs.Count + 1];
            foreach ((int from, int to) in images)
            {
                change[from]++;
                change[to]--;
            }

            int depth = 0;
            for (int i = 0; i < runs.Count; i++)
            {
                depth += change[i];
                if (depth > 0)
                {
                    runs[i].Code = false;
                    runs[i].Text = false;
                }
            }
        }

        private List<(int From, int To)> Chips()
        {
            List<(int From, int To)> chips = [];
            for (int i = 0; i < block.Count; i++)
            {
                string line = block[i].Text;
                int start = lineStarts[i];
                if (!line.Contains('`', StringComparison.Ordinal))
                {
                    continue;
                }

                TagParser.ScanLine(line, (from, to, _) => chips.Add((start + from, start + to)));
                chips.AddRange(NoteLinkParser.LineLinks(line).Select(l => (start + l.From, start + l.To)));
                int at = start;
                foreach (PersonSegment segment in PersonParser.Segments(line))
                {
                    if (segment.Name is not null)
                    {
                        chips.Add((at, at + segment.Text.Length));
                    }

                    at += segment.Text.Length;
                }
            }

            chips.Sort((a, b) => a.From.CompareTo(b.From));
            return chips;
        }

        private int Escape(int at)
        {
            if (text[at + 1] != '`')
            {
                return char.IsAscii(text[at + 1]) && (char.IsPunctuation(text[at + 1]) || char.IsSymbol(text[at + 1])) ? at + 2 : at + 1;
            }

            int tick = tickAt[at + 1];
            int length = ticks[tick].End - ticks[tick].Start;
            if (length > 1 && closeRest[tick] < 0)
            {
                runs.Add(new Run(length, text: true) { Escaped = true });
                return ticks[tick].End;
            }

            // Without its backslash an escaped backtick right after another one ("\`\`") would be one run with it.
            bool afterTick = at > 0 && text[at - 1] == '`' && at != lastCodeEnd;
            runs.Add(new Run(1, text: true)
            {
                Escaped = true, Lone = !afterTick, Before = at == lastCodeEnd, After = length > 1, Position = at + 1,
            });
            return length > 1 ? Code(tick, length - 1, closeRest[tick]) : at + 2;
        }

        private int Ticks(int at)
        {
            if (!tickAt.TryGetValue(at, out int tick))
            {
                return at + 1;
            }

            int length = ticks[tick].End - at;
            if (closeWhole[tick] >= 0)
            {
                return Code(tick, length, closeWhole[tick]);
            }

            runs.Add(new Run(length, text: true) { Lone = length == 1 });
            return ticks[tick].End;
        }

        // The code span from the run open to the run close: the editor writes its fence one longer than the longest run in it.
        private int Code(int open, int length, int close)
        {
            int longest = 0;
            for (int i = open + 1; i < close; i++)
            {
                longest = Math.Max(longest, ticks[i].End - ticks[i].Start);
            }

            int touching = runs.Count > 0 && runs[^1].After ? 1 : 0;
            Run first = new Run(touching + longest + 1, code: true);
            Run last = new Run(longest + 1, code: true);
            runs.Add(first);
            for (int i = open + 1; i < close; i++)
            {
                runs.Add(new Run(ticks[i].End - ticks[i].Start, code: true));
            }

            runs.Add(last);
            codes.Add(new Fences(first, last, longest + 1, length));
            lastCodeEnd = ticks[close].End;
            return lastCodeEnd;
        }

        private void AddOther(int from, int to)
        {
            for (int i = text.IndexOf('`', from, to - from); i >= 0; i = i < to ? text.IndexOf('`', i, to - i) : -1)
            {
                int start = i;
                while (i < to && text[i] == '`')
                {
                    i++;
                }

                runs.Add(new Run(i - start));
            }
        }

        private int OpenBracket(int at, bool image)
        {
            brackets.Push((at, runs.Count, codes.Count, image));
            return at + 1;
        }

        private int CloseBracket(int at)
        {
            if (!brackets.TryPop(out (int Position, int Runs, int Codes, bool Image) open))
            {
                return at + 1;
            }

            if (!open.Image && open.Position < noLinkBefore)
            {
                return at + 1;
            }

            int end = text[at + 1] == '(' ? AddressEnd(at + 2) : -1;
            if (end < 0 && labels.Count > 0)
            {
                int labelEnd = text[at + 1] == '[' ? text.IndexOf(']', at + 2) : -1;
                end = labelEnd > at + 2 && IsLabel(at + 2, labelEnd) ? labelEnd + 1
                    : IsLabel(open.Position + 1, at) ? at + 1
                    : -1;
            }

            if (end < 0)
            {
                return at + 1;
            }

            if (open.Image)
            {
                images.Add((open.Runs, runs.Count));
            }
            else
            {
                // The editor writes an unchanged link as its source, so its code keeps the fence it has in the file.
                for (int i = open.Codes; i < codes.Count; i++)
                {
                    codes[i].Open.Length += codes[i].Written - codes[i].Normal;
                    codes[i].Close.Length = codes[i].Written;
                }

                noLinkBefore = at;
            }

            AddOther(at + 1, end);
            return end;
        }

        private bool IsLabel(int from, int to) => to - from is > 0 and <= MaxLabelLength && labels.Contains(Label(text[from..to]));

        // The index after the ")" of a link's address and title that start at at, or -1 when they are none.
        private int AddressEnd(int at)
        {
            at = SkipWhite(at);
            int start = at;
            if (text[at] == '<')
            {
                at++;
                while (text[at] is not ('>' or '<' or '\n'))
                {
                    at += text[at] == '\\' && text[at + 1] != '\n' ? 2 : 1;
                }

                if (text[at] != '>')
                {
                    return -1;
                }

                at++;
            }
            else
            {
                int depth = 0;
                while (text[at] > ' ' && text[at] != '\u007f' && !(text[at] == ')' && depth == 0))
                {
                    depth += text[at] == '(' ? 1 : text[at] == ')' ? -1 : 0;
                    if (depth > MaxNesting)
                    {
                        return -1;
                    }

                    at += text[at] == '\\' && text[at + 1] > ' ' ? 2 : 1;
                }

                if (depth != 0)
                {
                    return -1;
                }
            }

            int title = SkipWhite(at);
            if (title > at && at > start && title < text.Length && text[title] is '"' or '\'' or '(')
            {
                char close = text[title] == '(' ? ')' : text[title];
                int end = title + 1;
                while (end < text.Length && text[end] != close && !(close == ')' && text[end] == '('))
                {
                    end += text[end] == '\\' ? 2 : 1;
                }

                title = end < text.Length && text[end] == close ? SkipWhite(end + 1) : text.Length;
            }

            return title < text.Length && text[title] == ')' ? title + 1 : -1;
        }

        // The text ends with a line break, so the index stays in it for any at before that break.
        private int SkipWhite(int at)
        {
            while (at < text.Length - 1 && text[at] is ' ' or '\t' or '\n')
            {
                at++;
            }

            return at;
        }

        // "<scheme:address>": the editor keeps it as its source.
        private int Autolink(int at)
        {
            int end = at + 1;
            while (text[end] > ' ' && text[end] is not ('<' or '>'))
            {
                end++;
            }

            int colon = at + 1;
            while (colon < end && (char.IsAsciiLetterOrDigit(text[colon]) || text[colon] is '+' or '.' or '-'))
            {
                colon++;
            }

            if (text[end] != '>' || text[colon] != ':' || !char.IsAsciiLetter(text[at + 1]) || colon - at - 1 is < 2 or > 32)
            {
                return at + 1;
            }

            AddOther(at, end);
            return end + 1;
        }
    }
}
