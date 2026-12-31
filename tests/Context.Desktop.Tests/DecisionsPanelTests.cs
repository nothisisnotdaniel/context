using System.Reflection;
using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components.Web;

namespace Context.Tests;

// 180 AC-8, AC-9, 343 AC-10, 349 AC-5, AC-9: the panel of /decisions [tag]: every !d decision, newest first, with its
// date, label, note, people and headline, Copy reference, the notes holding a copy, the full text on demand.
public sealed class DecisionsPanelTests : IDisposable
{
    private const string NotADatabase = "this is not a database, just some text that fills the header....";

    // The load runs DesktopState.Decisions on Task.Run; every wait passes this bounded timeout.
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private readonly DesktopFixture data = new();

    public DecisionsPanelTests() => data.WriteDecisionFolder();

    private IRenderedComponent<StatusBarView>? bar;

    // 455: feedback goes to the status bar, which Main renders; tests render the bar next to the panel.
    private IRenderedComponent<StatusBarView> Bar => bar ??= data.Bunit.Render<StatusBarView>();

    public void Dispose() => data.Dispose();

    // AC-8, 343 AC-10: heading, Close, per row a grey date, the number (or grey unnumbered), a note button with the
    // title (full name in title), grey people and the headline cut by CSS with it in title; nothing is written but
    // context.db.
    [Fact]
    public async Task Render_Rows_HeadingDateNumberNotePeopleText()
    {
        data.WriteNote("meetings", "# meetings\n");
        data.WriteFile(Path.Combine("meetings", "2026-11-10 Weekly sync.md"), "# x\n!d ab12-12 ship it with @[Anna] and @[Bo]\nsecond line\n");
        data.WriteNote("2026-11-12", "- !d paint the wall\n");
        await data.RefreshAsync();
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName);
        List<string> opened = [];
        int closed = 0;

        IRenderedComponent<DecisionsPanel> cut = data.Bunit.Render<DecisionsPanel>(p => p
            .Add(c => c.Tag, string.Empty)
            .Add(c => c.OnOpen, (string name) => opened.Add(name))
            .Add(c => c.OnClose, () => closed++));

        cut.WaitForAssertion(() => Assert.Equal(["2026-11-12", "meetings/2026-11-10 Weekly sync"], NoteNames(cut)), Wait);
        Assert.Equal("Decisions", cut.Find("h2").TextContent);
        Assert.Equal("Decisions", cut.Find("section.decisions-panel").GetAttribute("aria-label"));
        // Job 804 round 2: the view is a .page, so Close is the icon-only x of every page (.page .close is 32px wide).
        AngleSharp.Dom.IElement close = cut.Find("section.page.decisions-panel .panel-bar button.close");
        Assert.Equal("Close", close.GetAttribute("aria-label"));
        Assert.Equal("Close", close.GetAttribute("title"));
        Assert.Equal(string.Empty, close.TextContent.Trim());
        Assert.NotNull(close.QuerySelector("svg[aria-hidden=true]"));
        AngleSharp.Dom.IElement row = cut.FindAll(".decision-rows li")[1];
        AngleSharp.Dom.IElement date = row.QuerySelector(".date")!;
        Assert.Equal("2026-11-10", date.TextContent);
        Assert.True(date.ClassList.Contains("grey"));
        Assert.Equal("Decision 12", row.QuerySelector(".decision-number button")!.TextContent);
        AngleSharp.Dom.IElement unnumbered = cut.FindAll(".decision-rows li")[0].QuerySelector(".decision-number")!;
        Assert.Equal("unnumbered", unnumbered.TextContent);
        Assert.True(unnumbered.ClassList.Contains("grey"));
        Assert.Null(unnumbered.QuerySelector("button"));
        AngleSharp.Dom.IElement note = row.QuerySelector("button.note-button")!;
        Assert.Equal("2026-11-10 Weekly sync", note.TextContent);
        Assert.Equal("meetings/2026-11-10 Weekly sync", note.GetAttribute("title"));
        AngleSharp.Dom.IElement people = row.QuerySelector(".people")!;
        Assert.Equal("Anna, Bo", people.TextContent);
        Assert.True(people.ClassList.Contains("grey"));
        AngleSharp.Dom.IElement text = row.QuerySelector(".text")!;
        Assert.Equal("ship it with @[Anna] and @[Bo]", text.TextContent);
        Assert.Equal("ship it with @[Anna] and @[Bo]", text.GetAttribute("title"));
        Assert.True(text.ClassList.Contains("cut"));
        Assert.Null(cut.FindAll(".decision-rows li")[0].QuerySelector(".people"));
        Assert.Empty(cut.FindAll("p.decision-full"));
        Assert.All(cut.FindAll("button"), b => Assert.Equal("button", b.GetAttribute("type")));
        Assert.Empty(cut.FindAll("p[role=status]"));

        await StaleClick.FireAsync(cut, () => cut.FindAll(".decision-rows li")[1].QuerySelector("button.note-button")!, e => e.ClickAsync(new MouseEventArgs()));
        await StaleClick.ClickAsync(cut, "button.close");

