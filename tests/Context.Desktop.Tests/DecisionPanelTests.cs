using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Verdict.DecisionUi;

namespace Context.Tests;

// 1125 AC-1, AC-3, AC-4, AC-7, AC-10, AC-12, AC-13, AC-14, AC-19: the page of one open question, which hosts the
// package's DecisionScreen: what it shows, deciding, adding an option, a question that changed or is gone, and texts
// with hidden characters.
public sealed class DecisionPanelTests : IDisposable
{
    // The question is read, and every write runs, on Task.Run; every wait passes this bounded timeout.
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private const string Database = "?d ab12-42 Which database?\n\n- Postgres\n  - + we know it\n  - - needs a server\n- SQLite\n";

    private readonly DesktopFixture data = new();
    private readonly List<string> written = [];
    private readonly List<string> decided = [];
    private readonly List<(string Name, string Decision)> jumps = [];
    private int closed;

    public DecisionPanelTests() => data.WriteDecisionFolder();

    public void Dispose() => data.Dispose();

    // AC-1, AC-6, AC-7: the package's screen with a card per option, its pros and cons, a reason and the button; Show in
    // note and Close call back.
    [Fact]
    public async Task Open_ShowsScreenWithCards()
    {
        IRenderedComponent<DecisionPanel> cut = await Shown(Database);

        Assert.Single(cut.FindComponents<DecisionScreen>());
        Assert.Equal("Question 42", cut.Find("h2.cut").TextContent);
        Assert.Equal("Which database?", cut.Find("h1.question").TextContent);
        Assert.Equal(["Postgres", "SQLite"], Names(cut));
        Assert.Equal(["we know it"], cut.FindAll(".pro-con-item.pro .text").Select(e => e.TextContent));
        Assert.Equal(["needs a server"], cut.FindAll(".pro-con-item.con .text").Select(e => e.TextContent));
        Assert.Equal(["0", "1"], cut.FindAll("input.option-radio").Select(e => e.GetAttribute("value")));
        Assert.Empty(cut.FindAll(".option-card.selected"));
        Assert.Equal("Because (optional)", cut.Find("input.verdict-reason").GetAttribute("aria-label"));
        Assert.Equal("Decide", cut.Find("button.give-verdict").TextContent);
        Assert.Empty(cut.FindAll(".options-more"));

        await StaleClick.ClickAsync(cut, "button.show-in-note");
        await StaleClick.ClickAsync(cut, "button.close");

        Assert.Equal([("Plan", "ab12-42")], jumps);
        Assert.Equal(1, closed);
    }

    // AC-1, AC-2: the chosen option and the typed reason are written and the note's name is given back.
    [Fact]
    public async Task Decide_WritesChoiceAndReason()
    {
        IRenderedComponent<DecisionPanel> cut = await Shown(Database);
        await Choose(cut, 1);
        Assert.Equal("SQLite", cut.Find(".verdict-choice").TextContent);
        await StaleClick.ChangeAsync(cut, "input.verdict-reason", Typed("it is small"));

        await StaleClick.ClickAsync(cut, "button.give-verdict");

        cut.WaitForAssertion(() => Assert.Equal(["Plan"], decided), Wait);
        Assert.Equal(
            Database.Replace("?d ab12-42 Which database?", "!d ab12-42 Which database? SQLite, because it is small", StringComparison.Ordinal),
            Written());
    }

    // AC-10: Decide without a choice writes nothing and says so; choosing takes the message away.
    [Fact]
    public async Task Decide_NothingChosen_Message()
    {
        IRenderedComponent<DecisionPanel> cut = await Shown(Database);

        await StaleClick.ClickAsync(cut, "button.give-verdict");

        cut.WaitForAssertion(() => Assert.Equal(
            DesktopActions.ChooseOptionText, cut.Find(".verdict-error[role=alert]").TextContent), Wait);
        Assert.Equal(Database, Written());
        Assert.Empty(decided);
        await Choose(cut, 0);
        Assert.Empty(cut.FindAll(".verdict-error"));
    }

