namespace Context;

/// <summary>One replacement in a text: <see cref="Length"/> chars at <see cref="Start"/> become <see cref="Text"/>.</summary>
internal sealed record TextEdit
{
    public TextEdit(int start, int length, string text)
    {
        Start = start;
        Length = length;
        Text = text;
    }

    /// <summary>Returns only the type name: the text is raw note text.</summary>
    public override string ToString() => nameof(TextEdit);

    public int Start { get; }

    public int Length { get; }

    public string Text { get; }

    /// <summary><paramref name="text"/> with this edit made.</summary>
    public string Apply(string text) => string.Concat(text.AsSpan(0, Start), Text, text.AsSpan(Start + Length));
}

/// <summary>What <see cref="DecisionAnswer"/> made of a request: an edit, or why there is none.</summary>
internal enum DecisionAnswerKind
{
    /// <summary>The edit can be written.</summary>
    Done,

    /// <summary>The note has no such open question.</summary>
    NotOpen,

    /// <summary>There is no such option.</summary>
    NoOption,

    /// <summary>The chosen option has pros or cons but no text of its own to write as the answer.</summary>
    OptionWithoutText,

    /// <summary>The new option's title is blank.</summary>
    BlankTitle,

    /// <summary>The question has <see cref="DecisionOptions.MaxOptions"/> options already.</summary>
    TooManyOptions,

    /// <summary>More than <see cref="DecisionOptions.MaxPoints"/> pros or cons.</summary>
    TooManyPoints,

    /// <summary>A typed text is longer than <see cref="DecisionOptions.MaxTextLength"/>.</summary>
    TooLong,

    /// <summary>The edited note would not read as meant, for example because a title is itself a marker.</summary>
    Misread,
}

/// <summary>An open question as its note has it (job 1125): where it is, its text and its options.</summary>
internal sealed record DecisionQuestion
{
    public DecisionQuestion(ParsedDecision marker, string asked, DecisionOptionPlaces places)
    {
        Marker = marker;
        Asked = asked;
        Places = places;
    }

    /// <summary>Returns only the type name: the texts are raw note text.</summary>
    public override string ToString() => nameof(DecisionQuestion);

    /// <summary>The question's marker and paragraph.</summary>
    public ParsedDecision Marker { get; }

    /// <summary>The question's whole raw text, never cut, its lines joined with one space.</summary>
    public string Asked { get; }

    /// <summary>Where its options stand, with their whole raw texts.</summary>
    public DecisionOptionPlaces Places { get; }

    /// <summary>Its options, in note order.</summary>
    public DecisionOptions Options => Places.Options;

    /// <summary>
    /// Whether <paramref name="other"/> asks the same with the same options, wherever it stands. The question and the
    /// option texts are compared whole, since a decision writes them whole; only whitespace makes no difference.
    /// </summary>
    public bool SameAs(DecisionQuestion other) =>
        SameText(Asked, other.Asked)
        && DecisionAnswer.SameOptions(Options, other.Options)
        && Places.Texts.Zip(other.Places.Texts).All(p => SameText(p.First, p.Second));

    private static bool SameText(string one, string other) =>
        string.Equals(TagParser.CollapseWhitespace(one), TagParser.CollapseWhitespace(other), StringComparison.Ordinal);
}

/// <summary>
/// Answers an open question in its note's text, and adds an option to it (job 1125). Pure text edits that touch nothing
/// but the question's paragraph, or only insert the option's lines; each is read again before it is given out, so an
/// edit that would read as something else is refused. Works on text with <c>\n</c> and with <c>\r\n</c>.
/// </summary>
internal static class DecisionAnswer
{
    /// <summary>The answer written when a question is closed without choosing.</summary>
    public const string NoLongerNeeded = "No longer needed";

    /// <summary>
    /// The first open question in <paramref name="markdown"/> whose token is <paramref name="prefix"/> (as written, lower
    /// case) and <paramref name="number"/>, or <c>null</c>.
    /// </summary>
    public static DecisionQuestion? Find(string markdown, string prefix, int number)
    {
        ParsedDecision? marker = DecisionParser.MayHaveMarker(markdown)
            ? DecisionParser.Parse(markdown).FirstOrDefault(d => Matches(d, prefix, number))
            : null;
        return marker is null
            ? null
            : new DecisionQuestion(marker, Asked(markdown, marker), DecisionOptions.Locate(markdown, marker.Line));
    }

