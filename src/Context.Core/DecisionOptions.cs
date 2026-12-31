using System.Text;
using System.Text.Json;

namespace Context;

/// <summary>One option of an open question (job 1110): its text and its pros and cons, all raw note text.</summary>
internal sealed record DecisionOption(string Text, IReadOnlyList<string> Pros, IReadOnlyList<string> Cons)
{
    /// <summary>Returns only the type name: the texts are raw note text.</summary>
    public override string ToString() => nameof(DecisionOption);
}

/// <summary>
/// The options below a <c>?d</c> question (job 1110): the top-level items of the list that follows it, each with its
/// <c>- + x</c> (pro) and <c>- - x</c> (con) sub-items. Read from the note's text, capped, and kept in the index as JSON.
/// </summary>
internal sealed record DecisionOptions
{
    /// <summary>The most options read per question.</summary>
    public const int MaxOptions = 20;

    /// <summary>The most pros, and the most cons, read per option.</summary>
    public const int MaxPoints = 20;

    /// <summary>The most characters of one text; a longer one is cut (never inside a surrogate pair).</summary>
    public const int MaxTextLength = 500;

    /// <summary>A question without options.</summary>
    public static readonly DecisionOptions None = new([], false);

    public DecisionOptions(IReadOnlyList<DecisionOption> options, bool more)
    {
        Options = options;
        More = more;
    }

    /// <summary>Returns only the type name: the texts are raw note text.</summary>
    public override string ToString() => nameof(DecisionOptions);

    /// <summary>The options, in note order.</summary>
    public IReadOnlyList<DecisionOption> Options { get; }

    /// <summary>Whether something was left out because of a limit, so the note holds more.</summary>
    public bool More { get; }

    /// <summary>
    /// The options of each question of <paramref name="markdown"/> whose marker is on one of <paramref name="lines"/>
    /// (1-based, ascending), in that order. The list is the first one after the question's paragraph, blank lines
    /// allowed between; its items may start with <c>-</c>, <c>*</c> or <c>+</c>. When the question is itself a list item
    /// it is the list nested in that item. Reading ends at the first line that is not part of the list. A line without a
    /// list marker directly after an item continues that item's text; a later indented one belongs to the list but is not
    /// read, and neither is a deeper sub-item, an indented code fence or an item that is itself a <c>!d</c> or <c>?d</c>
    /// paragraph. Each line is looked at once for its shape, and a question stops reading at the first option over
    /// <see cref="MaxOptions"/>, so the work stays linear in the note's length.
    /// </summary>
    public static IReadOnlyList<DecisionOptions> Read(string markdown, IReadOnlyList<int> lines)
    {
        if (lines.Count == 0)
        {
            return [];
        }

        List<Shape> shapes = Shapes(markdown);
        int[] runs = RunEnds(shapes);
        List<DecisionOptions> found = new(lines.Count);
        foreach (int line in lines)
        {
            found.Add(ReadOne(shapes, runs, line - 1).Options);
        }

        return found;
    }

    /// <summary>
    /// The options of the question whose marker is on the 1-based <paramref name="line"/>, as <see cref="Read"/> gives
    /// them, with each one's whole raw text and where one more goes (job 1125).
    /// </summary>
    internal static DecisionOptionPlaces Locate(string markdown, int line)
    {
        List<Shape> shapes = Shapes(markdown);
        (DecisionOptions options, List<Builder> built, int first) = ReadOne(shapes, RunEnds(shapes), line - 1);
        List<string> texts = [];
        foreach (Builder option in built.Where(b => b.Kept))
        {
            IEnumerable<string> parts = shapes.Skip(option.Line).Take(option.TextEnd - option.Line)
                .Select(s => s.Line[s.Content..].Trim())
                .Where(p => p.Length > 0);
            texts.Add(string.Join(' ', parts));
        }

        // One more option copies the last one's indent and list marker, or those of the list's first item when none of
        // its items is an option; without a list it is nested in a listed question and starts at the margin otherwise.
        string prefix = "- ";
        if (built.Count > 0)
        {
            prefix = PrefixOf(shapes[built[^1].Line]);
        }
        else if (first >= 0)
        {
            prefix = PrefixOf(shapes[first]);
        }
        else if (shapes[line - 1].Kind == ShapeKind.Item)
        {
            string own = PrefixOf(shapes[line - 1]);
            prefix = own[..^2] + "  " + own[^2..];
        }

        return new DecisionOptionPlaces(options, texts, built.Count, built.Count > 0 ? built[^1].End : null, prefix);
    }

