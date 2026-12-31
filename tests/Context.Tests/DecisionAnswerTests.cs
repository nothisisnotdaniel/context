namespace Context.Tests;

// 1125 AC-2, AC-3, AC-4, AC-8, AC-11, AC-12: the text edits that answer a ?d question and add an option to it.
public sealed class DecisionAnswerTests
{
    private const string Two = "- Postgres\n  - + we know it\n- SQLite\n";

    private static (DecisionAnswerKind Kind, string? Text) Decide(string markdown, int? option, string reason = "")
    {
        (DecisionAnswerKind kind, TextEdit? edit) = DecisionAnswer.Decide(markdown, "ab12", 42, option, reason);
        return (kind, edit?.Apply(markdown));
    }

    private static (DecisionAnswerKind Kind, string? Text) Add(
        string markdown, string title, string pros = "", string cons = "", string reason = "")
    {
        (DecisionAnswerKind kind, TextEdit? edit) = DecisionAnswer.AddOption(markdown, "ab12", 42, title, pros, cons, reason);
        return (kind, edit?.Apply(markdown));
    }

    [Theory]
    // The separator: a colon, or only a space after ? ! . :
    [InlineData("?d ab12-42 Which database\n" + Two, 1, "", "!d ab12-42 Which database: SQLite\n" + Two)]
    [InlineData("?d ab12-42 Which database?\n\n" + Two, 0, "", "!d ab12-42 Which database? Postgres\n\n" + Two)]
    [InlineData("?d ab12-42 Pick now!\n" + Two, 0, "", "!d ab12-42 Pick now! Postgres\n" + Two)]
    [InlineData("?d ab12-42 We pick one.\n" + Two, 0, "", "!d ab12-42 We pick one. Postgres\n" + Two)]
    [InlineData("?d ab12-42 Database:\n" + Two, 0, "", "!d ab12-42 Database: Postgres\n" + Two)]
    // The reason, collapsed to one line; a blank one is left out.
    [InlineData("?d ab12-42 q?\n" + Two, 1, " it is\n fast ", "!d ab12-42 q? SQLite, because it is fast\n" + Two)]
    [InlineData("?d ab12-42 q?\n" + Two, 1, " \n ", "!d ab12-42 q? SQLite\n" + Two)]
    // The token as written and the question's Markdown stay; more lines are joined with one space.
    [InlineData("?d AB12-0042 **Which** `db`  [[X]]?\n" + Two, 1, "", "!d AB12-0042 **Which** `db`  [[X]]? SQLite\n" + Two)]
    [InlineData("?d ab12-42 Which\n  database  \nis it\n" + Two, 1, "", "!d ab12-42 Which database is it: SQLite\n" + Two)]
    [InlineData("?d ab12-42\nWhich\n" + Two, 1, "", "!d ab12-42 Which: SQLite\n" + Two)]
    // As a list item, indented, with another list marker, and with a BOM.
    [InlineData("* ?d ab12-42 q?\n  - a\n  - b\n* next\n", 1, "", "* !d ab12-42 q? b\n  - a\n  - b\n* next\n")]
    [InlineData("\t- ?d ab12-42 q?\n\t  - a\n", 0, "", "\t- !d ab12-42 q? a\n\t  - a\n")]
    [InlineData("\uFEFF?d ab12-42 q?\n- a\n", 0, "", "\uFEFF!d ab12-42 q? a\n- a\n")]
    // An option over more lines is one answer.
    [InlineData("?d ab12-42 q?\n- a\n  b\nc\n", 0, "", "!d ab12-42 q? a b c\n- a\n  b\nc\n")]
    // No newline at the end.
    [InlineData("- a\n\n?d ab12-42 q", null, "", "- a\n\n!d ab12-42 q: No longer needed")]
    public void Decide_Writes(string markdown, int? option, string reason, string expected) =>
        Assert.Equal((DecisionAnswerKind.Done, expected), Decide(markdown, option, reason));