    // The question's paragraph after its marker, its lines joined with one space.
    private static string Asked(string markdown, ParsedDecision marker)
    {
        List<(int Start, string Line)> lines = DecisionParser.Lines(markdown);
        int first = marker.Line - 1;
        int end = DecisionParser.ParagraphEnd(lines, first);
        List<string> parts = [lines[first].Line[(marker.MarkerEnd - lines[first].Start)..]];
        parts.AddRange(lines.Skip(first + 1).Take(end - first - 1).Select(l => l.Line));
        return string.Join(' ', parts.Select(p => p.Trim()).Where(p => p.Length > 0));
    }

    /// <summary>
    /// Turns the question into a decision on one line, <c>!d &lt;token&gt; &lt;question&gt;: &lt;answer&gt;, because
    /// &lt;reason&gt;</c>: the answer is the raw text of the option at <paramref name="option"/> (0-based), or
    /// <see cref="NoLongerNeeded"/> for <c>null</c>; after a question that ends in <c>?</c>, <c>!</c>, <c>.</c> or
    /// <c>:</c> there is no colon; a blank <paramref name="reason"/> is left out.
    /// </summary>
    public static (DecisionAnswerKind Kind, TextEdit? Edit) Decide(string markdown, string prefix, int number, int? option, string reason)
    {
        if (Find(markdown, prefix, number) is not { } question)
        {
            return (DecisionAnswerKind.NotOpen, null);
        }

        string answer = NoLongerNeeded;
        if (option is int chosen)
        {
            IReadOnlyList<string> texts = question.Places.Texts;
            if (chosen < 0 || chosen >= texts.Count)
            {
                return (DecisionAnswerKind.NoOption, null);
            }

            answer = texts[chosen];
            if (answer.Length == 0)
            {
                return (DecisionAnswerKind.OptionWithoutText, null);
            }
        }

        string why = TagParser.CollapseWhitespace(reason);
        if (why.Length > DecisionOptions.MaxTextLength)
        {
            return (DecisionAnswerKind.TooLong, null);
        }

        List<(int Start, string Line)> lines = DecisionParser.Lines(markdown);
        ParsedDecision marker = question.Marker;
        int end = DecisionParser.ParagraphEnd(lines, marker.Line - 1);
        string asked = question.Asked;
        string separator = asked[^1] is '?' or '!' or '.' or ':' ? " " : ": ";
        string token = markdown[(marker.MarkerIndex + DecisionParser.OpenMarker.Length)..marker.MarkerEnd];
        string written = $"{DecisionParser.Marker}{token} {asked}{separator}{answer}{(why.Length > 0 ? ", because " + why : string.Empty)}";
        int stop = lines[end - 1].Start + lines[end - 1].Line.Length;
        TextEdit edit = new(marker.MarkerIndex, stop - marker.MarkerIndex, written);

        string edited = edit.Apply(markdown);
        IReadOnlyList<ParsedDecision> before = DecisionParser.Markers(markdown);
        IReadOnlyList<ParsedDecision> after = DecisionParser.Markers(edited);
        int at = IndexOf(before, marker);
        bool asMeant = after.Count == before.Count
            && !after[at].Open && after[at].Line == marker.Line && Matches(after[at], prefix, number, open: false)
            && Enumerable.Range(0, before.Count).All(i => i == at || SameMarker(before[i], after[i]))
            && SameOptions(question.Options, DecisionOptions.Read(edited, [marker.Line])[0]);
        return asMeant ? (DecisionAnswerKind.Done, edit) : (DecisionAnswerKind.Misread, null);
    }