    // 1144 AC-12: the note's unsaved text is saved first: the question is decided in the saved text, but not when the save
    // changed the question or its options, since the choice was made in the old ones.
    [Theory]
    [InlineData("Which database?", true)]
    [InlineData("Which server?", false)]
    public async Task Decide_SavesFirst_ThenWritesSameQuestionOnly(string saved, bool writes)
    {
        string typed = Database.Replace("Which database?", saved, StringComparison.Ordinal) + "\nTyped\n";
        IRenderedComponent<DecisionPanel> cut = await Shown(Database);
        cut.Render(p => p.Add(c => c.Guard, (string name) =>
        {
            data.WriteNote(name, typed);
            return Task.FromResult<string?>(null);
        }));
        await Choose(cut, 1);

        await StaleClick.ClickAsync(cut, "button.give-verdict");

        if (writes)
        {
            cut.WaitForAssertion(() => Assert.Equal(["Plan"], decided), Wait);
            Assert.Equal(
                typed.Replace("?d ab12-42 Which database?", "!d ab12-42 Which database? SQLite", StringComparison.Ordinal), Written());
            return;
        }

        cut.WaitForAssertion(() => Assert.Equal(saved, cut.Find("h1.question").TextContent), Wait);
        Assert.Single(cut.FindAll(".verdict-error[role=alert]"));
        Assert.Empty(decided);
        Assert.Equal(typed, Written());
    }

    // AC-4: No longer needed closes the question with that outcome and the reason, whatever is chosen.
    [Fact]
    public async Task NoLongerNeeded_ClosesWithReason()
    {
        IRenderedComponent<DecisionPanel> cut = await Shown(Database);
        await Choose(cut, 0);
        await StaleClick.ChangeAsync(cut, "input.verdict-reason", Typed("we buy it"));

        await StaleClick.ClickAsync(cut, "button.no-longer-needed");

        cut.WaitForAssertion(() => Assert.Equal(["Plan"], decided), Wait);
        Assert.StartsWith("!d ab12-42 Which database? No longer needed, because we buy it\n", Written(), StringComparison.Ordinal);
    }

    // AC-3, AC-11: on a question without options an added one shows at once, can be chosen and is the answer.
    [Fact]
    public async Task AddOption_NoOptionsYet_ShownAndChosen()
    {
        IRenderedComponent<DecisionPanel> cut = await Shown("?d ab12-42 Which database?\n", 0);
        await TypeOption(cut, "SQLite", "small\nfast", "one writer", "try it");

        await StaleClick.ClickAsync(cut, "button.send-suggestion");

        cut.WaitForAssertion(() => Assert.Equal(["SQLite"], Names(cut)), Wait);
        cut.WaitForAssertion(() => Assert.Equal(["Plan"], written), Wait);
        Assert.Empty(cut.FindAll(".suggest-form"));
        Assert.Empty(cut.FindAll(".question-changed"));
        Assert.Equal("?d ab12-42 Which database?\n- SQLite\n  - + small\n  - + fast\n  - - one writer\n  - Reason: try it\n", Written());

        await Choose(cut, 0);
        await StaleClick.ClickAsync(cut, "button.give-verdict");

        cut.WaitForAssertion(() => Assert.Equal(["Plan"], decided), Wait);
        Assert.StartsWith("!d ab12-42 Which database? SQLite\n", Written(), StringComparison.Ordinal);
    }

    // AC-3, AC-14: adding an option keeps the choice and the typed reason: only the new card came after them.
    [Fact]
    public async Task AddOption_KeepsChoiceAndReason()
    {
        IRenderedComponent<DecisionPanel> cut = await Shown(Database);
        await Choose(cut, 0);
        await StaleClick.ChangeAsync(cut, "input.verdict-reason", Typed("known"));
        await TypeOption(cut, "DuckDB", "", "", "");

        await StaleClick.ClickAsync(cut, "button.send-suggestion");

        cut.WaitForAssertion(() => Assert.Equal(["Postgres", "SQLite", "DuckDB"], Names(cut)), Wait);
        Assert.Equal("Postgres", cut.Find(".verdict-choice").TextContent);
        Assert.Equal("known", cut.Find("input.verdict-reason").GetAttribute("value"));
    }

    // AC-12: a refused option shows its message on the form, which keeps what was typed.
    [Fact]
    public async Task AddOption_Refused_MessageAndTextKept()
    {
        IRenderedComponent<DecisionPanel> cut = await Shown(Database);
        await TypeOption(cut, "!d sneaky", "good", "", "why");

        await StaleClick.ClickAsync(cut, "button.send-suggestion");

        cut.WaitForAssertion(() => Assert.Equal(
            DesktopActions.DecisionMisreadText, cut.Find(".suggest-error[role=alert]").TextContent), Wait);
        Assert.Equal("!d sneaky", cut.Find("input.suggest-text").GetAttribute("value"));
        Assert.Equal("good", cut.Find("textarea.suggest-pros").GetAttribute("value"));
        Assert.Equal("why", cut.Find("input.suggest-reason").GetAttribute("value"));
        Assert.Equal(Database, Written());
        Assert.Empty(written);
    }

