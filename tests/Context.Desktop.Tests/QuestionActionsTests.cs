using System.Text;

namespace Context.Tests;

// 1125 AC-2, AC-3, AC-4, AC-5, AC-9, AC-12, AC-13, AC-15, AC-16, AC-19: DesktopState.OpenQuestion and the two writing
// actions of the decision page, DecideQuestion and AddQuestionOption, on real files: the bytes written, the version
// kept, a note changed or deleted between the read and the write, and a write that fails.
public sealed class QuestionActionsTests : IDisposable
{
    private static readonly string Line = DesktopFixture.DecisionFolderLine;

    // A question with two options, another open question and a bare marker, with CRLF line endings.
    private static readonly string Plan =
        $"# Plan\r\n{Line}\r\n\r\n?d ab12-42 Which database,\r\nfor *now*?\r\n\r\n- SQLite\r\n  - + no server\r\n- Postgres\r\n\r\n"
        + "?d ab12-43 When?\r\n\r\n!d bare\r\n";

    private readonly DesktopFixture data = new();

    public QuestionActionsTests() => data.WriteDecisionFolder();

    public void Dispose() => data.Dispose();

    // AC-2, AC-8, AC-9, AC-16: the question's paragraph becomes one !d line; every other byte stays, the bare marker is
    // not numbered, the previous bytes are a version, and the number counts as decided.
    [Fact]
    public async Task Decide_WritesOnlyTheParagraph_KeepsVersion_CountsAsDecided()
    {
        QuestionView shown = await Shown(Plan);

        ActionResult result = await data.Actions!.DecideQuestion(shown.Note!, shown.Prefix, shown.Number, 0, " it is\nfast ");

        string expected = Plan.Replace(
            "?d ab12-42 Which database,\r\nfor *now*?", "!d ab12-42 Which database, for *now*? SQLite, because it is fast", StringComparison.Ordinal);
        Assert.Equal((ActionKind.Done, "Plan"), (result.Kind, result.Text));
        Assert.Equal(expected, Written());
        Assert.Equal(expected.Replace("\r\n", "\n", StringComparison.Ordinal), result.Note!.Text);
        Assert.Equal([Plan], Versions());
        Assert.Contains(42, DecisionNumberFile.Read(data.Root)!.Decided["ab12"]);
        Assert.DoesNotContain(43, DecisionNumberFile.Read(data.Root)!.Decided["ab12"]);
        Assert.Equal(QuestionViewKind.NotOpen, (await data.State!.OpenQuestion(new DecisionRef(null, 42))).Kind);
    }

    // AC-5, AC-9: ?d typed over a number decided on the page is !d again after the save, with the message.
    [Fact]
    public async Task Decide_ThenReopenedByHand_DecisionAgain()
    {
        QuestionView shown = await Shown($"# Plan\n{Line}\n\n?d ab12-42 ship\n");
        ActionResult decided = await data.Actions!.DecideQuestion(shown.Note!, shown.Prefix, shown.Number, null, "");
        string text = $"# Plan\n{Line}\n\n!d ab12-42 ship: No longer needed\n";
        Assert.Equal(text, Written());

        ActionResult again = await data.Actions.SaveNote(decided.Note!, text.Replace("!d", "?d", StringComparison.Ordinal));

        Assert.Equal(text, Written());
        Assert.Equal(
            "ab12-42 is already decided, so it is !d again. Decisions can't be reopened; ask a new question instead.",
            DesktopActions.DecisionNoticeText(again.Decisions));
    }

    // AC-3, AC-11, AC-16: the option's lines go below the last option, nothing else changes, the previous bytes are a
    // version, and the new option can be chosen from the saved note.
    [Fact]
    public async Task AddOption_WritesOnlyItsLines_ThenItCanBeChosen()
    {
        QuestionView shown = await Shown(Plan);

        ActionResult added = await data.Actions!.AddQuestionOption(
            shown.Note!, shown.Prefix, shown.Number, "DuckDB", "fast\n\nsmall", "new", "a try");

        string expected = Plan.Replace(
            "- Postgres\r\n", "- Postgres\r\n- DuckDB\r\n  - + fast\r\n  - + small\r\n  - - new\r\n  - Reason: a try\r\n", StringComparison.Ordinal);
        Assert.Equal(ActionKind.Done, added.Kind);
        Assert.Equal(expected, Written());
        Assert.Equal([Plan], Versions());

        ActionResult decided = await data.Actions.DecideQuestion(added.Note!, shown.Prefix, shown.Number, 2, "");

        Assert.Equal(ActionKind.Done, decided.Kind);
        Assert.Contains("!d ab12-42 Which database, for *now*? DuckDB\r\n\r\n- SQLite", Written(), StringComparison.Ordinal);
    }

    // AC-12: each refusal has its own text and writes nothing.
    [Fact]
    public async Task Refusals_WriteNothing()
    {
        QuestionView shown = await Shown(Plan);
        string longText = new string('x', DecisionOptions.MaxTextLength + 1);
        string manyLines = string.Concat(Enumerable.Repeat("x\n", DecisionOptions.MaxPoints + 1));

        Assert.Equal(DesktopActions.OptionTitleBlankText, await Add(" \n ", ""));
        Assert.Equal(DesktopActions.DecisionTextTooLongText, await Add(longText, ""));
        Assert.Equal(DesktopActions.DecisionTextTooLongText, await Add("x", longText));
        Assert.Equal(DesktopActions.TooManyPointsText, await Add("x", manyLines));
        Assert.Equal(DesktopActions.DecisionMisreadText, await Add("!d done", ""));
        ActionResult reason = await data.Actions!.DecideQuestion(shown.Note!, shown.Prefix, shown.Number, 0, longText);
        Assert.Equal((ActionKind.Refused, DesktopActions.DecisionTextTooLongText), (reason.Kind, reason.Text));
        ActionResult gone = await data.Actions.DecideQuestion(shown.Note!, shown.Prefix, 99, 0, "");
        Assert.Equal((ActionKind.Refused, DesktopActions.QuestionNotOpenText), (gone.Kind, gone.Text));

        Assert.Equal(Plan, Written());
        Assert.Empty(Versions());

        async Task<string> Add(string title, string pros)
        {
            ActionResult result = await data.Actions!.AddQuestionOption(shown.Note!, shown.Prefix, shown.Number, title, pros, "", "");
            Assert.Equal((ActionKind.Refused, ActionReason.Invalid), (result.Kind, result.Reason));
            return result.Text;
        }
    }