    [Fact]
    public void NoLongerNeeded_WithAndWithoutAReason_KeepsTheOptions()
    {
        string note = "?d ab12-42 Which?\n" + Two;

        Assert.Equal("!d ab12-42 Which? No longer needed\n" + Two, Decide(note, null).Text);
        Assert.Equal("!d ab12-42 Which? No longer needed, because we stopped\n" + Two, Decide(note, null, "we stopped").Text);
    }

    // AC-8: everything outside the paragraph stays byte for byte: other markers (unnumbered too), fences, CRLF.
    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void Decide_ChangesOnlyTheParagraph(string newline)
    {
        string before = "\uFEFF# Head  \n\n?d bare question\n\n!d other-1 text \n\n```\n?d ab12-42 in code\n```\n\n".Replace("\n", newline, StringComparison.Ordinal);
        string after = "\n\n- one  \n  - + pro\t\n- two\n\n\n?d cd34-7 foreign?\n- !d 12 plain\n\ttail ".Replace("\n", newline, StringComparison.Ordinal);
        string note = $"{before}?d ab12-42 long{newline}question{after}";

        (DecisionAnswerKind kind, string? text) = Decide(note, 1, "why");

        Assert.Equal(DecisionAnswerKind.Done, kind);
        Assert.Equal($"{before}!d ab12-42 long question: two, because why{after}", text);
    }

    [Fact]
    public void Decide_ForeignAndEarlierPrefix_AreFoundByTheTokenAsWritten()
    {
        string note = "?d ab12-7 mine?\n- a\n\n?d zz99-7 theirs?\n- b\n";

        (DecisionAnswerKind kind, TextEdit? edit) = DecisionAnswer.Decide(note, "zz99", 7, 0, string.Empty);

        Assert.Equal(DecisionAnswerKind.Done, kind);
        Assert.Equal("?d ab12-7 mine?\n- a\n\n!d zz99-7 theirs? b\n- b\n", edit!.Apply(note));
    }

    // The answer is never cut, though the index keeps only the start of a long text.
    [Fact]
    public void Decide_LongQuestionAndOption_AreWrittenWhole()
    {
        string question = new('q', DecisionParser.MaxTextLength + 50);
        string option = new('o', DecisionOptions.MaxTextLength + 50);

        Assert.Equal($"!d ab12-42 {question}: {option}\n- {option}\n", Decide($"?d ab12-42 {question}\n- {option}\n", 0).Text);
    }

    // AC-14: a change past the length the page shows is a change too, since the whole text is written; one of whitespace
    // or of the lines around the question is not.
    [Theory]
    [InlineData("?d ab12-42 {q}\n- {o}\n", true)]
    [InlineData("# Plan\n\n?d ab12-42 {q}\n-   {o}\n", true)]
    [InlineData("?d ab12-42 {q}x\n- {o}\n", false)]
    [InlineData("?d ab12-42 {q}\n- {o}x\n", false)]
    public void SameAs_ComparesWholeTexts(string changed, bool same)
    {
        string question = new('q', DecisionParser.MaxTextLength + 50);
        string option = new('o', DecisionOptions.MaxTextLength + 50);
        DecisionQuestion Read(string note) => DecisionAnswer.Find(
            note.Replace("{q}", question, StringComparison.Ordinal).Replace("{o}", option, StringComparison.Ordinal), "ab12", 42)!;

        Assert.Equal(same, Read("?d ab12-42 {q}\n- {o}\n").SameAs(Read(changed)));
    }

    // AC-19: what the parsers and the screen clean stays raw in the note.
    [Fact]
    public void Decide_KeepsHiddenCharactersRaw()
    {
        const string Hidden = "x\u00ADy\u061Cz\u2061\U000E0041 a\u2028b\u2029c\u0085d";

        Assert.Equal($"!d ab12-42 {Hidden}: {Hidden}\n- {Hidden}\n", Decide($"?d ab12-42 {Hidden}\n- {Hidden}\n", 0).Text);
    }