    // AC-13: the note changed on disk since the page read it: nothing is written, the message says so, the question shows
    // as it is now with the choice cleared, and the typed reason stays.
    [Fact]
    public async Task Decide_NoteChangedOnDisk_ShowsItAsNow()
    {
        IRenderedComponent<DecisionPanel> cut = await Shown(Database);
        await Choose(cut, 1);
        await StaleClick.ChangeAsync(cut, "input.verdict-reason", Typed("it is small"));
        string theirs = Database.Replace("- SQLite", "- DuckDB", StringComparison.Ordinal);
        data.WriteNote("Plan", theirs);

        await StaleClick.ClickAsync(cut, "button.give-verdict");

        cut.WaitForAssertion(() => Assert.Equal(["Postgres", "DuckDB"], Names(cut)), Wait);
        cut.WaitForAssertion(() => Assert.Equal(
            DesktopActions.QuestionChangedText("Plan"), cut.Find(".verdict-error[role=alert]").TextContent), Wait);
        Assert.Empty(cut.FindAll(".option-card.selected"));
        Assert.Single(cut.FindAll("p.question-changed"));
        Assert.Equal("it is small", cut.Find("input.verdict-reason").GetAttribute("value"));
        Assert.Equal(theirs, Written());
        Assert.Empty(decided);
    }

    // AC-13: the note is gone: adding an option writes nothing, and the page says that the question is no longer open and
    // keeps what was typed.
    [Fact]
    public async Task AddOption_NoteDeleted_NoLongerOpen_TypedTextStays()
    {
        IRenderedComponent<DecisionPanel> cut = await Shown(Database);
        await StaleClick.ChangeAsync(cut, "input.verdict-reason", Typed("it is small"));
        await TypeOption(cut, "DuckDB", "fast\nnew", "", "");
        File.Delete(PlanPath);

        await StaleClick.ClickAsync(cut, "button.send-suggestion");

        cut.WaitForAssertion(() => Assert.Equal("This question is no longer open.", cut.Find("p.question-gone").TextContent), Wait);
        Assert.Equal(DesktopActions.QuestionChangedText("Plan"), cut.Find("p.red[role=alert]").TextContent);
        Assert.Equal(["it is small", "DuckDB", "fast\nnew"], cut.FindAll(".question-typed dd").Select(e => e.TextContent));
        Assert.False(File.Exists(PlanPath));
        Assert.Empty(cut.FindAll("button.show-in-note"));
    }

    // AC-14: a refresh that leaves the question and its options alone keeps the choice and everything typed.
    [Fact]
    public async Task Refresh_Unchanged_KeepsChoiceAndText()
    {
        IRenderedComponent<DecisionPanel> cut = await Shown(Database);
        await Choose(cut, 1);
        await StaleClick.ChangeAsync(cut, "input.verdict-reason", Typed("it is small"));
        await TypeOption(cut, "DuckDB", "", "", "");
        data.WriteNote("Plan", "# Plan\n\n" + Database);

        await cut.InvokeAsync(() => data.State!.Refresh());
        await data.State!.ReloadsSettled().WaitAsync(Wait);

        Assert.Equal("SQLite", cut.Find(".verdict-choice").TextContent);
        Assert.Equal("it is small", cut.Find("input.verdict-reason").GetAttribute("value"));
        Assert.Equal("DuckDB", cut.Find("input.suggest-text").GetAttribute("value"));
        Assert.Empty(cut.FindAll("p.question-changed"));

        // The page holds the note as it is now, so deciding writes.
        await StaleClick.ClickAsync(cut, "button.give-verdict");
        cut.WaitForAssertion(() => Assert.Equal(["Plan"], decided), Wait);
        Assert.StartsWith("# Plan\n\n!d ab12-42 Which database? SQLite, because it is small\n", Written(), StringComparison.Ordinal);
    }