    // AC-12: a question that has the most options takes no more.
    [Fact]
    public async Task AddOption_TwentyAlready_Refused()
    {
        string text = "?d ab12-42 which\n\n" + string.Concat(Enumerable.Range(1, DecisionOptions.MaxOptions).Select(i => $"- o{i}\n"));
        QuestionView shown = await Shown(text);

        ActionResult result = await data.Actions!.AddQuestionOption(shown.Note!, shown.Prefix, shown.Number, "more", "", "", "");

        Assert.Equal((ActionKind.Refused, DesktopActions.TooManyOptionsText), (result.Kind, result.Text));
        Assert.Equal(text, Written());
    }

    // AC-13: the note was changed, or deleted, after the page read it: neither action writes, and both say so.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NoteChangedOrDeletedSince_NothingWritten(bool deleted)
    {
        QuestionView shown = await Shown(Plan);
        string theirs = Plan + "theirs\r\n";
        if (deleted)
        {
            File.Delete(PlanPath);
        }
        else
        {
            File.WriteAllText(PlanPath, theirs);
        }

        ActionResult decided = await data.Actions!.DecideQuestion(shown.Note!, shown.Prefix, shown.Number, 0, "");
        ActionResult added = await data.Actions.AddQuestionOption(shown.Note!, shown.Prefix, shown.Number, "x", "", "", "");

        Assert.All([decided, added], r => Assert.Equal(
            (ActionKind.Refused, ActionReason.Changed, "Plan changed since this page read it. Nothing was written."),
            (r.Kind, r.Reason, r.Text)));
        Assert.Equal(!deleted, File.Exists(PlanPath));
        if (!deleted)
        {
            Assert.Equal(theirs, Written());
        }

        Assert.False(DecisionNumberFile.Read(data.Root)!.Decided.ContainsKey("ab12"));
    }

    // AC-16: when the old version can't be kept nothing is written, and the text is a fixed one.
    [Fact]
    public async Task WriteFails_FixedText_NothingWritten()
    {
        QuestionView shown = await Shown(Plan);
        data.WriteFile(".history", "in the way");

        ActionResult decided = await data.Actions!.DecideQuestion(shown.Note!, shown.Prefix, shown.Number, 0, "");
        ActionResult added = await data.Actions.AddQuestionOption(shown.Note!, shown.Prefix, shown.Number, "x", "", "", "");

        Assert.All([decided, added], r => Assert.Equal(
            (ActionKind.Failed, DesktopActions.KeepFailedText("Plan")), (r.Kind, r.Text)));
        Assert.Equal(Plan, Written());
        Assert.False(DecisionNumberFile.Read(data.Root)!.Decided.ContainsKey("ab12"));
    }

    // AC-19: the characters the page shows as U+FFFD or as a space are written as they stand in the note.
    [Fact]
    public async Task Decide_HiddenCharacters_StayRawInTheNote()
    {
        const string Hidden = "a\u00ADb\u061Cc\u2061d\U000E0041e\u2028f\u2029g\u0085h";
        QuestionView shown = await Shown($"?d ab12-42 q {Hidden}\n\n- o {Hidden}\n  - + p {Hidden}\n");

        ActionResult result = await data.Actions!.DecideQuestion(shown.Note!, shown.Prefix, shown.Number, 0, "");

        Assert.Equal(ActionKind.Done, result.Kind);
        Assert.Equal($"!d ab12-42 q {Hidden}: o {Hidden}\n\n- o {Hidden}\n  - + p {Hidden}\n", Written());
    }

    // AC-9: the log's row shows the question and the answer in one line, under the decisions.
    [Fact]
    public async Task Decide_LogRow_QuestionAndAnswer()
    {
        QuestionView shown = await Shown(Plan);
        await data.Actions!.DecideQuestion(shown.Note!, shown.Prefix, shown.Number, 1, "");
        await data.RefreshAsync();

        Assert.Contains(("42", "42", "Which database, for *now*? Postgres", false), await data.State!.DecisionPicks("42"));
    }

    private string PlanPath => Path.Combine(data.Root, "Plan.md");

    private string Written() => Encoding.UTF8.GetString(File.ReadAllBytes(PlanPath));

    // The kept versions of Plan, oldest first.
    private List<string> Versions()
    {
        Assert.True(new NoteStore(data.Root).TryFind("Plan", out NoteInfo? note));
        return data.State!.HistoryStore.Versions(note!)
            .Select(v => data.State.HistoryStore.TryRead(note!, v.Id, out byte[]? bytes) ? Encoding.UTF8.GetString(bytes!) : "")
            .ToList();
    }

    // Writes Plan and reads question 42 as the page does.
    private async Task<QuestionView> Shown(string text)
    {
        data.WriteNote("Plan", text);
        await data.RefreshAsync();
        QuestionView shown = await data.State!.OpenQuestion(new DecisionRef(null, 42));
        Assert.Equal(QuestionViewKind.Open, shown.Kind);
        return shown;
    }
}
