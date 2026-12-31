namespace Context;

/// <summary>Whether a decision of Verdict can be written (<see cref="VerdictEdit"/>).</summary>
internal enum VerdictEditKind
{
    /// <summary>The edit can be written.</summary>
    Done,

    /// <summary>The edited note would not read as exactly this change.</summary>
    Misread,

    /// <summary>The note ends inside a fenced code block, so a paragraph at its end would be code.</summary>
    OpenFence,
}

/// <summary>
/// What a decision of Verdict (job 1138) changes in the text of a note: pure strings, nothing is written here. An edit
/// is <see cref="VerdictEditKind.Done"/> only when the app's own parsers read the result as that one decision and find
/// nothing else in Verdict's texts (<see cref="VerdictDecisionText.CreatesNothing"/>).
/// </summary>
internal sealed record VerdictEdit
{
    /// <summary>The text a missing decisions note starts with.</summary>
    public const string NewNote = "# " + VerdictArrivals.NoteName + "\n";

    private VerdictEdit(VerdictEditKind kind, string text, IReadOnlyList<TextEdit> edits, string paragraph, VerdictTakenText? written)
    {
        Kind = kind;
        Text = text;
        Edits = edits;
        Paragraph = paragraph;
        Written = written;
    }

    /// <summary>Returns only the type name: the texts are raw note text.</summary>
    public override string ToString() => nameof(VerdictEdit);

    public VerdictEditKind Kind { get; }

    /// <summary>The note's whole text after the edit.</summary>
    public string Text { get; }

    /// <summary>The changes, one after another; more than one only when the note also gets its folder line.</summary>
    public IReadOnlyList<TextEdit> Edits { get; }

    /// <summary>The decision's paragraph, one line, as it is written.</summary>
    public string Paragraph { get; }

    /// <summary>What to record about the paragraph; <c>null</c> when it can't be written.</summary>
    public VerdictTakenText? Written { get; }

    /// <summary>
    /// Replaces the paragraph of <paramref name="offer"/>'s place, a question or the decision taken earlier, under the
    /// same number.
    /// </summary>
    public static VerdictEdit ReplaceDecision(VerdictOffer offer, VerdictNames names, TimeZoneInfo zone)
    {
        if (offer is not { Place: { } place, Token: string token })
        {
            return Refused(VerdictEditKind.Misread);
        }

        string paragraph = VerdictDecisionText.Paragraph(token, offer.Asked, offer.Decision, names, zone);
        string plain = VerdictDecisionText.PlainParagraph(token, offer.Asked, offer.Decision, names, zone);
        if (DecisionAnswer.Rewrite(place.Markdown, place.Marker, paragraph).Edit is not { } edit)
        {
            return Refused(VerdictEditKind.Misread);
        }

        string text = edit.Apply(place.Markdown);
        string plainText = new TextEdit(edit.Start, edit.Length, plain).Apply(place.Markdown);
        ParsedDecision? marker = DecisionParser.Markers(text).FirstOrDefault(m => m.MarkerIndex == edit.Start);
        return Checked(text, plainText, [edit], paragraph, plain, marker, offer.Asked, offer.Decision);
    }