    // AC-14: a refresh with other options shows them, clears the choice, says so and keeps the typed text; one with the
    // question decided says that it is no longer open.
    [Fact]
    public async Task Refresh_Changed_ClearsChoice_ThenDecided()
    {
        IRenderedComponent<DecisionPanel> cut = await Shown(Database);
        await Choose(cut, 1);
        await StaleClick.ChangeAsync(cut, "input.verdict-reason", Typed("it is small"));
        data.WriteNote("Plan", Database.Replace("we know it", "we know it well", StringComparison.Ordinal));

        await cut.InvokeAsync(() => data.State!.Refresh());

        cut.WaitForAssertion(() => Assert.Equal(
            "The question changed. This is how it is now; choose again.", cut.Find("p.question-changed").TextContent), Wait);
        Assert.Equal(["we know it well"], cut.FindAll(".pro-con-item.pro .text").Select(e => e.TextContent));
        Assert.Empty(cut.FindAll(".option-card.selected"));
        Assert.Equal("it is small", cut.Find("input.verdict-reason").GetAttribute("value"));
        await Choose(cut, 0);
        Assert.Empty(cut.FindAll("p.question-changed"));

        data.WriteNote("Plan", Database.Replace("?d", "!d", StringComparison.Ordinal));
        await cut.InvokeAsync(() => data.State!.Refresh());

        cut.WaitForAssertion(() => Assert.Equal("This question is no longer open.", cut.Find("p.question-gone").TextContent), Wait);
        Assert.Empty(cut.FindComponents<DecisionScreen>());
        Assert.Equal(["it is small"], cut.FindAll(".question-typed dd").Select(e => e.TextContent));
    }

    // AC-16: a write that fails shows the fixed text and leaves the page as it was.
    [Fact]
    public async Task Decide_WriteFails_FixedText()
    {
        IRenderedComponent<DecisionPanel> cut = await Shown(Database);
        await Choose(cut, 0);
        data.WriteFile(".history", "in the way");

        await StaleClick.ClickAsync(cut, "button.give-verdict");

        cut.WaitForAssertion(() => Assert.Equal(
            DesktopActions.KeepFailedText("Plan"), cut.Find(".verdict-error[role=alert]").TextContent), Wait);
        Assert.Equal(Database, Written());
        Assert.Equal("Postgres", cut.Find(".verdict-choice").TextContent);
    }

    // A question with more options than are read says so.
    [Fact]
    public async Task MoreOptionsThanShown_SaysSo()
    {
        IRenderedComponent<DecisionPanel> cut = await Shown(
            "?d ab12-42 which\n\n" + string.Concat(Enumerable.Range(1, DecisionOptions.MaxOptions + 1).Select(i => $"- o{i}\n")),
            DecisionOptions.MaxOptions);

        Assert.Equal("More in the note.", cut.Find("p.options-more").TextContent);
    }

    // AC-19: each control or invisible character shows as U+FFFD, in text, title and aria-label alike.
    [Theory]
    [InlineData("\u00AD")]
    [InlineData("\u061C")]
    [InlineData("\u2061")]
    [InlineData("\U000E0041")]
    public async Task HiddenCharacters_ShowAsPlaceholder(string hidden)
    {
        IRenderedComponent<DecisionPanel> cut = await Shown(
            $"?d ab12-42 qu{hidden}estion\n\n- opt{hidden}ion\n  - + pr{hidden}o\n  - - co{hidden}n\n", 1);
        await Choose(cut, 0);

        Assert.DoesNotContain(hidden, cut.Find(".decision-screen").OuterHtml, StringComparison.Ordinal);
        Assert.Matches("^qu\uFFFD+estion$", cut.Find("h1.question").TextContent);
        Assert.Matches("^qu\uFFFD+estion$", cut.Find("h1.question").GetAttribute("title"));
        Assert.Matches("^opt\uFFFD+ion$", cut.Find("h2.option-name").TextContent);
        Assert.Matches("^opt\uFFFD+ion$", cut.Find("h2.option-name").GetAttribute("title"));
        Assert.Matches("^Choose opt\uFFFD+ion$", cut.Find("input.option-radio").GetAttribute("aria-label"));
        Assert.Matches("^opt\uFFFD+ion$", cut.Find(".verdict-choice").TextContent);
        Assert.Matches("^pr\uFFFD+o$", cut.Find(".pro-con-item.pro .text").TextContent);
        Assert.Matches("^co\uFFFD+n$", cut.Find(".pro-con-item.con .text").TextContent);
        Assert.Equal("0", cut.Find(".option-card").GetAttribute("data-id"));
    }