    /// <summary>The options as JSON for the index, or <c>null</c> when there is nothing to keep.</summary>
    public string? ToJson()
    {
        if (Options.Count == 0 && !More)
        {
            return null;
        }

        using MemoryStream stream = new();
        using (Utf8JsonWriter writer = new(stream))
        {
            writer.WriteStartObject();
            writer.WriteBoolean("more", More);
            writer.WriteStartArray("options");
            foreach (DecisionOption option in Options)
            {
                writer.WriteStartObject();
                writer.WriteString("text", option.Text);
                WriteAll(writer, "pros", option.Pros);
                WriteAll(writer, "cons", option.Cons);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>The options <see cref="ToJson"/> wrote; <see cref="None"/> for <c>null</c> or anything malformed.</summary>
    public static DecisionOptions FromJson(string? json)
    {
        if (json is null)
        {
            return None;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            List<DecisionOption> options = [];
            foreach (JsonElement option in document.RootElement.GetProperty("options").EnumerateArray())
            {
                options.Add(new DecisionOption(
                    option.GetProperty("text").GetString() ?? string.Empty,
                    Texts(option.GetProperty("pros")),
                    Texts(option.GetProperty("cons"))));
            }

            return new DecisionOptions(options, document.RootElement.GetProperty("more").GetBoolean());
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            return None;
        }
    }

    private static void WriteAll(Utf8JsonWriter writer, string name, IReadOnlyList<string> texts)
    {
        writer.WriteStartArray(name);
        foreach (string text in texts)
        {
            writer.WriteStringValue(text);
        }

        writer.WriteEndArray();
    }

    private static List<string> Texts(JsonElement array) =>
        array.EnumerateArray().Select(t => t.GetString() ?? string.Empty).ToList();

    // An item line's indent and list marker with its space, without a BOM.
    private static string PrefixOf(Shape item) => item.Line[..item.Content].TrimStart('\uFEFF');

    // The options, every option item found (those without any text too) and the list's first top-level item (-1: none).
    private static (DecisionOptions Options, List<Builder> Built, int First) ReadOne(List<Shape> shapes, int[] runs, int question)
    {
        // Only a list item's own nested list belongs to it; an unlisted question takes the list that comes next.
        int least = shapes[question].Kind == ShapeKind.Item ? shapes[question].Indent + 2 : 0;
        int i = question + 1;
        if (i < shapes.Count && shapes[i].Kind == ShapeKind.Text)
        {
            i = runs[i];
        }

        if (i < shapes.Count && shapes[i].Kind == ShapeKind.Blank)
        {
            i = runs[i];
        }

        List<Builder> options = [];
        bool more = false;
        int first = -1;
        // The indent of the current option and of its first level of sub-items (-1 before the first).
        int top = -1;
        int sub = -1;
        Builder? option = null;
        Point? text = null;
        for (; i < shapes.Count; i++)
        {
            Shape shape = shapes[i];
            if (shape.Kind is ShapeKind.Blank or ShapeKind.InFence)
            {
                text = null;
                i = runs[i] - 1;
                if (shape.Kind == ShapeKind.InFence)
                {
                    option?.Reach(i);
                }

                continue;
            }

            if (shape.Kind != ShapeKind.Item)
            {
                // Text directly after an item runs on in it; anything else must be indented below the current option.
                if (shape.Kind == ShapeKind.Text && i > 0 && shapes[i - 1].Kind is ShapeKind.Item or ShapeKind.Text && top >= 0)
                {
                    if (text is null || text.Cut)
                    {
                        i = runs[i] - 1;
                    }
                    else
                    {
                        text.Add(shape.Line.AsSpan(shape.Content));
                    }

                    option?.Reach(i, ReferenceEquals(text, option.Text));
                    continue;
                }

                if (top < 0 || shape.Indent < top + 2)
                {
                    break;
                }

                text = null;
                option?.Reach(i);
                continue;
            }

            if (shape.Indent < least)
            {
                break;
            }

            text = null;
            if (top < 0 || shape.Indent < top + 2)
            {
                first = first < 0 ? i : first;
                top = shape.Indent;
                sub = -1;
                option = null;
                if (shape.Marked)
                {
                    continue;
                }

                if (options.Count == MaxOptions)
                {
                    more = true;
                    break;
                }

                option = new Builder(i);
                options.Add(option);
                text = option.Text;
                text.Add(shape.Line.AsSpan(shape.Content));
                continue;
            }

            option?.Reach(i);
            if (sub < 0 || shape.Indent < sub + 2)
            {
                sub = shape.Indent;
                ReadOnlySpan<char> content = shape.Line.AsSpan(shape.Content);
                if (option is not null && content.Length > 2 && content[0] is '+' or '-' && content[1] == ' '
                    && !content[2..].IsWhiteSpace())
                {
                    text = option.AddPoint(content[0] == '+');
                    text?.Add(content[2..]);
                }
            }
        }

        List<DecisionOption> read = [];
        foreach (Builder built in options)
        {
            more = more || built.More;
            DecisionOption done = built.Done();
            if (done.Text.Length > 0 || done.Pros.Count > 0 || done.Cons.Count > 0)
            {
                built.Kept = true;
                read.Add(done);
            }
        }

        return (read.Count == 0 && !more ? None : new DecisionOptions(read, more), options, first);
    }

    // For each line, the index after the run of lines of its kind: many nested questions share the lines below them, and
    // skipping a long run in one step keeps that work linear.
    private static int[] RunEnds(List<Shape> shapes)
    {
        int[] ends = new int[shapes.Count];
        for (int i = shapes.Count - 1; i >= 0; i--)
        {
            ends[i] = i + 1 < shapes.Count && shapes[i + 1].Kind == shapes[i].Kind ? ends[i + 1] : i + 1;
        }

        return ends;
    }

    private static List<Shape> Shapes(string markdown)
    {
        List<Shape> shapes = [];
        bool inFence = false;
        foreach ((_, string line) in DecisionParser.Lines(markdown))
        {
            (int indent, int at) = IndentOf(line);
            ShapeKind kind;
            bool marked = false;
            if (DecisionParser.IsFence(line))
            {
                // The closing fence belongs to its block wherever it stands.
                kind = inFence ? ShapeKind.InFence : ShapeKind.Other;
                inFence = !inFence;
            }
            else if (inFence)
            {
                kind = ShapeKind.InFence;
            }
            else
            {
                kind = DecisionParser.Kind(line) switch
                {
                    DecisionParser.LineKind.Blank => ShapeKind.Blank,
                    DecisionParser.LineKind.Heading => ShapeKind.Other,
                    _ when IsRule(line, at) => ShapeKind.Other,
                    _ when at + 1 < line.Length && line[at] is '-' or '*' or '+' && line[at + 1] == ' ' => ShapeKind.Item,
                    _ => ShapeKind.Text,
                };
                if (kind == ShapeKind.Item)
                {
                    at += 2;
                    marked = IsMarker(line, at);
                }
            }

            shapes.Add(new Shape(line, kind, indent, at, marked));
        }

        return shapes;
    }

    // The width of the leading spaces and tabs (a tab runs to the next multiple of 4) and the index after them.
    private static (int Indent, int At) IndentOf(string line)
    {
        int at = line.Length > 0 && line[0] == '\uFEFF' ? 1 : 0;
        int indent = 0;
        while (at < line.Length && line[at] is ' ' or '\t')
        {
            indent = line[at] == '\t' ? indent - (indent % 4) + 4 : indent + 1;
            at++;
        }

        return (indent, at);
    }

    private static bool IsMarker(string line, int at)
    {
        ReadOnlySpan<char> content = line.AsSpan(at);
        return (content.StartsWith(DecisionParser.Marker, StringComparison.Ordinal)
                || content.StartsWith(DecisionParser.OpenMarker, StringComparison.Ordinal))
            && (content.Length == DecisionParser.Marker.Length || content[DecisionParser.Marker.Length] is ' ' or '\t');
    }

    // A thematic break: at least three of one of "-", "*" and "_", with only spaces and tabs between.
    private static bool IsRule(string line, int at)
    {
        if (at >= line.Length || line[at] is not ('-' or '*' or '_'))
        {
            return false;
        }

        int count = 0;
        for (int i = at; i < line.Length; i++)
        {
            if (line[i] == line[at])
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

    private enum ShapeKind
    {
        Blank,
        Text,
        Item,
        InFence,

        // A heading, an opening fence or a thematic break: ends a paragraph.
        Other,
    }

    // A line: its kind, its indent, where its content starts (after a list marker) and whether it is a listed marker.
    private readonly record struct Shape(string Line, ShapeKind Kind, int Indent, int Content, bool Marked);

    // One text, collapsed and capped; what is past the cap is never copied.
    private sealed class Point
    {
        private readonly StringBuilder builder = new();

        public bool Cut { get; private set; }

        public void Add(ReadOnlySpan<char> line)
        {
            if (Cut)
            {
                return;
            }

            StringBuilder part = new();
            int room = MaxTextLength - builder.Length - (builder.Length > 0 ? 1 : 0);
            Cut = !TagParser.Collapse(line, part, Math.Max(room, 0), null);
            if (part.Length == 0)
            {
                return;
            }

            if (builder.Length > 0)
            {
                builder.Append(' ');
            }

            builder.Append(part);
        }

        public string Done()
        {
            int length = Math.Min(builder.Length, MaxTextLength);
            if (Cut && length > 0 && char.IsHighSurrogate(builder[length - 1]))
            {
                length--;
            }

            return builder.ToString(0, length).TrimEnd();
        }
    }

    private sealed class Builder
    {
        private readonly List<Point> pros = [];
        private readonly List<Point> cons = [];
        private bool dropped;

        public Builder(int line)
        {
            Line = line;
            TextEnd = line + 1;
            End = line + 1;
        }

        /// <summary>The 0-based line of its item.</summary>
        public int Line { get; }

        /// <summary>The index after the last line of its text.</summary>
        public int TextEnd { get; private set; }

        /// <summary>The index after its last line that is not blank, whatever stands below its item included.</summary>
        public int End { get; private set; }

        /// <summary>Whether it is one of the options read: one with no text at all is not.</summary>
        public bool Kept { get; set; }

        public Point Text { get; } = new();

        public bool More => dropped || Text.Cut || pros.Any(p => p.Cut) || cons.Any(p => p.Cut);

        // The line belongs to this option, and to its text when text is true.
        public void Reach(int line, bool text = false)
        {
            End = line + 1;
            TextEnd = text ? line + 1 : TextEnd;
        }

        // The text to fill of one more pro or con, or null when there are enough.
        public Point? AddPoint(bool pro)
        {
            List<Point> points = pro ? pros : cons;
            if (points.Count == MaxPoints)
            {
                dropped = true;
                return null;
            }

            Point point = new();
            points.Add(point);
            return point;
        }

        public DecisionOption Done() =>
            new(Text.Done(), pros.Select(p => p.Done()).ToList(), cons.Select(c => c.Done()).ToList());
    }
}

/// <summary>A question's options in its note (job 1125, <see cref="DecisionOptions.Locate"/>): what an edit needs to know.</summary>
internal sealed record DecisionOptionPlaces
{
    public DecisionOptionPlaces(DecisionOptions options, IReadOnlyList<string> texts, int items, int? end, string prefix)
    {
        Options = options;
        Texts = texts;
        Items = items;
        End = end;
        Prefix = prefix;
    }

    /// <summary>Returns only the type name: the texts are raw note text.</summary>
    public override string ToString() => nameof(DecisionOptionPlaces);

    /// <summary>The options as read.</summary>
    public DecisionOptions Options { get; }

    /// <summary>The raw text of each option, never cut, its lines joined with one space.</summary>
    public IReadOnlyList<string> Texts { get; }

    /// <summary>How many items count towards the limit, those without any text included.</summary>
    public int Items { get; }

    /// <summary>The 0-based index after the last line of the last option, or <c>null</c> without options.</summary>
    public int? End { get; }

    /// <summary>The indent and list marker one more option starts with (<c>- </c>).</summary>
    public string Prefix { get; }
}