    /// <summary>
    /// Adds an option below the question's last one, or as the first item of a new list right after the question:
    /// <c>- title</c>, then <c>  - + pro</c>, <c>  - - con</c> and <c>  - Reason: reason</c>, with the list's own indent
    /// and list marker. <paramref name="pros"/> and <paramref name="cons"/> hold one per line; blank ones are left out.
    /// </summary>
    public static (DecisionAnswerKind Kind, TextEdit? Edit) AddOption(
        string markdown, string prefix, int number, string title, string pros, string cons, string reason)
    {
        if (Find(markdown, prefix, number) is not { } question)
        {
            return (DecisionAnswerKind.NotOpen, null);
        }

        DecisionOption added = new(TagParser.CollapseWhitespace(title), Points(pros), Points(cons));
        string why = TagParser.CollapseWhitespace(reason);
        if (added.Text.Length == 0)
        {
            return (DecisionAnswerKind.BlankTitle, null);
        }

        if (added.Pros.Count > DecisionOptions.MaxPoints || added.Cons.Count > DecisionOptions.MaxPoints)
        {
            return (DecisionAnswerKind.TooManyPoints, null);
        }

        if (added.Pros.Concat(added.Cons).Append(added.Text).Append(why).Any(t => t.Length > DecisionOptions.MaxTextLength))
        {
            return (DecisionAnswerKind.TooLong, null);
        }

        DecisionOptionPlaces places = question.Places;
        if (places.Items >= DecisionOptions.MaxOptions)
        {
            return (DecisionAnswerKind.TooManyOptions, null);
        }

        string top = places.Prefix;
        string sub = top[..^2] + "  " + top[^2..];
        List<string> written =
        [
            top + added.Text,
            .. added.Pros.Select(p => $"{sub}+ {p}"),
            .. added.Cons.Select(c => $"{sub}- {c}"),
        ];
        if (why.Length > 0)
        {
            written.Add($"{sub}Reason: {why}");
        }

        List<(int Start, string Line)> lines = DecisionParser.Lines(markdown);
        int below = places.End ?? DecisionParser.ParagraphEnd(lines, question.Marker.Line - 1);
        string newline = markdown.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        string block = string.Join(newline, written);

        // Before the line below, so that every line there is keeps its own ending; or after a last line without one. A
        // blank line follows only when the line below would run on in the new item.
        DecisionOptions expected = new([.. question.Options.Options, added], question.Options.More);
        TextEdit[] edits = below < lines.Count
            ? [new(lines[below].Start, 0, block + newline), new(lines[below].Start, 0, block + newline + newline)]
            : [new(markdown.Length, 0, newline + block)];
        return edits.FirstOrDefault(e => ReadsAs(markdown, e, question.Marker.Line, expected)) is { } edit
            ? (DecisionAnswerKind.Done, edit)
            : (DecisionAnswerKind.Misread, null);
    }

    // Whether the edited note has every marker as before and exactly these options for the question on line.
    private static bool ReadsAs(string markdown, TextEdit edit, int line, DecisionOptions expected)
    {
        string edited = edit.Apply(markdown);
        IReadOnlyList<ParsedDecision> before = DecisionParser.Markers(markdown);
        IReadOnlyList<ParsedDecision> after = DecisionParser.Markers(edited);
        return after.Count == before.Count
            && Enumerable.Range(0, before.Count).All(i => SameMarker(before[i], after[i]))
            && SameOptions(expected, DecisionOptions.Read(edited, [line])[0]);
    }

    internal static bool SameOptions(DecisionOptions one, DecisionOptions other) =>
        one.More == other.More && one.Options.Count == other.Options.Count
        && one.Options.Zip(other.Options).All(p => string.Equals(p.First.Text, p.Second.Text, StringComparison.Ordinal)
            && p.First.Pros.SequenceEqual(p.Second.Pros, StringComparer.Ordinal)
            && p.First.Cons.SequenceEqual(p.Second.Cons, StringComparer.Ordinal));

    // The typed lines as points: each collapsed, blank ones left out.
    private static List<string> Points(string typed) =>
        typed.Split('\n').Select(l => TagParser.CollapseWhitespace(l)).Where(l => l.Length > 0).ToList();

    private static bool Matches(ParsedDecision marker, string prefix, int number, bool open = true) =>
        marker.Open == open && marker.Number == number && string.Equals(marker.Prefix, prefix, StringComparison.Ordinal);

    private static bool SameMarker(ParsedDecision one, ParsedDecision other) =>
        one.Open == other.Open && one.Number == other.Number && string.Equals(one.Prefix, other.Prefix, StringComparison.Ordinal)
        && string.Equals(one.Text, other.Text, StringComparison.Ordinal);

    private static int IndexOf(IReadOnlyList<ParsedDecision> markers, ParsedDecision marker)
    {
        int at = 0;
        while (markers[at].MarkerIndex != marker.MarkerIndex)
        {
            at++;
        }

        return at;
    }
}