        Assert.Equal(["meetings/2026-11-10 Weekly sync"], opened);
        Assert.Equal(1, closed);
        Assert.Equal(before, FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName));
    }

    // 343 AC-10: Show full text unfolds the whole paragraph (each line one clean line) below the row and folds it again.
    [Fact]
    public async Task Expand_ShowsAndHidesFullText()
    {
        data.WriteNote("2026-11-10 Plan", "!d ab12-3 one\ntwo\u0007 words\n");
        await data.RefreshAsync();
        IRenderedComponent<DecisionsPanel> cut = Render(string.Empty);
        cut.WaitForAssertion(() => Assert.Equal(["2026-11-10 Plan"], NoteNames(cut)), Wait);
        Assert.Equal("false", cut.Find("button.decision-expand").GetAttribute("aria-expanded"));
        Assert.Equal("Show full text", cut.Find("button.decision-expand").TextContent);

        await StaleClick.ClickAsync(cut, "button.decision-expand");

        Assert.Equal("true", cut.Find("button.decision-expand").GetAttribute("aria-expanded"));
        Assert.Equal("Hide full text", cut.Find("button.decision-expand").TextContent);
        Assert.Equal("one\ntwo\uFFFD words", cut.Find("p.decision-full").TextContent);

        await StaleClick.ClickAsync(cut, "button.decision-expand");

        Assert.Empty(cut.FindAll("p.decision-full"));
        Assert.Equal("false", cut.Find("button.decision-expand").GetAttribute("aria-expanded"));
    }

    // 343 AC-10: the number and the headline open the note at the decision; an unnumbered decision's headline opens
    // the note at the top.
    [Fact]
    public async Task Jump_NumberAndHeadline_OpenDecision_UnnumberedOpensNote()
    {
        data.WriteNote("2026-11-10 Plan", "!d AB12-3 go\n");
        data.WriteNote("2026-11-09 Old", "!d stay\n");
        await data.RefreshAsync();
        List<string> opened = [];
        List<(string Name, string Decision)> jumps = [];
        IRenderedComponent<DecisionsPanel> cut = data.Bunit.Render<DecisionsPanel>(p => p
            .Add(c => c.Tag, string.Empty)
            .Add(c => c.OnOpen, (string name) => opened.Add(name))
            .Add(c => c.OnOpenDecision, ((string Name, string Decision) d) => jumps.Add(d)));
        cut.WaitForAssertion(() => Assert.Equal(["2026-11-10 Plan", "2026-11-09 Old"], NoteNames(cut)), Wait);

        await StaleClick.FireAsync(cut, () => cut.FindAll(".decision-rows li")[0].QuerySelector(".decision-number button")!, e => e.ClickAsync(new MouseEventArgs()));
        await StaleClick.FireAsync(cut, () => cut.FindAll(".decision-rows li")[0].QuerySelector(".text button")!, e => e.ClickAsync(new MouseEventArgs()));
        await StaleClick.FireAsync(cut, () => cut.FindAll(".decision-rows li")[1].QuerySelector(".text button")!, e => e.ClickAsync(new MouseEventArgs()));

        Assert.Equal([("2026-11-10 Plan", "ab12-3"), ("2026-11-10 Plan", "ab12-3")], jumps);
        Assert.Equal(["2026-11-09 Old"], opened);
    }

    // 349 AC-9: own decisions show as Decision <n>, other prefixes as Decision <p>-<n>; Copy reference copies #!d<ref>
    // through copyText and shows the grey Copied line; nothing is written.
    [Fact]
    public async Task Labels_AndCopyReference()
    {
        data.WriteNote("2026-11-10 Plan", $"{DesktopFixture.DecisionFolderLine}\n!d ab12-1234 we ship\n");
        data.WriteNote("2026-11-09 Theirs", "!d zz99-4 they ship\n");
        await data.RefreshAsync();
        data.Bunit.JSInterop.Setup<string>("ContextEditor.copyToClipboard", _ => true).SetResult("Copied");
        IRenderedComponent<DecisionsPanel> cut = Render(string.Empty);
        cut.WaitForAssertion(() => Assert.Equal(["2026-11-10 Plan", "2026-11-09 Theirs"], NoteNames(cut)), Wait);
        Assert.Empty(cut.FindAll("p[role=status]"));
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root, TagIndex.FileName);

        Assert.Equal(
            ["Decision 1234", "Decision zz99-4"],
            cut.FindAll(".decision-number button").Select(b => b.TextContent));
        AngleSharp.Dom.IElement copy = cut.FindAll("button.decision-copy")[1];
        Assert.Equal("Copy", copy.TextContent);
        Assert.Equal("Copy reference to Decision zz99-4", copy.GetAttribute("aria-label"));

        await StaleClick.FireAsync(cut, () => cut.FindAll("button.decision-copy")[0], e => e.ClickAsync(new MouseEventArgs()));
        Bar.WaitForAssertion(() => Assert.Equal("Copied #!d1234.", data.StatusBar.Text), Wait);
        Assert.Equal("grey", data.StatusBar.Css);

        await StaleClick.FireAsync(cut, () => cut.FindAll("button.decision-copy")[1], e => e.ClickAsync(new MouseEventArgs()));
        Bar.WaitForAssertion(() => Assert.Equal("Copied #!dzz99-4.", data.StatusBar.Text), Wait);

        Assert.Equal(
            ["#!d1234", "#!dzz99-4"],
            data.JsCalls("ContextEditor.copyToClipboard").Select(i => (string)i.Arguments[0]!));
        Assert.Equal(before, FileSnapshot.Take(data.Root, TagIndex.FileName));
    }

    // 349 AC-9: a clipboard that refuses shows the red line.
    [Fact]
    public async Task CopyReference_Refused_RedLine()
    {
        data.WriteNote("2026-11-10 Plan", $"{DesktopFixture.DecisionFolderLine}\n!d ab12-7 go\n");
        await data.RefreshAsync();
        data.Bunit.JSInterop.Setup<string>("ContextEditor.copyToClipboard", _ => true).SetResult("Can't copy");
        IRenderedComponent<DecisionsPanel> cut = Render(string.Empty);
        cut.WaitForAssertion(() => Assert.Equal(["2026-11-10 Plan"], NoteNames(cut)), Wait);

        await StaleClick.ClickAsync(cut, "button.decision-copy");

        Bar.WaitForAssertion(() => Assert.Equal("Can't copy #!d7.", data.StatusBar.Text), Wait);
        Assert.Equal("red", data.StatusBar.Css);
    }

    // 349 AC-5: a copy (same token, same text) in other notes is one row for the owner, with Also in naming them.
    [Fact]
    public async Task Copies_OneRow_AlsoIn()
    {
        data.WriteNote("2026-11-10 Plan", $"{DesktopFixture.DecisionFolderLine}\n!d ab12-5 we ship\n");
        File.SetLastWriteTimeUtc(Path.Combine(data.Root, "2026-11-10 Plan.md"), new DateTime(2026, 11, 10, 9, 0, 0, DateTimeKind.Utc));
        data.WriteNote("Copy B", $"{DesktopFixture.DecisionFolderLine}\n!d ab12-5 we ship\n");
        data.WriteNote("Copy A", $"{DesktopFixture.DecisionFolderLine}\n- !d ab12-5 we ship\n");
        await data.RefreshAsync();

        IRenderedComponent<DecisionsPanel> cut = Render(string.Empty);

        cut.WaitForAssertion(() => Assert.Equal(["2026-11-10 Plan"], NoteNames(cut)), Wait);
        AngleSharp.Dom.IElement places = cut.Find(".decision-places");
        Assert.Equal("Also in: Copy A, Copy B", places.TextContent);
        Assert.True(places.ClassList.Contains("grey"));
    }

    // 1110 AC-3, AC-16: open questions stand above the decisions, each with its row, then its options with pros and cons
    // named in words; Copy works as a decision's. 1125 AC-6: its label and headline open its decision page, the note button
    // its note.
    [Fact]
    public async Task Questions_OnTop_WithOptions()
    {
        data.WriteNote(
            "2026-11-10 Plan",
            $"{DesktopFixture.DecisionFolderLine}\n?d ab12-42 Which database, @[Anna]?\n\n- Postgres\n  - + we know it\n  - - needs a server\n- SQLite\n\n"
            + "!d ab12-41 we ship\n");
        await data.RefreshAsync();
        data.Bunit.JSInterop.Setup<string>("ContextEditor.copyToClipboard", _ => true).SetResult("Copied");
        List<(string Name, string Decision)> jumps = [];
        List<string> questions = [];
        List<string> notes = [];

        IRenderedComponent<DecisionsPanel> cut = data.Bunit.Render<DecisionsPanel>(p => p
            .Add(c => c.Tag, string.Empty)
            .Add(c => c.OnOpen, (string name) => notes.Add(name))
            .Add(c => c.OnOpenDecision, ((string Name, string Decision) jump) => jumps.Add(jump))
            .Add(c => c.OnOpenQuestion, (string label) => questions.Add(label)));

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".question-rows > li")), Wait);
        Assert.Equal(["Open questions", "Decisions"], cut.FindAll("h3").Select(h => h.TextContent));
        AngleSharp.Dom.IElement row = cut.Find(".question-rows > li");
        Assert.Equal("2026-11-10", row.QuerySelector(".date")!.TextContent);
        Assert.Equal("Question 42", row.QuerySelector(".decision-number button")!.TextContent);
        Assert.Equal("Plan", row.QuerySelector("button.note-button")!.TextContent.Replace("2026-11-10 ", "", StringComparison.Ordinal));
        Assert.Equal("Anna", row.QuerySelector(".people")!.TextContent);
        Assert.Equal("Which database, @[Anna]?", row.QuerySelector(".text")!.TextContent);
        Assert.Equal(["Postgres", "SQLite"], cut.FindAll(".question-options .option-text").Select(o => o.TextContent));
        AngleSharp.Dom.IElement first = cut.Find(".question-options > li");
        Assert.Equal(["Pros", "Cons"], first.QuerySelectorAll(".points-name").Select(n => n.TextContent));
        Assert.Equal(["we know it"], first.QuerySelectorAll(".pros li").Select(n => n.TextContent));
        Assert.Equal(["needs a server"], first.QuerySelectorAll(".cons li").Select(n => n.TextContent));
        Assert.Empty(cut.FindAll(".question-options > li")[1].QuerySelectorAll(".option-points"));
        Assert.Empty(cut.FindAll(".options-more"));
        Assert.Equal("Decision 41", cut.Find(".decision-rows > li .decision-number").TextContent);
        Assert.Single(cut.FindAll(".decision-rows > li"));

        await StaleClick.ClickAsync(cut, ".question-rows .decision-number button");
        await StaleClick.ClickAsync(cut, ".question-rows .text button");

        Assert.Equal(["42", "42"], questions);
        Assert.Empty(jumps);
        await StaleClick.ClickAsync(cut, ".question-rows button.note-button");
        Assert.Equal(["2026-11-10 Plan"], notes);
        await StaleClick.ClickAsync(cut, ".decision-rows .decision-number button");
        Assert.Equal([("2026-11-10 Plan", "ab12-41")], jumps);
        Assert.Equal(2, questions.Count);
        _ = Bar;
        await StaleClick.ClickAsync(cut, ".question-rows .decision-copy");
        Bar.WaitForAssertion(() => Assert.Contains("Copied #!d42.", Bar.Markup, StringComparison.Ordinal), Wait);
    }

    // 1125 AC-6: an unnumbered question has no decision page; its headline opens its note.
    [Fact]
    public async Task Questions_Unnumbered_HeadlineOpensNote()
    {
        data.WriteNote("Plan", "?d which database?\n");
        await data.RefreshAsync();
        List<string> questions = [];
        List<string> notes = [];
        IRenderedComponent<DecisionsPanel> cut = data.Bunit.Render<DecisionsPanel>(p => p
            .Add(c => c.Tag, string.Empty)
            .Add(c => c.OnOpen, (string name) => notes.Add(name))
            .Add(c => c.OnOpenQuestion, (string label) => questions.Add(label)));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".question-rows > li")), Wait);

        await StaleClick.ClickAsync(cut, ".question-rows .text button");

        Assert.Equal(["Plan"], notes);
        Assert.Empty(questions);
    }

    // 1110 AC-14: more than fits shows the grey line instead of the rest.
    [Fact]
    public async Task Questions_TooManyOptions_MoreInTheNote()
    {
        data.WriteNote("Plan", "?d which\n\n" + string.Concat(Enumerable.Range(1, DecisionOptions.MaxOptions + 1).Select(i => $"- o{i}\n")));
        await data.RefreshAsync();

        IRenderedComponent<DecisionsPanel> cut = Render(string.Empty);

        cut.WaitForAssertion(() => Assert.Equal("More in the note.", cut.Find("p.options-more").TextContent), Wait);
        Assert.Equal(DecisionOptions.MaxOptions, cut.FindAll(".option-text").Count);
    }

    // 1110 AC-16: the tag filters both sections; an empty section has one grey line, the questions' without a role.
    [Fact]
    public async Task Questions_Tag_AndEmptyLines()
    {
        data.WriteNote("2026-11-10 Plan", "#work\n\n?d go\n");
        data.WriteNote("2026-11-11 Home", "#home\n\n!d paint\n\n");
        await data.RefreshAsync();

        IRenderedComponent<DecisionsPanel> work = Render("work");
        work.WaitForAssertion(() => Assert.Equal("go", work.Find(".question-rows .text").TextContent), Wait);
        Assert.Equal("No decisions in notes tagged #work.", work.Find("p.grey[role=status]").TextContent);
        Assert.Empty(work.FindAll("p.no-questions"));

        IRenderedComponent<DecisionsPanel> home = Render("home");
        home.WaitForAssertion(() => Assert.Equal("paint", home.Find(".decision-rows .text").TextContent), Wait);
        AngleSharp.Dom.IElement none = home.Find("p.grey.no-questions");
        Assert.Equal("No open questions in notes tagged #home.", none.TextContent);
        Assert.False(none.HasAttribute("role"));
        Assert.Empty(home.FindAll(".question-rows, p[role=status]"));

        IRenderedComponent<DecisionsPanel> nothing = Render("none");
        nothing.WaitForAssertion(() => Assert.Single(nothing.FindAll("p.no-questions")), Wait);
        Assert.Single(nothing.FindAll("p[role=status]"));
    }

    // 1110 AC-16: each section shows at most 100 rows with its own "more" line.
    [Fact]
    public async Task Questions_ManyRows_OwnMoreLine()
    {
        data.WriteNote("Many", string.Concat(Enumerable.Repeat("?d q\n\n", DecisionsPanel.MaxRows + 2)) + "!d one\n");
        await data.RefreshAsync();

        IRenderedComponent<DecisionsPanel> cut = Render(string.Empty);

        cut.WaitForAssertion(() => Assert.Equal(DecisionsPanel.MaxRows, cut.FindAll(".question-rows > li").Count), Wait);
        Assert.Equal("… 2 more", cut.Find(".open-questions p.more").TextContent);
        Assert.Empty(cut.FindAll(".decided p.more"));
        Assert.Single(cut.FindAll(".decision-rows > li"));
    }

    // 1110 AC-16: a copy of a question in another note is in Also in, no row; note text is text, never markup.
    [Fact]
    public async Task Questions_Copies_AndHostileText()
    {
        const string Text = "?d ab12-5 say <img src=x>\u0007\n\n- <b>o</b>\n  - + <i>p</i>\n  - - <script>c</script>\n";
        data.WriteNote("Plan", $"{DesktopFixture.DecisionFolderLine}\n{Text}");
        File.SetLastWriteTimeUtc(Path.Combine(data.Root, "Plan.md"), new DateTime(2026, 11, 1, 9, 0, 0, DateTimeKind.Utc));
        data.WriteNote("Copy", $"{DesktopFixture.DecisionFolderLine}\n{Text}");
        await data.RefreshAsync();

        IRenderedComponent<DecisionsPanel> cut = Render(string.Empty);

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".question-rows > li")), Wait);
        Assert.Equal("Also in: Copy", cut.Find(".question-rows .decision-places").TextContent);
        Assert.Equal("say <img src=x>\uFFFD", cut.Find(".question-rows .text").TextContent);
        Assert.Equal("<b>o</b>", cut.Find(".option-text").TextContent);
        Assert.Equal(["<i>p</i>", "<script>c</script>"], cut.FindAll(".option-points li").Select(p => p.TextContent));
        Assert.Empty(cut.FindAll("b, i, img, script"));
    }

    // 1110 AC-12: a decided number that another program turned into ?d stays under Decisions until a save repairs it.
    [Fact]
    public async Task Questions_DecidedReopenedOutside_StaysDecision()
    {
        string path = Path.Combine(data.Root, "Plan.md");
        data.WriteNote("Plan", $"{DesktopFixture.DecisionFolderLine}\n!d ab12-5 we ship\n");
        await data.RefreshAsync();
        IRenderedComponent<DecisionsPanel> cut = Render(string.Empty);
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".decision-rows > li")), Wait);

        data.WriteNote("Plan", $"{DesktopFixture.DecisionFolderLine}\n?d ab12-5 we ship later\n");
        File.SetLastWriteTimeUtc(path, new DateTime(2030, 1, 1, 12, 0, 0, DateTimeKind.Utc));
        await data.State!.Refresh();

        cut.WaitForAssertion(() => Assert.Equal("we ship later", cut.Find(".decision-rows .text").TextContent), Wait);
        Assert.Equal("Decision 5", cut.Find(".decision-rows .decision-number").TextContent);
        Assert.Single(cut.FindAll("p.no-questions"));
    }

    // AC-8: a tag filters and is in the heading.
    [Theory]
    [InlineData("work")]
    [InlineData("#work")]
    [InlineData("[work]")]
    public async Task Render_Tag_FiltersAndHeading(string tag)
    {
        data.WriteNote("2026-11-10 Plan", "#work\n\n!d go\n");
        data.WriteNote("2026-11-11 Home", "#home\n\n!d paint\n");
        await data.RefreshAsync();

        IRenderedComponent<DecisionsPanel> cut = Render(tag);

        cut.WaitForAssertion(() => Assert.Equal(["2026-11-10 Plan"], NoteNames(cut)), Wait);
        Assert.Equal("Decisions: #work", cut.Find("h2").TextContent);
    }

    // AC-8: at most 100 rows, then the grey "… n more" line.
    [Fact]
    public async Task Render_ManyDecisions_CappedWithMoreLine()
    {
        for (int i = 0; i < DecisionsPanel.MaxRows + 3; i++)
        {
            data.WriteNote($"2026-11-10 n{i:D3}", "!d x\n");
        }

        await data.RefreshAsync();

        IRenderedComponent<DecisionsPanel> cut = Render(string.Empty);

        cut.WaitForAssertion(() => Assert.Equal(100, NoteNames(cut).Length), Wait);
        Assert.Equal("2026-11-10 n099", NoteNames(cut)[^1]);
        Assert.Equal("… 3 more", cut.Find("p.more").TextContent);
        Assert.True(cut.Find("p.more").ClassList.Contains("grey"));
    }

    // AC-8: exactly 100 decisions has no more line.
    [Fact]
    public async Task Render_HundredDecisions_NoMoreLine()
    {
        for (int i = 0; i < DecisionsPanel.MaxRows; i++)
        {
            data.WriteNote($"2026-11-10 n{i:D3}", "!d x\n");
        }

        await data.RefreshAsync();

        IRenderedComponent<DecisionsPanel> cut = Render(string.Empty);

        cut.WaitForAssertion(() => Assert.Equal(100, NoteNames(cut).Length), Wait);
        Assert.Empty(cut.FindAll("p.more"));
    }

    // AC-8: no decision shows the grey line, with or without a tag.
    [Theory]
    [InlineData("", "No decisions yet.")]
    [InlineData("#[project alpha]", "No decisions in notes tagged #[project alpha].")]
    public async Task Render_None_GreyLine(string tag, string expected)
    {
        data.WriteNote("Plan", "nothing decided\n");
        await data.RefreshAsync();

        IRenderedComponent<DecisionsPanel> cut = Render(tag);

        cut.WaitForAssertion(() => Assert.Equal(expected, cut.Find("p[role=status]").TextContent), Wait);
        Assert.True(cut.Find("p[role=status]").ClassList.Contains("grey"));
        Assert.Empty(cut.FindAll("ul"));
    }

    // AC-8: a context.db that is not a database shows the red line and is left alone.
    [Fact]
    public async Task Render_BadIndex_RedLine()
    {
        data.WriteNote("Plan", "!d x\n");
        data.WriteFile(TagIndex.FileName, NotADatabase);
        await data.RefreshAsync();
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root);

        IRenderedComponent<DecisionsPanel> cut = Render(string.Empty);

        cut.WaitForAssertion(() => Assert.Equal("Can't read the decisions.", cut.Find("p[role=status]").TextContent), Wait);
        Assert.True(cut.Find("p[role=status]").ClassList.Contains("red"));
        Assert.Empty(cut.FindAll("ul"));
        Assert.Equal(before, FileSnapshot.Take(data.Root));
    }

    // AC-8: an invalid tag is the red usage line, and nothing is read or written.
    [Theory]
    [InlineData("#1x")]
    [InlineData("#")]
    public async Task Render_InvalidTag_RedLine_NothingRead(string tag)
    {
        data.WriteNote("Plan", "!d x\n");
        await data.RefreshAsync();
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root);

        IRenderedComponent<DecisionsPanel> cut = Render(tag);

        cut.WaitForAssertion(() => Assert.Equal("Type /decisions [tag].", cut.Find("p[role=status]").TextContent), Wait);
        Assert.True(cut.Find("p[role=status]").ClassList.Contains("red"));
        Assert.Equal(before, FileSnapshot.Take(data.Root));
    }

    // AC-9: after the state changed the panel shows the new decision without reopening.
    [Fact]
    public async Task StateChanged_ShowsNewDecision()
    {
        data.WriteNote("2026-11-10 Plan", "plain\n");
        await data.RefreshAsync();
        IRenderedComponent<DecisionsPanel> cut = Render(string.Empty);
        cut.WaitForAssertion(() => Assert.Equal("No decisions yet.", cut.Find("p[role=status]").TextContent), Wait);

        data.WriteNote("2026-11-10 Plan", "!d go\n");
        File.SetLastWriteTimeUtc(Path.Combine(data.Root, "2026-11-10 Plan.md"), new DateTime(2030, 1, 1, 12, 0, 0, DateTimeKind.Utc));
        await data.State!.Refresh();

        cut.WaitForAssertion(() => Assert.Equal(["2026-11-10 Plan"], NoteNames(cut)), Wait);
    }

    // AC-9: Loading… before the first result; a result for an older tag is dropped; the load runs under indexGate.
    [Fact]
    public async Task TagChanges_StaleResultDropped_UnderIndexGate()
    {
        data.WriteNote("2026-11-10 Plan", "#alpha\n\n!d a\n");
        data.WriteNote("2026-11-11 Review", "#omega\n\n!d o\n");
        await data.RefreshAsync();
        object gate = DesktopFixture.IndexGate(data.State!);
        IRenderedComponent<DecisionsPanel> cut;

        Monitor.Enter(gate);
        try
        {
            cut = Render("alpha");
            cut.Render(p => p.Add(c => c.Tag, "omega"));
            Assert.Equal("Loading…", cut.Find("p[role=status]").TextContent);
            Assert.True(cut.Find("p[role=status]").ClassList.Contains("grey"));
        }
        finally
        {
            Monitor.Exit(gate);
        }

        cut.WaitForAssertion(() => Assert.Equal(["2026-11-11 Review"], NoteNames(cut)), Wait);
        typeof(DesktopState).GetMethod("RaiseChanged", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(data.State, null);
        cut.WaitForAssertion(() => Assert.Equal(["2026-11-11 Review"], NoteNames(cut)), Wait);
    }

    // AC-8: names, people and texts from disk are text, never markup; controls become U+FFFD.
    [Fact]
    public async Task Render_HostileText_AsText()
    {
        data.WriteNote("2026-11-10 <b>x<b>", "!d say <img src=x>\u0007 with @[<i>e</i>]\n");
        await data.RefreshAsync();

        IRenderedComponent<DecisionsPanel> cut = Render(string.Empty);

        cut.WaitForAssertion(() => Assert.Equal(["2026-11-10 <b>x<b>"], NoteNames(cut)), Wait);
        Assert.Empty(cut.FindAll("b, img, i"));
        Assert.Equal("say <img src=x>� with @[<i>e</i>]", cut.Find(".decision-rows .text").TextContent);
        Assert.DoesNotContain("\u0007", cut.Markup, StringComparison.Ordinal);
    }

    // AC-9, 1136: the panel only reads, apart from the one call that sends a question to Verdict.
    [Fact]
    public void Source_CallsOnlySendQuestion()
    {
        string root = RepoFiles.Root();
        string source = File.ReadAllText(Path.Combine(root, "src", "Context.Desktop", "DecisionsPanel.razor"));

        Assert.Single(System.Text.RegularExpressions.Regex.Matches(source, @"\bActions\."));
        Assert.Contains("Actions.SendQuestion(", source, StringComparison.Ordinal);
        Assert.Contains("State.Decisions(", source, StringComparison.Ordinal);
    }

    // 1136 AC-1, AC-6: a numbered question's row sends it and then shows its status; one without a number has no button.
    [Fact]
    public async Task Send_FromRow_ShowsWaiting()
    {
        VerdictFiles.Make(data.VerdictFolder!);
        data.WriteNote("Plan", "?d ab12-42 Which *database*,\nfor now?\n\n- SQLite\n  - + small\n\n?d not numbered\n");
        IRenderedComponent<DecisionsPanel> cut = await Questions(2);
        Assert.Equal("Send to Verdict: Question 42", Assert.Single(cut.FindAll("button.verdict-send")).GetAttribute("aria-label"));
        Assert.Empty(cut.Find(".verdict-status[role=status]").TextContent);

        await StaleClick.ClickAsync(cut, "button.verdict-send");

        cut.WaitForAssertion(() => Assert.Equal("Sent, waiting for Verdict", cut.Find(".verdict-status").TextContent), Wait);
        Assert.Empty(cut.FindAll("button.verdict-send, .verdict-refusal"));
        Assert.Equal(["context-ab12-42.json"], VerdictFiles.Intake(data.VerdictFolder!));
    }

    // 1136 AC-6, AC-9: the refusal shows in the row that was sent, and the button stays.
    [Fact]
    public async Task Send_FromRow_RefusalInThatRow()
    {
        data.WriteNote("Plan", "?d ab12-42 one?\n\n?d ab12-43 two?\n");
        IRenderedComponent<DecisionsPanel> cut = await Questions(2);

        await StaleClick.ClickAsync(cut, "button.verdict-send[aria-label$='43']");

        cut.WaitForAssertion(() => Assert.Equal(
            "Open Verdict once, then send again.", cut.Find(".verdict-refusal[role=alert]").TextContent), Wait);
        Assert.Contains("two?", cut.Find("li:has(.verdict-refusal)").TextContent, StringComparison.Ordinal);
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("button.verdict-send:not([disabled])").Count), Wait);
        Assert.False(Directory.Exists(data.VerdictFolder));
    }

    // 1136: a refusal shown in its row does not move above the list when a later change takes the row away.
    [Fact]
    public async Task Send_FromRow_RefusalStaysWithItsRow()
    {
        data.WriteNote("Plan", "?d ab12-42 one?\n\n?d ab12-43 two?\n");
        IRenderedComponent<DecisionsPanel> cut = await Questions(2);
        await StaleClick.ClickAsync(cut, "button.verdict-send[aria-label$='43']");
        cut.WaitForAssertion(() =>
        {
            Assert.Single(cut.FindAll(".question-rows .verdict-refusal"));
            Assert.Equal(2, cut.FindAll("button.verdict-send:not([disabled])").Count);
        }, Wait);

        data.WriteNote("Plan", "?d ab12-42 one?\n\n!d ab12-43 two? yes\n");
        await data.RefreshAsync();

        cut.WaitForAssertion(() =>
        {
            Assert.Single(cut.FindAll(".question-rows > li"));
            Assert.Empty(cut.FindAll(".verdict-refusal"));
        }, Wait);
    }

    // 1136 AC-8: a question that is no longer as the row shows it is not sent.
    [Theory]
    [InlineData("?d ab12-42 another?\n", DesktopActions.VerdictNoteChangedText)]
    [InlineData("?d ab12-42 one?\n- new\n", DesktopActions.VerdictNoteChangedText)]
    [InlineData("!d ab12-42 one? yes\n", DesktopActions.VerdictQuestionNotOpenText)]
    public async Task Send_FromRow_ChangedOnDisk_Refused(string now, string text)
    {
        VerdictFiles.Make(data.VerdictFolder!);
        data.WriteNote("Other", "?d ab12-43 two?\n");
        data.WriteNote("Plan", "?d ab12-42 one?\n");
        IRenderedComponent<DecisionsPanel> cut = await Questions(2);
        data.WriteNote("Plan", now);

        await StaleClick.ClickAsync(cut, "button.verdict-send[aria-label$='42']");

        // The row of a decided question goes with the reload; its refusal then shows above the list, naming it.
        bool stays = text == DesktopActions.VerdictNoteChangedText;
        cut.WaitForAssertion(() =>
        {
            Assert.Equal(stays ? 2 : 1, cut.FindAll(".question-rows > li").Count);
            IElement refusal = Assert.Single(cut.FindAll(".verdict-refusal[role=alert]"));
            Assert.Equal(stays ? text : "Question 42: " + text, refusal.TextContent);
            Assert.Equal(stays, refusal.Closest(".question-rows") is not null);
        }, Wait);
        Assert.Empty(VerdictFiles.Intake(data.VerdictFolder!));
    }

    // 1136 AC-6, AC-8: the refusal shows too when its question was the only one, so the list is empty after it.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Send_FromRow_LastRowGone_RefusalShows(bool decided)
    {
        VerdictFiles.Make(data.VerdictFolder!);
        data.WriteNote("Plan", "?d ab12-42 one?\n");
        IRenderedComponent<DecisionsPanel> cut = await Questions(1);
        if (decided)
        {
            data.WriteNote("Plan", "!d ab12-42 one? yes\n");
        }
        else
        {
            File.Delete(Path.Combine(data.Root, "Plan.md"));
        }

        await StaleClick.ClickAsync(cut, "button.verdict-send");

        cut.WaitForAssertion(() =>
        {
            Assert.Single(cut.FindAll(".no-questions"));
            Assert.Equal(
                "Question 42: " + DesktopActions.VerdictQuestionNotOpenText,
                Assert.Single(cut.FindAll(".verdict-refusal[role=alert]")).TextContent);
        }, Wait);
        Assert.Empty(VerdictFiles.Intake(data.VerdictFolder!));
    }

    // 1136: after a send with the keyboard the status, which replaces the button, takes the focus; a refused send and
    // one with the mouse move nothing.
    [Theory]
    [InlineData(true, 0, 1)]
    [InlineData(true, 1, 0)]
    [InlineData(false, 0, 0)]
    public async Task Send_FromRow_Focus(bool sent, int clicks, int focused)
    {
        if (sent)
        {
            VerdictFiles.Make(data.VerdictFolder!);
        }

        data.WriteNote("Plan", "?d ab12-42 one?\n");
        IRenderedComponent<DecisionsPanel> cut = await Questions(1);

        await StaleClick.ClickAsync(cut, "button.verdict-send", new MouseEventArgs { Detail = clicks });

        cut.WaitForAssertion(() =>
        {
            Assert.Equal(sent ? "Sent, waiting for Verdict" : string.Empty, cut.Find(".verdict-status").TextContent);
            Assert.Equal(sent ? 0 : 1, cut.FindAll(".verdict-refusal").Count);
        }, Wait);
        await cut.InvokeAsync(() => { });
        Assert.Equal("-1", cut.Find(".verdict-status").GetAttribute("tabindex"));
        Assert.Equal(focused, data.JsCalls().Count(i => i.Identifier == "Blazor._internal.domWrapper.focus"));
    }

    // 1136: the row's grey status is readable on the page in light, dark and Cream (whose middle column has its own
    // colours).
    [Theory]
    [InlineData(":root")]
    [InlineData(":root[data-theme=\"dark\"]")]
    [InlineData(":root[data-theme=\"cream\"] .dialog")]
    public void RowStatus_HasContrast(string theme)
    {
        Assert.Contains("color: var(--grey);", ThemeContrastCssTests.Body(".question-rows .verdict-status"), StringComparison.Ordinal);
        string body = ThemeContrastCssTests.Body(theme);
        double ratio = ThemeContrastCssTests.Contrast(
            ThemeContrastCssTests.Var(body, "--grey"), ThemeContrastCssTests.Var(body, "--background"));
        Assert.True(ratio >= 4.5, theme + " " + ratio);
    }

    // 1136 AC-3, AC-5, AC-6, AC-12: the row's status text and button for each state; the note's title in the file is
    // never shown.
    [Theory]
    [InlineData("draft", "Draft in Verdict, not sent to anyone yet", false)]
    [InlineData("open", "Open in Verdict: 1 of 3 verdicts, due 2026-11-05", false)]
    [InlineData("decided", "Decided in Verdict", false)]
    [InlineData("superseded", "Decided in Verdict", false)]
    [InlineData("undecided", "Undecided in Verdict: the deadline passed without a decision", true)]
    [InlineData("withdrawn", "Withdrawn in Verdict", true)]
    [InlineData("discarded", "Discarded in Verdict: the draft was never sent", true)]
    public async Task Row_ShowsStatus(string state, string text, bool canSend)
    {
        VerdictFiles.Make(data.VerdictFolder!);
        VerdictFiles.WriteStatus(data.VerdictFolder!, "r1", state, note: "<b>odd</b>");
        data.WriteNote("Plan", "?d ab12-42 one?\n");

        IRenderedComponent<DecisionsPanel> cut = await Questions(1);

        Assert.Equal(text, cut.Find(".verdict-status[role=status]").TextContent);
        Assert.Equal(canSend ? 1 : 0, cut.FindAll("button.verdict-send").Count);
        Assert.DoesNotContain("odd", cut.Markup, StringComparison.Ordinal);
    }

    // 1136: without a Verdict folder there is neither a button nor a status.
    [Fact]
    public async Task NoVerdictFolder_NoLine()
    {
        data.VerdictFolder = null;
        data.WriteNote("Plan", "?d ab12-42 one?\n");

        IRenderedComponent<DecisionsPanel> cut = await Questions(1);

        Assert.Empty(cut.FindAll(".verdict-line"));
    }

    // The page with this many open questions, once they are rendered.
    private async Task<IRenderedComponent<DecisionsPanel>> Questions(int count)
    {
        await data.RefreshAsync();
        IRenderedComponent<DecisionsPanel> cut = Render(string.Empty);
        cut.WaitForAssertion(() => Assert.Equal(count, cut.FindAll(".question-rows > li").Count), Wait);
        return cut;
    }

    private IRenderedComponent<DecisionsPanel> Render(string tag) =>
        data.Bunit.Render<DecisionsPanel>(p => p.Add(c => c.Tag, tag));

    private static string[] NoteNames(IRenderedComponent<DecisionsPanel> cut) =>
        cut.FindAll(".decision-rows button.note-button").Select(b => b.GetAttribute("title")!).ToArray();

    // Job 1065 AC-2, AC-12: the note button shows a meeting note's title and date, old and new, cleaned and encoded; its
    // tooltip keeps the full name.
    [Fact]
    public async Task Rows_MeetingNotes_ShowTitleAndDate()
    {
        data.WriteMeeting("Old", "2026-11-12", "# 2026-11-12\n!d ab12-1 one\n");
        data.WriteMeeting("New", "2026-11-11", "# New 2026-11-11\n!d ab12-2 two\n");
        data.WriteMeeting(DesktopFixture.OddMeeting, "2026-11-10", "# 2026-11-10\n!d ab12-3 three\n");
        await data.RefreshAsync();

        IRenderedComponent<DecisionsPanel> cut = data.Bunit.Render<DecisionsPanel>(p => p.Add(c => c.Tag, string.Empty));

        cut.WaitForAssertion(
            () => Assert.Equal(
                ["Meetings/Old/2026-11-12", "Meetings/New/2026-11-11", $"Meetings/{DesktopFixture.OddMeetingShown}/2026-11-10"],
                NoteNames(cut)),
            Wait);
        Assert.Equal(
            ["Old 2026-11-12", "New 2026-11-11", DesktopFixture.OddMeetingShown + " 2026-11-10"],
            cut.FindAll(".decision-rows button.note-button").Select(b => b.TextContent).ToArray());
    }
}