    /// <summary>
    /// Adds <paramref name="decision"/> as a paragraph of its own at the end of the note <paramref name="before"/> under
    /// the new number <paramref name="token"/>, and the note's <c>decision-folder::</c> line when
    /// <paramref name="folder"/> is given (as a save does with a new number).
    /// </summary>
    public static VerdictEdit AppendDecision(
        string before, Guid? folder, string token, VerdictDecision decision, VerdictNames names, TimeZoneInfo zone)
    {
        List<TextEdit> edits = [];
        string text = before;
        if (folder is Guid guid)
        {
            string withLine = DecisionFolder.WithFolderLine(before, guid);
            int same = 0;
            while (same < before.Length && before[same] == withLine[same])
            {
                same++;
            }

            edits.Add(new TextEdit(same, 0, withLine.Substring(same, withLine.Length - before.Length)));
            text = withLine;
        }

        string paragraph = VerdictDecisionText.Paragraph(token, null, decision, names, zone);
        string plain = VerdictDecisionText.PlainParagraph(token, null, decision, names, zone);
        string gap = BlankLineAfter(text);
        TextEdit last = new(text.Length, 0, $"{gap}{paragraph}\n");
        edits.Add(last);
        string edited = last.Apply(text);
        int start = text.Length + gap.Length;

        // A line in a fence is no line for the parsers, however the fence was opened.
        if (!TagParser.NumberedLinesOutsideFences(edited).Any(l => l.Number == edited.AsSpan(0, start).Count('\n') + 1))
        {
            return Refused(VerdictEditKind.OpenFence);
        }

        IReadOnlyList<ParsedDecision> earlier = DecisionParser.Markers(text);
        IReadOnlyList<ParsedDecision> now = DecisionParser.Markers(edited);
        bool asMeant = now.Count == earlier.Count + 1
            && earlier.Zip(now).All(m => m.First.Open == m.Second.Open && m.First.Token == m.Second.Token && m.First.Text == m.Second.Text);
        ParsedDecision? marker = asMeant && now[^1].MarkerIndex == start ? now[^1] : null;
        return Checked(edited, $"{text}{gap}{plain}\n", edits, paragraph, plain, marker, null, decision, token);
    }

    // The edit when marker is the decision just written and Verdict's texts create nothing: in the note, and in the
    // paragraph alone, as the note's own fences or limits could hide it now and not later.
    private static VerdictEdit Checked(
        string text,
        string plainText,
        IReadOnlyList<TextEdit> edits,
        string paragraph,
        string plain,
        ParsedDecision? marker,
        string? asked,
        VerdictDecision decision,
        string? token = null)
    {
        if (marker is not { Open: false, Token: string number } || (token is not null && token != number)
            || DecisionAnswer.Paragraph(text, marker) != paragraph
            || !VerdictDecisionText.CreatesNothing(text, plainText)
            || !VerdictDecisionText.CreatesNothing(paragraph, plain))
        {
            return Refused(VerdictEditKind.Misread);
        }

        int length = (asked ?? VerdictDecisionText.Question(decision)).Length;
        return new VerdictEdit(
            VerdictEditKind.Done, text, edits, paragraph, new VerdictTakenText(number, length, VerdictTaken.HashOf(paragraph)));
    }

    private static VerdictEdit Refused(VerdictEditKind kind) => new(kind, string.Empty, [], string.Empty, null);

    // What to add so that text ends with a blank line, or is empty.
    private static string BlankLineAfter(string text)
    {
        string[] lines = text.Split('\n');
        bool started = lines[^1].Length > 0;
        bool blank = string.IsNullOrWhiteSpace(started ? lines[^1] : lines.Length > 1 ? lines[^2] : string.Empty);
        return (started ? "\n" : string.Empty) + (blank ? string.Empty : "\n");
    }
}

/// <summary>
/// What the user confirms before a decision of Verdict is written (job 1138): the note, its text as it was read, and the
/// exact edit.
/// </summary>
internal sealed record VerdictPreview
{
    public VerdictPreview(VerdictOffer offer, string note, EditableNote? opened, VerdictEdit edit)
    {
        Offer = offer;
        Note = note;
        Opened = opened;
        Edit = edit;
    }

    /// <summary>Returns only the type name: the texts are raw note text.</summary>
    public override string ToString() => nameof(VerdictPreview);

    public VerdictOffer Offer { get; }

    /// <summary>The full name of the note it goes into.</summary>
    public string Note { get; }

    /// <summary>The note as it was read, or <c>null</c> when it is new.</summary>
    public EditableNote? Opened { get; }

    public VerdictEdit Edit { get; }
}