    // AC-19: what the parsers take as whitespace shows as a space, as elsewhere in Context.
    [Theory]
    [InlineData("\u2028")]
    [InlineData("\u2029")]
    [InlineData("\u0085")]
    public async Task ParserWhitespace_ShowsAsSpace(string hidden)
    {
        IRenderedComponent<DecisionPanel> cut = await Shown(
            $"?d ab12-42 the{hidden}question\n\n- the{hidden}option\n  - + the{hidden}pro\n  - - the{hidden}con\n", 1);

        string markup = cut.Find(".decision-screen").OuterHtml;
        Assert.DoesNotContain(hidden, markup, StringComparison.Ordinal);
        Assert.DoesNotContain("\uFFFD", markup, StringComparison.Ordinal);
        Assert.Equal("the question", cut.Find("h1.question").TextContent);
        Assert.Equal("the option", cut.Find("h2.option-name").TextContent);
        Assert.Equal("Choose the option", cut.Find("input.option-radio").GetAttribute("aria-label"));
        Assert.Equal("the pro", cut.Find(".pro-con-item.pro .text").TextContent);
        Assert.Equal("the con", cut.Find(".pro-con-item.con .text").TextContent);
    }

    // 1136 AC-1, AC-6, AC-10: Send to Verdict writes the file, then the page shows it waits and can't be decided here.
    [Fact]
    public async Task Send_ShowsWaiting_BlocksDeciding()
    {
        VerdictFiles.Make(data.VerdictFolder!);
        IRenderedComponent<DecisionPanel> cut = await Shown(Database);
        await Choose(cut, 1);
        Assert.Empty(cut.FindAll(".verdict-blocker-note, .verdict-options"));
        Assert.Empty(cut.Find(".verdict-status[role=status]").TextContent);

        await StaleClick.ClickAsync(cut, "button.verdict-send");

        cut.WaitForAssertion(() => Assert.Equal("Sent, waiting for Verdict", cut.Find(".verdict-status").TextContent), Wait);
        Assert.Equal(["context-ab12-42.json"], VerdictFiles.Intake(data.VerdictFolder!));
        Assert.Equal(Database, Written());
        AssertBlocked(cut, "Verdict has this question. Open Verdict to see it there.");
        Assert.Equal("SQLite", cut.Find(".verdict-choice").TextContent);
    }