    [Fact]
    public void Decide_Refusals()
    {
        string note = "?d ab12-42 q?\n- a\n-  \n  - + only a pro\n";

        Assert.Equal(DecisionAnswerKind.NoOption, Decide(note, 2).Kind);
        Assert.Equal(DecisionAnswerKind.NoOption, Decide(note, -1).Kind);
        Assert.Equal(DecisionAnswerKind.OptionWithoutText, Decide(note, 1).Kind);
        Assert.Equal(DecisionAnswerKind.TooLong, Decide(note, 0, new string('r', 501)).Kind);
        Assert.Equal(DecisionAnswerKind.Done, Decide(note, 0, new string('r', 500)).Kind);
        Assert.Equal(DecisionAnswerKind.NotOpen, Decide("!d ab12-42 q? a\n- a\n", 0).Kind);
        Assert.Equal(DecisionAnswerKind.NotOpen, Decide("?d ab12-43 q?\n- a\n", 0).Kind);
        Assert.Equal(DecisionAnswerKind.NotOpen, Decide("nothing", 0).Kind);
    }

    [Theory]
    // After the last option and everything below it.
    [InlineData("?d ab12-42 q?\n\n- a\n  - + x\n\n  more\n\nText.\n", "?d ab12-42 q?\n\n- a\n  - + x\n\n  more\n- new\n\nText.\n")]
    [InlineData("?d ab12-42 q?\n- a\nlazy\n# Head\n", "?d ab12-42 q?\n- a\nlazy\n- new\n# Head\n")]
    // The blank line keeps the text below from running on in the new item.
    [InlineData("?d ab12-42 q?\n- a\n  ```\n  code\n\n  ```\nText.\n", "?d ab12-42 q?\n- a\n  ```\n  code\n\n  ```\n- new\n\nText.\n")]
    [InlineData("?d ab12-42 q?\n- a\n- !d ab12-1 done\n", "?d ab12-42 q?\n- a\n- new\n- !d ab12-1 done\n")]
    // With the list's marker and indent.
    [InlineData("?d ab12-42 q?\n * a\n", "?d ab12-42 q?\n * a\n * new\n")]
    [InlineData("- ?d ab12-42 q?\n    + a\n- next\n", "- ?d ab12-42 q?\n    + a\n    + new\n- next\n")]
    // Without options: a new list right after the question, nested when the question is a list item.
    [InlineData("?d ab12-42 q?", "?d ab12-42 q?\n- new")]
    [InlineData("?d ab12-42 q?\nmore\n\nText.\n", "?d ab12-42 q?\nmore\n- new\n\nText.\n")]
    [InlineData("?d ab12-42 q?\n# Head\n", "?d ab12-42 q?\n- new\n# Head\n")]
    [InlineData("  * ?d ab12-42 q?\n  * next\n", "  * ?d ab12-42 q?\n    * new\n  * next\n")]
    [InlineData("\uFEFF- ?d ab12-42 q?\n", "\uFEFF- ?d ab12-42 q?\n  - new\n")]
    [InlineData("?d ab12-42 q?\r\n\r\nText.\r\n", "?d ab12-42 q?\r\n- new\r\n\r\nText.\r\n")]
    // The list has only an item that is a decision.
    [InlineData("- ?d ab12-42 q?\n    - !d ab12-1 x\n", "- ?d ab12-42 q?\n    - new\n    - !d ab12-1 x\n")]
    public void AddOption_Place(string markdown, string expected) =>
        Assert.Equal((DecisionAnswerKind.Done, expected), Add(markdown, "new"));

    [Fact]
    public void AddOption_WritesProsConsAndReason_AndCanBeChosen()
    {
        (DecisionAnswerKind kind, string? text) = Add(
            "?d ab12-42 q?\n* a\n", "  My \t option ", "fast\n\n  small  file \n", "one writer", "I like\nit");

        Assert.Equal(DecisionAnswerKind.Done, kind);
        Assert.Equal(
            "?d ab12-42 q?\n* a\n* My option\n  * + fast\n  * + small file\n  * - one writer\n  * Reason: I like it\n", text);
        DecisionOption added = DecisionAnswer.Find(text!, "ab12", 42)!.Options.Options[1];
        Assert.Equal(("My option", "fast|small file", "one writer"), (added.Text, string.Join('|', added.Pros), string.Join('|', added.Cons)));
        Assert.StartsWith("!d ab12-42 q? My option\n", Decide(text!, 1).Text, StringComparison.Ordinal);
    }