    // 1136 AC-6, AC-9: a refused send says why next to the button.
    [Fact]
    public async Task Send_Refused_ShowsWhy()
    {
        IRenderedComponent<DecisionPanel> cut = await Shown(Database);

        await StaleClick.ClickAsync(cut, "button.verdict-send");

        cut.WaitForAssertion(() => Assert.Equal(
            "Open Verdict once, then send again.", cut.Find(".verdict-refusal[role=alert]").TextContent), Wait);
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("button.verdict-send:not([disabled])")), Wait);
        Assert.False(Directory.Exists(data.VerdictFolder));
    }

    // 1136 AC-3, AC-4, AC-6, AC-10, AC-12: a draft and an open request block deciding with what to do in Verdict; the
    // note's title in the file is never shown.
    [Theory]
    [InlineData("draft", "Draft in Verdict, not sent to anyone yet",
        "Verdict has this question as a draft. Discard the draft in Verdict to decide it here.")]
    [InlineData("open", "Open in Verdict: 1 of 3 verdicts, due 2026-11-05",
        "This question is open in Verdict. Withdraw it in Verdict first to decide it here.")]
    public async Task InVerdict_Blocked(string state, string text, string note)
    {
        VerdictFiles.Make(data.VerdictFolder!);
        VerdictFiles.WriteStatus(data.VerdictFolder!, "r1", state, note: "<b>odd</b>");

        IRenderedComponent<DecisionPanel> cut = await Shown(Database);

        Assert.Equal(text, cut.Find(".verdict-status[role=status]").TextContent);
        Assert.Empty(cut.FindAll("button.verdict-send"));
        AssertBlocked(cut, note);
        Assert.DoesNotContain("odd", cut.Markup, StringComparison.Ordinal);
    }

    // 1136 AC-10: while Verdict has the question an option can still be added, and the page stays blocked.
    [Fact]
    public async Task InVerdict_AddOptionWorks()
    {
        VerdictFiles.Make(data.VerdictFolder!);
        VerdictFiles.WriteStatus(data.VerdictFolder!, "r1", "open");
        IRenderedComponent<DecisionPanel> cut = await Shown(Database);
        await TypeOption(cut, "DuckDB", "", "", "");

        await StaleClick.ClickAsync(cut, "button.send-suggestion");

        cut.WaitForAssertion(() => Assert.Equal(["Postgres", "SQLite", "DuckDB"], Names(cut)), Wait);
        Assert.Equal(Database + "- DuckDB\n", Written());
        AssertBlocked(cut, "This question is open in Verdict. Withdraw it in Verdict first to decide it here.");
    }

    // 1136 AC-3, AC-5: after an ending the page says it, the note still has ?d, and the question can be decided here.
    [Theory]
    [InlineData("undecided", "Undecided in Verdict: the deadline passed without a decision")]
    [InlineData("withdrawn", "Withdrawn in Verdict")]
    [InlineData("discarded", "Discarded in Verdict: the draft was never sent")]
    public async Task Ended_CanBeDecidedHere(string state, string text)
    {
        IRenderedComponent<DecisionPanel> cut = await Ended(state, text);
        await Choose(cut, 1);

        await StaleClick.ClickAsync(cut, "button.give-verdict");

        cut.WaitForAssertion(() => Assert.Equal(["Plan"], decided), Wait);
        Assert.StartsWith("!d ab12-42 Which database? SQLite\n", Written(), StringComparison.Ordinal);
    }

    // 1136 AC-5: or sent again, and then waits.
    [Theory]
    [InlineData("undecided", "Undecided in Verdict: the deadline passed without a decision")]
    [InlineData("withdrawn", "Withdrawn in Verdict")]
    [InlineData("discarded", "Discarded in Verdict: the draft was never sent")]
    public async Task Ended_CanBeSentAgain(string state, string text)
    {
        IRenderedComponent<DecisionPanel> cut = await Ended(state, text);

        await StaleClick.ClickAsync(cut, "button.verdict-send");

        cut.WaitForAssertion(() => Assert.Equal("Sent, waiting for Verdict", cut.Find(".verdict-status").TextContent), Wait);
        Assert.Equal(["context-ab12-42.json"], VerdictFiles.Intake(data.VerdictFolder!));
    }

    // 1136 AC-3, AC-6: decided there (also when replaced later) can't be sent again, but can be decided by hand.
    [Theory]
    [InlineData("decided")]
    [InlineData("superseded")]
    public async Task DecidedInVerdict_NoButton_NotBlocked(string state)
    {
        IRenderedComponent<DecisionPanel> cut = await Ended(state, "Decided in Verdict");

        Assert.Empty(cut.FindAll("button.verdict-send, .verdict-blocker-note"));
        Assert.Single(cut.FindAll("button.give-verdict:not([disabled])"));
        Assert.Single(cut.FindAll("button.no-longer-needed:not([disabled])"));
    }

    // 1136 AC-11: taken without a status: after ten minutes the page says so and allows both again.
    [Fact]
    public async Task NoStatusForLong_SaysSo()
    {
        VerdictFiles.Make(data.VerdictFolder!);
        new VerdictSent(data.Root).Save([new VerdictSentQuestion("ab12-42", data.UtcNow.AddMinutes(-10), [])]);

        IRenderedComponent<DecisionPanel> cut = await Shown(Database);

        Assert.Equal("No status from Verdict. Check its drafts before sending again.", cut.Find(".verdict-status").TextContent);
        Assert.Single(cut.FindAll("button.verdict-send"));
        Assert.Single(cut.FindAll("button.give-verdict:not([disabled])"));
    }

    // 1136 AC-14: Verdict's folders appear after the page opened, then a status file changes twice: the status follows
    // without a click, and the choice and what was typed stay.
    [Fact]
    public async Task StatusChanges_ShownWithoutClick_KeepsTyped()
    {
        IRenderedComponent<DecisionPanel> cut = await Shown(Database);
        FakeFolderWatches watches = new();
        using VerdictWatcher watcher = new(data.VerdictFolder!, data.State!) { Watches = watches.Create };
        watcher.Start();
        Assert.Empty(watches.Made);
        await Choose(cut, 1);
        await StaleClick.ChangeAsync(cut, "input.verdict-reason", Typed("it is small"));

        VerdictFiles.Make(data.VerdictFolder!);
        VerdictFiles.WriteStatus(data.VerdictFolder!, "r1", "draft");
        watcher.Look();

        cut.WaitForAssertion(() => Assert.StartsWith("Draft in Verdict", cut.Find(".verdict-status").TextContent, StringComparison.Ordinal), Wait);
        FakeFolderWatch statuses = Assert.Single(watches.Made, w => Path.GetFileName(w.Spec.Path) == "context-status");
        VerdictFiles.WriteStatus(data.VerdictFolder!, "r1", "withdrawn");
        statuses.RaiseRenamed("r1.json", "r1.tmp");

        cut.WaitForAssertion(() => Assert.Equal("Withdrawn in Verdict", cut.Find(".verdict-status").TextContent), Wait);
        Assert.Equal("SQLite", cut.Find(".verdict-choice").TextContent);
        Assert.Equal("it is small", cut.Find("input.verdict-reason").GetAttribute("value"));
        Assert.Empty(cut.FindAll(".question-changed"));
    }

    private async Task<IRenderedComponent<DecisionPanel>> Ended(string state, string text)
    {
        VerdictFiles.Make(data.VerdictFolder!);
        VerdictFiles.WriteStatus(data.VerdictFolder!, "r1", state);
        IRenderedComponent<DecisionPanel> cut = await Shown(Database);
        Assert.Equal(text, cut.Find(".verdict-status").TextContent);
        Assert.Equal(Database, Written());
        return cut;
    }

    // The choice, Decide and No longer needed are off, and the page says what to do in Verdict.
    private static void AssertBlocked(IRenderedComponent<DecisionPanel> cut, string note)
    {
        Assert.All(cut.FindAll("input.option-radio"), r => Assert.True(r.HasAttribute("disabled")));
        Assert.True(cut.Find("button.give-verdict").HasAttribute("disabled"));
        Assert.True(cut.Find("button.no-longer-needed").HasAttribute("disabled"));
        Assert.Equal(note, cut.Find(".verdict-blocker-note").TextContent.Trim());
        Assert.Equal("Verdict doesn't get options added now.", cut.Find(".verdict-options").TextContent);
        Assert.Single(cut.FindAll("button.suggest-add-option"));
    }

    private string PlanPath => Path.Combine(data.Root, "Plan.md");

    private string Written() => File.ReadAllText(PlanPath);

    private static ChangeEventArgs Typed(string text) => new() { Value = text };

    private static IEnumerable<string> Names(IRenderedComponent<DecisionPanel> cut) =>
        cut.FindAll("h2.option-name").Select(e => e.TextContent);

    private static async Task Choose(IRenderedComponent<DecisionPanel> cut, int option)
    {
        await StaleClick.ChangeAsync(cut, $"input.option-radio[value='{option}']", Typed("on"));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll($".option-card.selected[data-id='{option}']")), Wait);
    }

    // Opens the Add option form and fills it in.
    private static async Task TypeOption(IRenderedComponent<DecisionPanel> cut, string title, string pros, string cons, string reason)
    {
        await StaleClick.ClickAsync(cut, "button.suggest-add-option");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".suggest-form")), Wait);
        await StaleClick.ChangeAsync(cut, "input.suggest-text", Typed(title));
        await StaleClick.ChangeAsync(cut, "textarea.suggest-pros", Typed(pros));
        await StaleClick.ChangeAsync(cut, "textarea.suggest-cons", Typed(cons));
        await StaleClick.ChangeAsync(cut, "input.suggest-reason", Typed(reason));
    }

    // The page of question 42 in Plan, once its cards are rendered.
    private async Task<IRenderedComponent<DecisionPanel>> Shown(string text, int cards = 2)
    {
        data.WriteNote("Plan", text);
        await data.RefreshAsync();
        IRenderedComponent<DecisionPanel> cut = data.Bunit.Render<DecisionPanel>(p => p
            .Add(c => c.Question, "42")
            .Add(c => c.OnWritten, (string name) => written.Add(name))
            .Add(c => c.OnDecided, (string name) => decided.Add(name))
            .Add(c => c.OnShowInNote, ((string Name, string Decision) jump) => jumps.Add(jump))
            .Add(c => c.OnClose, () => { closed++; }));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("h1.question")), Wait);
        cut.WaitForAssertion(() => Assert.Equal(cards, cut.FindAll(".option-card").Count), Wait);
        Assert.DoesNotContain("Loading…", cut.Markup, StringComparison.Ordinal);
        return cut;
    }
}