    [Theory]
    // AC-12: read again, these are not one more option with every marker as before.
    [InlineData("!d ")]
    [InlineData("!d an answer")]
    [InlineData("?d ab12-9 another")]
    [InlineData("- -")]
    [InlineData("**")]
    public void AddOption_TitleThatReadsAsSomethingElse_IsRefused(string title) =>
        Assert.Equal((DecisionAnswerKind.Misread, null), Add("?d ab12-42 q?\n" + (title == "**" ? "* a\n" : "- a\n"), title));

    [Fact]
    public void AddOption_Refusals()
    {
        const string Note = "?d ab12-42 q?\n- a\n";
        string Lines(int count) => string.Join('\n', Enumerable.Repeat("p", count));

        Assert.Equal((DecisionAnswerKind.BlankTitle, null), Add(Note, " \n\t"));
        Assert.Equal(DecisionAnswerKind.Done, Add(Note, new string('t', 500), Lines(20), Lines(20), new string('r', 500)).Kind);
        Assert.Equal(DecisionAnswerKind.TooLong, Add(Note, new string('t', 501)).Kind);
        Assert.Equal(DecisionAnswerKind.TooLong, Add(Note, "t", new string('p', 501)).Kind);
        Assert.Equal(DecisionAnswerKind.TooLong, Add(Note, "t", "", new string('c', 501)).Kind);
        Assert.Equal(DecisionAnswerKind.TooLong, Add(Note, "t", reason: new string('r', 501)).Kind);
        Assert.Equal(DecisionAnswerKind.TooManyPoints, Add(Note, "t", Lines(21)).Kind);
        Assert.Equal(DecisionAnswerKind.TooManyPoints, Add(Note, "t", "", Lines(21)).Kind);
        string twenty = "?d ab12-42 q?\n" + string.Concat(Enumerable.Range(1, 20).Select(i => $"- o{i}\n"));
        Assert.Equal(DecisionAnswerKind.TooManyOptions, Add(twenty, "t").Kind);
        Assert.Equal(DecisionAnswerKind.Done, Add(twenty.Replace("- o20\n", "", StringComparison.Ordinal), "t").Kind);
        Assert.Equal(DecisionAnswerKind.NotOpen, Add("!d ab12-42 q?\n", "t").Kind);
    }

    // A long note with many markers: both edits touch only their place (the scans are linear, so this takes no time).
    [Fact]
    public void LongNote_WithManyMarkers()
    {
        string many = string.Concat(Enumerable.Range(1, 5000).Select(i => $"- ?d zz99-{i} q{i}\n  - a\n\n"));
        string note = $"{many}?d ab12-42 q?\n- a\n\n{many}";

        Assert.Equal($"{many}!d ab12-42 q? a\n- a\n\n{many}", Decide(note, 0).Text);
        Assert.Equal($"{many}?d ab12-42 q?\n- a\n- new\n\n{many}", Add(note, "new").Text);
    }

    // A mixed note keeps the ending of every line outside the edit.
    [Fact]
    public void WithEdit_KeepsTheOtherLinesEndings()
    {
        const string Raw = "# a\r\n?d ab12-42 q\nmore\r\n- x\n- y\r\n";
        (string text, bool crlf, IReadOnlyList<bool>? flags) = LineEndings.Read(Raw);
        EditableNote opened = new("N", "N.md", text, "v", crlf, false, flags);

        TextEdit decided = DecisionAnswer.Decide(text, "ab12", 42, 0, string.Empty).Edit!;
        TextEdit added = DecisionAnswer.AddOption(text, "ab12", 42, "z", string.Empty, string.Empty, string.Empty).Edit!;

        Assert.Equal("# a\r\n!d ab12-42 q more: x\r\n- x\n- y\r\n", LineEndings.ApplyInLines(LineEndings.WithEdit(opened, decided), decided.Apply(text)));
        Assert.Equal("# a\r\n?d ab12-42 q\nmore\r\n- x\n- y\r\n- z\r\n", LineEndings.ApplyInLines(LineEndings.WithEdit(opened, added), added.Apply(text)));
    }
}
