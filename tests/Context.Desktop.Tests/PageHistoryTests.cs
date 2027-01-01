using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace Context.Tests;

// Job 1150: Back and Forward step through pages as well as notes. Each step shows a page as it was left, at its scroll
// place, loses no typed text and writes nothing about it to disk.
public sealed class PageHistoryTests : IDisposable
{
    // Notes and pages load on Task.Run, and notes are saved there too; every wait passes this timeout.
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private const string Back = "button.note-back";
    private const string Forward = "button.note-forward";

    // The scroll place the web view reports at every reading, so a page scrolled back is scrolled here.
    private const double Place = 420;

    private readonly DesktopFixture data = new();

    public void Dispose() => data.Dispose();

    // AC-1, AC-2, AC-5, AC-7: note, page, note: Back and Forward go through all three in order, unsplit and with
    // another trail in the other pane; the page is scrolled to its place exactly once each time, and the buttons are
    // disabled exactly where the trail ends. A question comes from Decisions, which is then a stop of its own.
    [Theory]
    [MemberData(nameof(SplitPageTests.Pages), MemberType = typeof(SplitPageTests))]
    public Task Page_IsAStop_Unsplit(string open, string panel, string label) => StepThrough(open, panel, label, split: false);

    [Theory]
    [MemberData(nameof(SplitPageTests.Pages), MemberType = typeof(SplitPageTests))]
    public Task Page_IsAStop_InItsPaneOnly(string open, string panel, string label) => StepThrough(open, panel, label, split: true);

    private async Task StepThrough(string open, string panel, string label, bool split)
    {
        WriteEverything();
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenAsync("Alpha");
        int pane = -1;
        if (split)
        {
            await SplitAsync(cut, js, "Beta");
            await ActivateAsync(cut, 0);
            await OpenNote(cut, js, "Delta");
            await ActivateAsync(cut, 1);
            pane = 1;
        }

        js.SetRegionScrollTop(Place);
        string first = split ? "Beta" : "Alpha";
        AssertButtons(cut, back: false, forward: false);
        await OpenPageAsync(cut, open);
        await ShowsAsync(cut, pane, panel);
        await OpenNote(cut, js, "Gamma");
        AssertButtons(cut, back: true, forward: false);

        bool question = open == "question";
        await StepScrolled(cut, Back, pane, panel);
        AssertButtons(cut, back: true, forward: true);
        if (split)
        {
            Assert.Equal(["Delta", label], Panes(cut).Select(p => p.GetAttribute("aria-label")));
        }

        if (question)
        {
            await StepScrolled(cut, Back, pane, ".decisions-panel");
            AssertButtons(cut, back: true, forward: true);
        }

        await StepAsync(cut, Back, pane, first);
        AssertButtons(cut, back: false, forward: true);
        if (question)
        {
            await StepScrolled(cut, Forward, pane, ".decisions-panel");
            AssertButtons(cut, back: true, forward: true);
        }

        await StepScrolled(cut, Forward, pane, panel);
        AssertButtons(cut, back: true, forward: true);
        await StepAsync(cut, Forward, pane, "Gamma");
        AssertButtons(cut, back: true, forward: false);

        if (split)
        {
            // The other pane has its own trail, which no step above moved.
            await ActivateAsync(cut, 0);
            AssertButtons(cut, back: true, forward: false);
            await StepAsync(cut, Back, 0, "Alpha");
            AssertButtons(cut, back: false, forward: true);
            await ShowsAsync(cut, 1, "Gamma");
        }
    }

    // AC-5: opening something new after a step drops the later entries, and a page asked for again adds none.
    [Fact]
    public async Task NewPage_DropsTheLaterEntries_SamePageAddsNone()
    {
        WriteEverything();
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenAsync("Alpha");
        await OpenPageAsync(cut, "button.todos-open");
        await ShowsAsync(cut, -1, ".all-todos-panel");
        await OpenNote(cut, js, "Beta");
        await StepAsync(cut, Back, -1, ".all-todos-panel");
        await StepAsync(cut, Back, -1, "Alpha");

        await OpenPageAsync(cut, "/glossary");
        await ShowsAsync(cut, -1, ".glossary-panel");
        AssertButtons(cut, back: true, forward: false);
        await OpenPageAsync(cut, "/glossary");
        await ShowsAsync(cut, -1, ".glossary-panel");

        await StepAsync(cut, Back, -1, "Alpha");
        AssertButtons(cut, back: false, forward: true);
        await StepAsync(cut, Forward, -1, ".glossary-panel");
        AssertButtons(cut, back: true, forward: false);
    }

    // AC-2, AC-6, AC-7, AC-8: Search comes back with its text, date and open save field, read again, and the row that
    // was opened has the focus.
    [Fact]
    public async Task Search_ComesBackAsItWas()
    {
        WriteEverything();
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenAsync("Alpha");
        js.SetRegionScrollTop(Place);
        await OpenPageAsync(cut, "/search forecast");
        await ShowsAsync(cut, -1, ".search-panel");
        await StaleClick.ChangeAsync(cut, "input.search-from", Typed("2020-01-02"));
        await ShowsAsync(cut, -1, ".search-panel");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".search-hits li")), Wait);
        await ClickAsync(cut, "button.search-save");
        await StaleClick.InputAsync(cut, "input.search-save-name", Typed("Money"));
        await ClickAsync(cut, ".search-hits .note-button");
        await ShowsAsync(cut, -1, "Budget");

        await WriteAndRefresh("Aaa", "# Aaa\n\nanother forecast\n");
        await StepScrolled(cut, Back, -1, ".search-panel");
        Check();
        await StepAsync(cut, Back, -1, "Alpha");
        await StepScrolled(cut, Forward, -1, ".search-panel");
        Check();
        await StepAsync(cut, Forward, -1, "Budget");

        void Check() => cut.WaitForAssertion(
            () =>
            {
                Assert.Equal("forecast", cut.Find(".search-panel .search-input").GetAttribute("value"));
                Assert.Equal("2020-01-02", cut.Find("input.search-from").GetAttribute("value"));
                Assert.Equal("Money", cut.Find("input.search-save-name").GetAttribute("value"));
                Assert.Equal(2, cut.FindAll(".search-hits li").Count);
                // The second row, Budget, is the tab stop.
                Assert.Equal(["-1", "0"], cut.FindAll(".search-hits .note-button").Select(b => b.GetAttribute("tabindex")));
            },
            Wait);
    }

    // AC-2, AC-6: the Glossary keeps its filter; a term added meanwhile shows.
    [Fact]
    public async Task Glossary_KeepsItsFilter()
    {
        WriteEverything();
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenAsync("Alpha");
        await OpenPageAsync(cut, "/glossary");
        await ShowsAsync(cut, -1, ".glossary-panel");
        await StaleClick.InputAsync(cut, "input.glossary-filter", Typed("KPI"));
        await OpenNote(cut, js, "Beta");
        await WriteAndRefresh("More", "# More\n\nKPIX:: another number\n");

        await BackAndForwardAgain(cut, ".glossary-panel", () =>
        {
            Assert.Equal("KPI", cut.Find("input.glossary-filter").GetAttribute("value"));
            string text = cut.Find(".glossary-panel").TextContent;
            Assert.Contains("KPIX", text, StringComparison.Ordinal);
            Assert.DoesNotContain("OKR", text, StringComparison.Ordinal);
        });
    }

    // AC-2, AC-6: People keeps both filters, and one whose value is gone falls back to all.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task People_KeepsItsFilters_GoneValueFallsBack(bool gone)
    {
        WriteEverything();
        data.WriteNote("people", "# people\n");
        data.WriteFile("people/Eve.md", "# Eve\nrole:: lead\naffiliation:: acme\n");
        data.WriteFile("people/Fay.md", "# Fay\nrole:: writer\naffiliation:: beta\n");
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenAsync("Alpha");
        await OpenPageAsync(cut, "button.people-open");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("select.people-affiliation")), Wait);
        await StaleClick.ChangeAsync(cut, "select.people-affiliation", Typed("acme"));
        await StaleClick.ChangeAsync(cut, "select.people-role", Typed("lead"));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("button.person-open")), Wait);
        await OpenNote(cut, js, "Beta");
        await WriteAndRefresh("people/Gil", "# Gil\nrole:: lead\naffiliation:: acme\n");
        if (gone)
        {
            await WriteAndRefresh("people/Gil", "# Gil\nrole:: writer\naffiliation:: beta\n");
            await WriteAndRefresh("people/Eve", "# Eve\nrole:: writer\naffiliation:: beta\n");
        }

        await BackAndForwardAgain(cut, ".people-panel", () =>
        {
            string names = string.Join(' ', cut.FindAll("button.person-open").Select(b => b.TextContent.Trim()));
            Assert.Contains("Eve", names, StringComparison.Ordinal);
            Assert.Contains("Gil", names, StringComparison.Ordinal);
            Assert.Equal(gone, names.Contains("Fay", StringComparison.Ordinal));
        });
    }

    // AC-2, AC-6: Tags keeps the chosen tag, Decisions its tag and the rows shown in full.
    [Fact]
    public async Task Decisions_KeepsTagAndExpandedRows()
    {
        WriteEverything();
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenAsync("Alpha");
        await OpenPageAsync(cut, "/decisions work");
        await ShowsAsync(cut, -1, ".decisions-panel");
        string heading = cut.Find(".decisions-panel h2").TextContent;
        Assert.Contains("#work", heading, StringComparison.Ordinal);
        await ClickAsync(cut, "button.decision-expand");
        await OpenNote(cut, js, "Beta");
        await WriteAndRefresh("Later", $"# Later\n#work\n{DesktopFixture.DecisionFolderLine}\n\n!d ab12-11 later one\n");

        await BackAndForwardAgain(cut, ".decisions-panel", () =>
        {
            Assert.Equal(heading, cut.Find(".decisions-panel h2").TextContent);
            Assert.Contains("later one", cut.Find(".decisions-panel").TextContent, StringComparison.Ordinal);
            Assert.Equal(["false", "false", "true"], cut.FindAll("button.decision-expand").Select(b => b.GetAttribute("aria-expanded")).Order());
        });
    }

    [Fact]
    public async Task Tags_KeepsTheChosenTag()
    {
        WriteEverything();
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenAsync("Alpha");
        await OpenPageAsync(cut, "button.tags-open");
        await ShowsAsync(cut, -1, ".tags-panel");
        await ClickAsync(cut, () => cut.FindAll(".tags-panel button.tag-button").Single(b => b.TextContent.Contains("work", StringComparison.Ordinal)));
        cut.WaitForAssertion(() => Assert.Contains("Anna", cut.Find(".tag-panel").TextContent, StringComparison.Ordinal), Wait);
        await OpenNote(cut, js, "Beta");
        await WriteAndRefresh("Zoo", "# Zoo\n#work\n");
        js.SetRegionScrollTop(Place);

        // Alpha has no place of its own here; the page has one from the step to Alpha on.
        await StepAsync(cut, Back, -1, ".tags-panel");
        Check();
        await StepAsync(cut, Back, -1, "Alpha");
        await StepScrolled(cut, Forward, -1, ".tags-panel");
        Check();

        void Check() => cut.WaitForAssertion(
            () =>
            {
                Assert.Contains("work", cut.Find(".tags-panel button[aria-pressed=true]").TextContent, StringComparison.Ordinal);
                string text = cut.Find(".tag-panel").TextContent;
                Assert.Contains("Anna", text, StringComparison.Ordinal);
                Assert.Contains("Zoo", text, StringComparison.Ordinal);
            },
            Wait);
    }

    // AC-8, AC-19: a question keeps the choice only while the question and its options are the same; the reason and the
    // option draft stay either way.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Question_KeepsTheDraft_ChoiceOnlyWhenUnchanged(bool changed)
    {
        const string ChangedText = "The question changed. This is how it is now; choose again.";
        WriteEverything();
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenAsync("Alpha");
        await OpenPageAsync(cut, "question");
        await ShowsAsync(cut, -1, ".decision-panel");
        await StaleClick.ChangeAsync(cut, "input.option-radio[value='1']", Typed("on"));
        await StaleClick.ChangeAsync(cut, "input.verdict-reason", Typed("we know it"));
        await ClickAsync(cut, "button.suggest-add-option");
        await StaleClick.ChangeAsync(cut, "input.suggest-text", Typed("DuckDB"));
        await OpenNote(cut, js, "Beta");
        if (changed)
        {
            await WriteAndRefresh(
                "Ask", $"# Ask\n#work\n{DesktopFixture.DecisionFolderLine}\n\n?d ab12-9 Which question?\n\n- Postgres\n- SQLite\n");
        }

        await StepAsync(cut, Back, -1, ".decision-panel");
        Check(hint: changed);

        // Seen and left again, it is no longer a changed one.
        await StepAsync(cut, Back, -1, ".decisions-panel");
        await StepAsync(cut, Forward, -1, ".decision-panel");
        Check(hint: false);

        void Check(bool hint) => cut.WaitForAssertion(
            () =>
            {
                Assert.Equal(changed ? 0 : 1, cut.FindAll("input.option-radio[checked]").Count);
                Assert.Equal(changed ? null : "1", cut.FindAll("input.option-radio[checked]").FirstOrDefault()?.GetAttribute("value"));
                Assert.Equal(hint, cut.Find(".decision-panel").TextContent.Contains(ChangedText, StringComparison.Ordinal));
                Assert.Equal("we know it", cut.Find("input.verdict-reason").GetAttribute("value"));
                Assert.Equal("DuckDB", cut.Find("input.suggest-text").GetAttribute("value"));
            },
            Wait);
    }

    // AC-8: Triage keeps its open form and text while its line is still the first; else the form is gone.
    [Fact]
    public async Task Triage_KeepsItsForm()
    {
        WriteEverything();
        data.WriteNote("inbox", "# inbox\n- call Anna\n- ring Bob\n");
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenAsync("Alpha");
        await OpenPageAsync(cut, "button.triage-open");
        await ShowsAsync(cut, -1, ".triage-panel");
        await ClickAsync(cut, "button.triage-todo");
        await StaleClick.InputAsync(cut, "input.triage-todo-text", Typed("call Anna tomorrow"));
        await StaleClick.InputAsync(cut, "input.triage-date", Typed("2026-11"));
        await OpenNote(cut, js, "Beta");

        await BackAndForwardAgain(cut, ".triage-panel", () =>
        {
            Assert.Equal("call Anna tomorrow", cut.Find("input.triage-todo-text").GetAttribute("value"));
            Assert.Equal("2026-11", cut.Find("input.triage-date").GetAttribute("value"));
        });

        await StepAsync(cut, Forward, -1, "Beta");
        await WriteAndRefresh("inbox", "# inbox\n- ring Bob\n");
        await StepAsync(cut, Back, -1, ".triage-panel");
        cut.WaitForAssertion(() => Assert.Contains("ring Bob", cut.Find(".triage-panel").TextContent, StringComparison.Ordinal), Wait);
        Assert.Empty(cut.FindAll("input.triage-todo-text"));
    }

    // AC-6: the mail digest shows the rows it had read, without the one dismissed, and reads no mail again.
    [Fact]
    public async Task MailDigest_KeepsItsRows_ReadsNoMailAgain()
    {
        SettingsStore store = new SettingsStore(data.Root);
        store.SaveOutlook(true);
        store.SaveMailDigest(true);
        DateTime received = data.UtcNow.AddDays(-1);
        data.Outlook.Mails.Add(new MailMessage("One", "Anna", received, "IPM.Note", "Please send it."));
        data.Outlook.Mails.Add(new MailMessage("Two", "Bob", received.AddHours(-1), "IPM.Note", "Please call me."));
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenAsync("Alpha");
        await data.State!.OutlookSettled().WaitAsync(Wait);
        await OpenPageAsync(cut, "/digest");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("button.read-mail:not([disabled])")), Wait);
        await ClickAsync(cut, "button.read-mail");
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".digest-row").Count), Wait);
        await ClickAsync(cut, "button.digest-dismiss");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".digest-row")), Wait);
        string left = cut.Find(".digest-row .digest-text").TextContent;
        int calls = data.Outlook.MailCalls;
        await OpenNote(cut, js, "Beta");

        await BackAndForwardAgain(cut, ".mail-digest-panel", () =>
            Assert.Equal(left, Assert.Single(cut.FindAll(".digest-row .digest-text")).TextContent));

        Assert.Equal(calls, data.Outlook.MailCalls);
    }

    // AC-6: back on the digest while a read or an Accept still runs, the page shows it running and gets its result, so
    // no read is lost and no row is accepted twice.
    [Fact]
    public async Task MailDigest_LeftWhileRunning_GetsTheResult()
    {
        SettingsStore store = new SettingsStore(data.Root);
        store.SaveOutlook(true);
        store.SaveMailDigest(true);
        data.OutlookTimeout = TimeSpan.FromMinutes(5);
        DateTime received = data.UtcNow.AddDays(-1);
        data.Outlook.Mails.Add(new MailMessage("One", "Anna", received, "IPM.Note", "Please send it."));
        data.Outlook.Mails.Add(new MailMessage("Two", "Bob", received.AddHours(-1), "IPM.Note", "Please call me."));
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenAsync("Alpha");
        await data.State!.OutlookSettled().WaitAsync(Wait);
        await OpenPageAsync(cut, "/digest");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("button.read-mail:not([disabled])")), Wait);

        data.Outlook.Block();
        Task read = ClickAsync(cut, "button.read-mail");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".mail-digest-reading")), Wait);
        await OpenNote(cut, js, "Beta");
        await StepAsync(cut, Back, -1, ".mail-digest-panel");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".mail-digest-reading")), Wait);
        data.Outlook.Release();
        await read.WaitAsync(Wait);
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".digest-row").Count), Wait);
        Assert.Equal(1, data.Outlook.MailCalls);

        SortedDictionary<string, string> before = LayoutSnapshot.Take(cut, data.Root, TagIndex.FileName, "todos", ".todos.lock");
        using ManualResetEventSlim release = new ManualResetEventSlim();
        data.Actions!.BeforeWrite = () => Assert.True(release.Wait(Wait));
        Task accept = ClickAsync(cut, "button.digest-accept");
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("button.digest-accept[disabled]").Count), Wait);
        await StepAsync(cut, Forward, -1, "Beta");
        await StepAsync(cut, Back, -1, ".mail-digest-panel");
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("button.digest-accept[disabled]").Count), Wait);
        release.Set();
        await accept.WaitAsync(Wait);
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("button.digest-accept:not([disabled])")), Wait);
        // Accepted once; besides the todo, the steps themselves only save the shown page (job 1156).
        Assert.Single(data.Todos!.List());
        Assert.Equal(before, LayoutSnapshot.Take(cut, data.Root, TagIndex.FileName, "todos", ".todos.lock"));
    }

    // AC-16: a dialog opened while a step still reads the scroll place stops the step, also one to the other pane.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DialogOpenedDuringAStep_StopsIt(bool beside)
    {
        WriteEverything();
        data.AddTodo("call Anna", DesktopFixture.Today);
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenAsync("Alpha");
        int pane = -1;
        if (beside)
        {
            await SplitAsync(cut, js, "Beta");
            await OpenPageAsync(cut, "/glossary");
            await ShowsAsync(cut, 1, ".glossary-panel");
        }

        await OpenPageAsync(cut, "button.todos-open");
        if (beside)
        {
            pane = 1;
            await ShowsAsync(cut, 1, ".all-todos-panel");
            await ActivateAsync(cut, 0);
            await OpenPageAsync(cut, "/glossary");
            await ShowsAsync(cut, 0, ".glossary-panel");
            await ActivateAsync(cut, 1);
        }

        await ShowsAsync(cut, pane, ".all-todos-panel");
        JSRuntimeInvocationHandler<double> place = data.Bunit.JSInterop.Setup<double>("ContextEditor.regionScrollTop", _ => true);
        Task step = ClickAsync(cut, () => InPane(cut, Back));
        cut.WaitForAssertion(() => Assert.NotEmpty(place.Invocations), Wait);
        await ClickAsync(cut, () => cut.FindAll(".all-todos-panel li.todo .text").Single(e => e.TextContent.Contains("call Anna", StringComparison.Ordinal)));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("input.todo-dialog-edit")), Wait);
        place.SetResult(Place);
        await step.WaitAsync(Wait);
        await SettledAsync(cut);

        Assert.Single(cut.FindAll("input.todo-dialog-edit"));
        Assert.Single(cut.FindAll(".all-todos-panel"));
        if (beside)
        {
            Assert.Equal("true", Panes(cut)[1].GetAttribute("aria-current"));
        }
    }

    // AC-14: Settings comes back as freshly opened: nothing typed there is in a field, and no trail entry has a state.
    [Fact]
    public async Task Settings_ForgetsWhatWasTyped()
    {
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenAsync("Alpha");
        await OpenPageAsync(cut, "button.settings-open");
        await ShowsAsync(cut, -1, ".settings-panel");
        const string Fields = ".settings-panel input[type=text], .settings-panel input[type=password]";
        List<string?> before = cut.FindAll(Fields).Select(f => f.GetAttribute("value")).ToList();
        Assert.Contains(cut.FindAll(Fields), f => f.ClassList.Contains("pro-key"));
        Assert.Contains(cut.FindAll(Fields), f => f.ClassList.Contains("devops-token"));
        Assert.Contains(cut.FindAll(Fields), f => f.ClassList.Contains("calendar-link-field"));
        for (int i = 0; i < before.Count; i++)
        {
            int index = i;
            foreach (string kind in new[] { "oninput", "onchange" })
            {
                if (cut.FindAll(Fields)[index].HasAttribute("blazor:" + kind))
                {
                    await StaleClick.FireAsync(cut, () => cut.FindAll(Fields)[index], e => e.TriggerEventAsync(kind, Typed("secret-7f3a")));
                }
            }
        }

        await OpenNote(cut, js, "Beta");
        await StepAsync(cut, Back, -1, ".settings-panel");
        Check();
        await StepAsync(cut, Back, -1, "Alpha");
        await StepAsync(cut, Forward, -1, ".settings-panel");
        Check();

        void Check()
        {
            Assert.All(cut.FindAll(Fields), f => Assert.DoesNotContain("secret-7f3a", f.GetAttribute("value") ?? string.Empty, StringComparison.Ordinal));
            Assert.DoesNotContain("secret-7f3a", cut.Markup, StringComparison.Ordinal);
        }
    }

    // AC-8: unsaved text in the note under a page survives the steps, and no editor mounts again. A step that replaces
    // the note asks when it can't be saved: Keep editing changes nothing, Discard takes the step.
    [Fact]
    public async Task UnsavableNote_StaysUnderAPage_AsksWhenReplaced()
    {
        WriteEverything();
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenAsync("Alpha");
        await OpenNote(cut, js, "Beta");
        await OpenPageAsync(cut, "button.todos-open");
        await ShowsAsync(cut, -1, ".all-todos-panel");
        await StepAsync(cut, Back, -1, "Beta");
        js.EditUnsavable("# Beta\n\nTyped\n");
        int mounts = js.Calls("ContextEditor.mount").Count;

        await StepAsync(cut, Forward, -1, ".all-todos-panel");
        Assert.Empty(cut.FindAll("[role=dialog]"));
        await StepAsync(cut, Back, -1, "Beta");
        Assert.Equal(mounts, js.Calls("ContextEditor.mount").Count);
        Assert.True(js.Dirty);

        await ClickAsync(cut, Back);
        cut.WaitForAssertion(() => Assert.Equal("Discard changes to Beta?", cut.Find("[role=dialog] .question").TextContent), Wait);
        await StaleClick.ClickAsync(cut, "[role=dialog] button.cancel");
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[role=dialog]")), Wait);
        await ShowsAsync(cut, -1, "Beta");
        AssertButtons(cut, back: true, forward: true);
        Assert.True(js.Dirty);
        Assert.Equal(mounts, js.Calls("ContextEditor.mount").Count);

        await ClickAsync(cut, Back);
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[role=dialog] button.confirm")), Wait);
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");
        await ShowsAsync(cut, -1, "Alpha");
        AssertButtons(cut, back: false, forward: true);
    }

    // AC-8: the same from a page: it stays, with the note below it, until Discard.
    [Fact]
    public async Task UnsavableNoteUnderAPage_AsksWhenAnEarlierNoteComesBack()
    {
        WriteEverything();
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenAsync("Alpha");
        await OpenPageAsync(cut, "button.todos-open");
        await ShowsAsync(cut, -1, ".all-todos-panel");
        await OpenNote(cut, js, "Beta");
        js.EditUnsavable("# Beta\n\nTyped\n");
        await StepAsync(cut, Back, -1, ".all-todos-panel");

        await ClickAsync(cut, Back);
        cut.WaitForAssertion(() => Assert.Equal("Discard changes to Beta?", cut.Find("[role=dialog] .question").TextContent), Wait);
        await StaleClick.ClickAsync(cut, "[role=dialog] button.cancel");
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[role=dialog]")), Wait);
        await ShowsAsync(cut, -1, ".all-todos-panel");
        AssertButtons(cut, back: true, forward: true);
        Assert.True(js.Dirty);

        await ClickAsync(cut, Back);
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[role=dialog] button.confirm")), Wait);
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");
        await ShowsAsync(cut, -1, "Alpha");
    }

    // AC-8: the covered note comes back at its place: still mounted, and also when another note was shown meanwhile, by
    // a step or by the page's ×.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CoveredNote_ComesBackAtItsPlace(bool close)
    {
        WriteEverything();
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenAsync("Alpha");
        js.SetRegionScrollTop(Place);
        await OpenPageAsync(cut, "button.todos-open");
        await ShowsAsync(cut, -1, ".all-todos-panel");
        int mounts = js.Calls("ContextEditor.mount").Count;
        await StepScrolled(cut, close ? ".all-todos-panel button.close" : Back, -1, "Alpha");
        Assert.Equal(mounts, js.Calls("ContextEditor.mount").Count);

        await StepAsync(cut, Forward, -1, ".all-todos-panel");
        await OpenNote(cut, js, "Beta");
        js.SetRegionScrollTop(0);
        await StepAsync(cut, Back, -1, ".all-todos-panel");
        await StepScrolled(cut, Back, -1, "Alpha");
        Assert.Equal(mounts + 2, js.Calls("ContextEditor.mount").Count);
    }

    // AC-3, AC-9: × on Decisions, Back and, for Search, Back to search end in the same view and button state, in either
    // pane.
    [Theory]
    [InlineData(0, true)]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(1, false)]
    public async Task OwnButtons_DoWhatBackDoes(int pane, bool own)
    {
        WriteEverything();
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenAsync("Alpha");
        await SplitAsync(cut, js, "Beta");
        await ActivateAsync(cut, pane);
        string first = pane == 0 ? "Alpha" : "Beta";

        await ClickAsync(cut, "button.decisions-open");
        await ShowsAsync(cut, pane, ".decisions-panel");
        await StepAsync(cut, own ? ".decisions-panel button.close" : Back, pane, first);
        AssertButtons(cut, back: false, forward: true);
        await StepAsync(cut, Forward, pane, ".decisions-panel");

        await OpenPageAsync(cut, "/search forecast");
        await ShowsAsync(cut, pane, ".search-panel");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".search-hits .note-button")), Wait);
        await ClickAsync(cut, ".search-hits .note-button");
        await ShowsAsync(cut, pane, "Budget");
        await StepAsync(cut, own ? "button.search-back" : Back, pane, ".search-panel");
        AssertButtons(cut, back: true, forward: true);
        await StepAsync(cut, Forward, pane, "Budget");
        await StepAsync(cut, Back, pane, ".search-panel");
        await StepAsync(cut, Back, pane, ".decisions-panel");
    }

    // AC-9: × on a question's page is a Back step when Decisions is the entry before.
    [Fact]
    public async Task QuestionClose_StepsBackToDecisions()
    {
        WriteEverything();
        (IRenderedComponent<Main> cut, _) = await OpenAsync("Alpha");
        await OpenPageAsync(cut, "question");
        await ShowsAsync(cut, -1, ".decision-panel");

        await StepAsync(cut, ".decision-panel button.close", -1, ".decisions-panel");
        AssertButtons(cut, back: true, forward: true);
        await StepAsync(cut, Forward, -1, ".decision-panel");
        await StepAsync(cut, Back, -1, ".decisions-panel");
        await StepAsync(cut, Back, -1, "Alpha");
        AssertButtons(cut, back: false, forward: true);
    }

    // AC-9: with no entry before it, × on Decisions closes the view; Back has nowhere to go.
    [Fact]
    public async Task DecisionsWithoutAnEarlierEntry_CloseShowsNoNote()
    {
        WriteEverything();
        new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await ClickAsync(cut, "button.decisions-open");
        await ShowsAsync(cut, -1, ".decisions-panel");
        AssertButtons(cut, back: false, forward: false);

        await ClickAsync(cut, ".decisions-panel button.close");

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".current-region p.no-note")), Wait);
        Assert.Empty(cut.FindAll(".decisions-panel"));
    }

    // AC-10: × on another page moves the position to the entry before when that is what shows, else to the one after,
    // else what shows becomes a new entry.
    [Fact]
    public async Task Close_MovesToTheNeighbour_OrAddsAnEntry()
    {
        WriteEverything();
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenAsync("Alpha");
        await OpenPageAsync(cut, "button.todos-open");
        await ShowsAsync(cut, -1, ".all-todos-panel");
        await StepAsync(cut, ".all-todos-panel button.close", -1, "Alpha");
        AssertButtons(cut, back: false, forward: true);
        await StepAsync(cut, Forward, -1, ".all-todos-panel");

        // The entry after: Beta stays mounted under the page after a step back from it.
        await OpenNote(cut, js, "Beta");
        await StepAsync(cut, Back, -1, ".all-todos-panel");
        await StepAsync(cut, ".all-todos-panel button.close", -1, "Beta");
        AssertButtons(cut, back: true, forward: false);
        await StepAsync(cut, Back, -1, ".all-todos-panel");

        // Neither: Beta is two entries away.
        await OpenPageAsync(cut, "/glossary");
        await ShowsAsync(cut, -1, ".glossary-panel");
        await StepAsync(cut, ".glossary-panel button.close", -1, "Beta");
        AssertButtons(cut, back: true, forward: false);
        await StepAsync(cut, Back, -1, ".glossary-panel");
        await StepAsync(cut, Back, -1, ".all-todos-panel");
        await StepAsync(cut, Back, -1, "Alpha");
    }

    // AC-4, AC-11: a step to a note or a page the other pane shows makes that pane active: nothing is saved or asked, the
    // first pane keeps its page and note, and neither trail moves.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StepToWhatTheOtherPaneShows_ActivatesIt(bool page)
    {
        WriteEverything();
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenAsync("Alpha");
        await SplitAsync(cut, js, "Beta");
        if (page)
        {
            await OpenPageAsync(cut, "button.todos-open");
            await ShowsAsync(cut, 1, ".all-todos-panel");
        }

        string held = page ? ".all-todos-panel" : "Beta";
        await OpenNote(cut, js, "Gamma");
        await ActivateAsync(cut, 0);
        await OpenShownAsync(cut, held);
        await ShowsAsync(cut, 0, held);
        await ActivateAsync(cut, 1);
        js.EditUnsavable("# Gamma\n\nTyped\n");
        // The opened notes and pages are saved as recent notes and layout: only when that is done do two
        // snapshots show what Back writes.
        LayoutSnapshot.WaitSaved(cut);
        data.WaitForRecentWrites();
        SortedDictionary<string, string> files = FileSnapshot.Take(data.Root, "context.db");

        await ClickAsync(cut, Back);

        cut.WaitForAssertion(() => Assert.Equal("true", Panes(cut)[0].GetAttribute("aria-current")), Wait);
        await ShowsAsync(cut, 0, held);
        await ShowsAsync(cut, 1, "Gamma");
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.True(js.Dirty);
        Assert.Equal(files, FileSnapshot.Take(data.Root, "context.db"));
        AssertButtons(cut, back: true, forward: false);
        await ActivateAsync(cut, 1);
        AssertButtons(cut, back: true, forward: false);
    }

    // AC-11: a page the other pane shows with another text or tag takes the entry's one there.
    [Theory]
    [InlineData("search")]
    [InlineData("glossary")]
    [InlineData("decisions")]
    [InlineData("tags")]
    public async Task StepToAPageTheOtherPaneShows_TakesTheEntrysText(string page)
    {
        WriteEverything();
        data.WriteNote("Home", $"# Home\n#home\n{DesktopFixture.DecisionFolderLine}\n\n!d ab12-12 paint it\n");
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenAsync("Alpha");
        await SplitAsync(cut, js, "Beta");
        await Open("forecast", "KPI", "work");
        await OpenNote(cut, js, "Gamma");
        await ActivateAsync(cut, 0);
        await Open("goal", "OKR", "home");
        await ActivateAsync(cut, 1);

        await ClickAsync(cut, Back);

        cut.WaitForAssertion(() => Assert.Equal("true", Panes(cut)[0].GetAttribute("aria-current")), Wait);
        cut.WaitForAssertion(() => Assert.Equal(page switch { "search" => "forecast", "glossary" => "KPI", _ => "#work" }, Shown()), Wait);
        await ShowsAsync(cut, 1, "Gamma");

        async Task Open(string text, string term, string tag)
        {
            switch (page)
            {
                case "search":
                    await OpenPageAsync(cut, "/search " + text);
                    break;
                case "glossary":
                    await OpenPageAsync(cut, "/glossary");
                    cut.WaitForAssertion(() => Assert.Single(cut.FindAll("input.glossary-filter")), Wait);
                    await StaleClick.InputAsync(cut, "input.glossary-filter", Typed(term));
                    break;
                case "decisions":
                    await OpenPageAsync(cut, "/decisions " + tag);
                    break;
                default:
                    await OpenPageAsync(cut, "button.tags-open");
                    cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".tags-panel button.tag-button")), Wait);
                    await ClickAsync(cut, () => cut.FindAll(".tags-panel button.tag-button").Single(b => b.TextContent == "#" + tag));
                    break;
            }

            string wanted = page switch { "search" => text, "glossary" => term, _ => "#" + tag };
            cut.WaitForAssertion(() => Assert.Equal(wanted, Shown()), Wait);
            await SettledAsync(cut);
        }

        string? Shown() => page switch
        {
            "search" => cut.Find(".search-panel input[type=search], .search-panel input").GetAttribute("value"),
            "glossary" => cut.Find("input.glossary-filter").GetAttribute("value"),
            "decisions" => cut.Find(".decisions-panel h2").TextContent.Replace("Decisions: ", string.Empty, StringComparison.Ordinal),
            _ => cut.Find(".tags-panel button[aria-pressed=true]").TextContent,
        };
    }

    // AC-12: a pane starts its trail with what opened in it, and the pane that is left keeps its own.
    [Fact]
    public async Task ClosePane_SurvivorKeepsItsTrail()
    {
        WriteEverything();
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenAsync("Alpha");
        await OpenPageAsync(cut, "button.todos-open");
        await ShowsAsync(cut, -1, ".all-todos-panel");
        await StepAsync(cut, Back, -1, "Alpha");
        await SplitAsync(cut, js, "Beta");
        AssertButtons(cut, back: false, forward: false);
        await OpenPageAsync(cut, "/glossary");
        await ShowsAsync(cut, 1, ".glossary-panel");

        await ClickAsync(cut, () => cut.FindAll(".pane-close")[1]);

        await ShowsAsync(cut, -1, "Alpha");
        AssertButtons(cut, back: false, forward: true);
        await StepAsync(cut, Forward, -1, ".all-todos-panel");
        AssertButtons(cut, back: true, forward: false);
    }

    // AC-13: the entries of a deleted note are skipped, also when a page stands between.
    [Fact]
    public async Task DeletedNote_IsSkipped()
    {
        WriteEverything();
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenAsync("Alpha");
        await OpenNote(cut, js, "Beta");
        await OpenPageAsync(cut, "button.todos-open");
        await ShowsAsync(cut, -1, ".all-todos-panel");
        await OpenNote(cut, js, "Gamma");
        File.Delete(PathOf("Beta"));
        await data.State!.Refresh();

        await StepAsync(cut, Back, -1, ".all-todos-panel");
        await StepAsync(cut, Back, -1, "Alpha");
        AssertButtons(cut, back: false, forward: true);
        await StepAsync(cut, Forward, -1, ".all-todos-panel");
    }

    // AC-13: a panel's entry brings its note back with the panel above it; with that note gone the panel shows above the
    // pane's note.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Panel_ComesBackAboveItsNote(bool gone)
    {
        WriteEverything();
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenAsync("Alpha");
        await OpenPageAsync(cut, "/tags work");
        await ShowsAsync(cut, -1, ".tag-panel");
        await OpenNote(cut, js, "Beta");
        if (gone)
        {
            File.Delete(PathOf("Alpha"));
            await data.State!.Refresh();
        }

        await StepAsync(cut, Back, -1, ".tag-panel");

        cut.WaitForAssertion(() => Assert.Equal(gone ? "Beta" : "Alpha", cut.Find(".note-title").GetAttribute("title")), Wait);
    }

    // AC-13: a rename or a move of a note renames it in its panel's entry too.
    [Theory]
    [InlineData("rename", ".rename-title", "Omega", "Omega")]
    [InlineData("move", ".move-parent", "Beta", "Beta/Alpha")]
    public async Task Panel_NoteRenamedOrMoved_ComesBackWithNewName(string command, string field, string typed, string moved)
    {
        WriteEverything();
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenAsync("Alpha");
        await OpenPageAsync(cut, "/tags work");
        await ShowsAsync(cut, -1, ".tag-panel");
        await OpenNote(cut, js, "Beta");
        await OpenNote(cut, js, "Alpha");
        await MainTests.ChooseAsync(cut, command);
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll($".note-toolbar {field}")), Wait);
        await StaleClick.InputAsync(cut, field, Typed(typed));
        await StaleClick.KeyDownAsync(cut, field, new KeyboardEventArgs { Key = "Enter" });
        cut.WaitForAssertion(() => Assert.Equal(moved, js.MountedName()), Wait);
        await SettledAsync(cut);

        await StepAsync(cut, Back, -1, "Beta");
        await StepAsync(cut, Back, -1, ".tag-panel");

        cut.WaitForAssertion(() => Assert.Equal(moved, cut.Find(".note-title").GetAttribute("title")), Wait);
    }

    // AC-13: with its note in the other pane, a panel comes back above the pane's own note.
    [Fact]
    public async Task Panel_NoteInTheOtherPane_ShowsAboveThePanesNote()
    {
        WriteEverything();
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenAsync("Alpha");
        await SplitAsync(cut, js, "Beta");
        await OpenPageAsync(cut, "/tags work");
        await ShowsAsync(cut, 1, ".tag-panel");
        await OpenNote(cut, js, "Gamma");
        await ActivateAsync(cut, 0);
        await OpenNote(cut, js, "Beta");
        await ActivateAsync(cut, 1);

        await StepAsync(cut, Back, 1, ".tag-panel");

        cut.WaitForAssertion(
            () => Assert.Equal(["Beta", "Gamma"], Panes(cut).Select(p => p.QuerySelector(".note-title")?.GetAttribute("title"))),
            Wait);
    }

    // AC-7: a page left before its first load rendered is not scrolled, nor is what shows then.
    [Fact]
    public async Task PageLeftWhileLoading_IsNotScrolled()
    {
        TaskCompletionSource shown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        data.CreateState();
        int calls = 0;
        IRenderedComponent<HeldPage> left = data.Bunit.Render<HeldPage>(p => p.Add(c => c.OnShown, () =>
        {
            calls++;
            return Task.CompletedTask;
        }));
        await left.InvokeAsync(() => left.Instance.Dispose());
        await left.InvokeAsync(left.Instance.Finish);
        Assert.Equal(0, calls);

        IRenderedComponent<HeldPage> stayed = data.Bunit.Render<HeldPage>(p => p.Add(c => c.OnShown, () =>
        {
            calls++;
            shown.TrySetResult();
            return Task.CompletedTask;
        }));
        Assert.Equal(0, calls);
        await stayed.InvokeAsync(stayed.Instance.Finish);
        await shown.Task.WaitAsync(Wait);
        await stayed.InvokeAsync(stayed.Instance.Finish);
        Assert.Equal(1, calls);
    }

    // AC-7: the Journal loads back to the oldest day it had shown, past the pause of an empty stretch, and no further;
    // a read that fails ends it with its line, and either way it reports its first load once.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Journal_LoadsBackToItsOldestDay(bool failing)
    {
        DateOnly old = DesktopFixture.Today.AddDays(-Journal.BatchDays * (JournalPanel.EmptyBatchesBeforePause + 3));
        string oldName = old.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        data.WriteNote("2026-10-29", "# Today\n");
        data.WriteNote(oldName, "# Long ago\n");
        data.WriteNote("2020-01-01", "# Older still\n");
        new EditorJs(data.Bunit);
        data.Bunit.JSInterop.SetupVoid("ContextJournal.watch", _ => true).SetVoidResult();
        data.Bunit.JSInterop.SetupVoid("ContextJournal.stop", _ => true).SetVoidResult();
        data.CreateState();
        PageSlot slot = new PageSlot { State = new JournalState(old) };
        int shown = 0;
        TaskCompletionSource reported = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int reads = 0;
        ReadJournal.Read = journal =>
        {
            reads++;
            return failing && reads == 3 ? throw new InvalidOperationException("read") : Task.Run(journal.ReadBatch);
        };
        IRenderedComponent<ReadJournal> cut = data.Bunit.Render<ReadJournal>(p => p
            .Add(c => c.Slot, slot)
            .Add(c => c.OnShown, () =>
            {
                shown++;
                reported.TrySetResult();
                return Task.CompletedTask;
            }));

        // The report follows the last render, so no wait on a render sees it.
        await reported.Task.WaitAsync(Wait);
        Assert.Equal(!failing, cut.Markup.Contains(oldName, StringComparison.Ordinal));
        Assert.DoesNotContain("2020-01-01", cut.Markup, StringComparison.Ordinal);
        Assert.Equal(failing ? 3 : JournalPanel.EmptyBatchesBeforePause + 4, reads);
        Assert.Empty(cut.FindAll("button.journal-more"));
        Assert.Equal(1, shown);
    }

    // AC-15: steps write nothing but the recent notes: no search, filter or draft is in a file, and a new start has an
    // empty trail.
    [Fact]
    public async Task Steps_WriteNothing_NewStartIsEmpty()
    {
        WriteEverything();
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenAsync("Alpha");
        await OpenPageAsync(cut, "/search zebra7searched");
        await ShowsAsync(cut, -1, ".search-panel");
        await OpenPageAsync(cut, "/glossary");
        await ShowsAsync(cut, -1, ".glossary-panel");
        await StaleClick.InputAsync(cut, "input.glossary-filter", Typed("zebra7filter"));
        await OpenPageAsync(cut, "question");
        await ShowsAsync(cut, -1, ".decision-panel");
        await StaleClick.ChangeAsync(cut, "input.verdict-reason", Typed("zebra7reason"));
        await OpenNote(cut, js, "Beta");
        SortedDictionary<string, string> files = LayoutSnapshot.Take(cut, data.Root, "context.db", "recent.json");

        await StepAsync(cut, Back, -1, ".decision-panel");
        await StepAsync(cut, Back, -1, ".decisions-panel");
        await StepAsync(cut, Back, -1, ".glossary-panel");
        await StepAsync(cut, Back, -1, ".search-panel");
        await StepAsync(cut, Forward, -1, ".glossary-panel");

        Assert.Equal(files, LayoutSnapshot.Take(cut, data.Root, "context.db", "recent.json"));
        foreach (string path in Directory.EnumerateFiles(data.Root, "*", SearchOption.AllDirectories))
        {
            using FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using StreamReader reader = new StreamReader(stream, System.Text.Encoding.Latin1);
            Assert.False((await reader.ReadToEndAsync()).Contains("zebra7", StringComparison.Ordinal), path);
        }

        using DesktopFixture again = new DesktopFixture();
        Directory.CreateDirectory(again.Root);
        foreach (string path in Directory.EnumerateFiles(data.Root, "*.*", SearchOption.TopDirectoryOnly)
            .Where(p => p.EndsWith(".md", StringComparison.Ordinal) || p.EndsWith(".json", StringComparison.Ordinal)))
        {
            File.Copy(path, Path.Combine(again.Root, Path.GetFileName(path)), overwrite: true);
        }

        new EditorJs(again.Bunit);
        IRenderedComponent<Main> restarted = await again.RenderAsync<Main>();
        AssertButtons(restarted, back: false, forward: false);
        Assert.DoesNotContain("zebra7", restarted.Markup, StringComparison.Ordinal);
    }

    // AC-16: the mouse's side buttons step through pages; with the page's own dialog open they do nothing and its text
    // stays, and after Cancel they step again.
    [Fact]
    public async Task MouseSideButtons_Pages_TodoDialogBlocks()
    {
        WriteEverything();
        data.AddTodo("call Anna", DesktopFixture.Today);
        (IRenderedComponent<Main> cut, _) = await OpenAsync("Alpha");
        await OpenPageAsync(cut, "button.todos-open");
        await ShowsAsync(cut, -1, ".all-todos-panel");
        await MouseUp(cut, 3);
        await ShowsAsync(cut, -1, "Alpha");
        await MouseUp(cut, 4);
        await ShowsAsync(cut, -1, ".all-todos-panel");

        await ClickAsync(cut, () => cut.FindAll(".all-todos-panel li.todo .text").Single(e => e.TextContent.Contains("call Anna", StringComparison.Ordinal)));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("input.todo-dialog-edit")), Wait);
        await StaleClick.InputAsync(cut, "input.todo-dialog-edit", Typed("call Anna soon"));
        await MouseUp(cut, 3);
        await MouseUp(cut, 4);
        await SettledAsync(cut);
        Assert.Equal("call Anna soon", cut.Find("input.todo-dialog-edit").GetAttribute("value"));
        Assert.Single(cut.FindAll(".all-todos-panel"));

        await StaleClick.ClickAsync(cut, ".todo-dialog button.cancel");
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[role=dialog]")), Wait);
        await MouseUp(cut, 3);
        await ShowsAsync(cut, -1, "Alpha");
    }

    // AC-16: a dialog a page or panel owns blocks a step wherever it is.
    [Theory]
    [InlineData("similar")]
    [InlineData("verdict")]
    [InlineData("triage")]
    [InlineData("appointment")]
    [InlineData("settings")]
    public async Task MouseSideButtons_OwnDialogOpen_DoNothing(string dialog)
    {
        WriteEverything();
        data.WriteNote("inbox", "# inbox\n- call Anna\n");
        data.WriteNote("Project plan", "one\n");
        data.WriteNote("Project plans", "two\n");
        data.WriteNote("Tasks", "# Tasks\n\n- next: @[Anna] budget\n");
        if (dialog == "verdict")
        {
            data.UtcNow = VerdictFiles.AfterDecisions.UtcDateTime;
            data.WriteNote("Plan", $"# Plan\n{DesktopFixture.DecisionFolderLine}\n\n?d ab12-42 Which one?\n\n- Red\n- Blue\n");
            VerdictFiles.Make(data.VerdictFolder!);
            VerdictFiles.WriteDecision(data.VerdictFolder!, VerdictFiles.Decision("A"));
        }

        (IRenderedComponent<Main> cut, EditorJs js) = await OpenAsync("Alpha");
        await OpenNote(cut, js, "Beta");
        (string open, string panel, string button) = dialog switch
        {
            "similar" => ("/similar", ".similar-panel", ".similar-rows button.keep-first"),
            "verdict" => ("button.decisions-open", ".decisions-panel", "button.verdict-take"),
            "triage" => ("button.triage-open", ".triage-panel", "button.triage-drop"),
            "appointment" => ("button.appointment-item", ".appointment-page", ".appointment-page li.topic input.done"),
            _ => ("button.settings-open", ".settings-panel", "button.meeting-headings-check"),
        };
        if (dialog == "settings")
        {
            // A meeting note with the old heading, so the check has something to ask about.
            data.WriteNote("Meetings", "# Meetings\n");
            data.WriteFile("Meetings/Weekly.md", "# Weekly\n");
            data.WriteFile("Meetings/Weekly/2026-10-22.md", "# 2026-10-22\n\nText\n");
            await data.State!.Refresh();
        }

        await OpenPageAsync(cut, open);
        await ShowsAsync(cut, -1, panel);
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(button)), Wait);
        await SettledAsync(cut);
        if (dialog == "appointment")
        {
            await StaleClick.ChangeAsync(cut, button, new ChangeEventArgs { Value = true });
        }
        else
        {
            await ClickAsync(cut, button);
        }

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[role=dialog]")), Wait);
        await MouseUp(cut, 3);
        await SettledAsync(cut);

        Assert.Single(cut.FindAll("[role=dialog]"));
        Assert.Single(cut.FindAll(panel));
        await StaleClick.ClickAsync(cut, "[role=dialog] button.cancel");
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[role=dialog]")), Wait);
        await MouseUp(cut, 3);
        await ShowsAsync(cut, -1, "Beta");
    }

    // AC-8: the title typed for an appointment's note is back after both steps.
    [Fact]
    public async Task Appointment_KeepsTheTypedTitle()
    {
        WriteEverything();
        // The meeting has its note already, so the page asks for the new one's title.
        data.WriteNote("Meetings", "# Meetings\n");
        data.WriteFile("Meetings/Sync.md", "# Sync\n");
        data.WriteFile("Meetings/Sync/2026-10-29.md", "# Sync 2026-10-29\n");
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenAsync("Alpha");
        await OpenPageAsync(cut, "button.appointment-item");
        await ShowsAsync(cut, -1, ".appointment-page");
        await ClickAsync(cut, "button.create-note-link");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("input.create-note-title")), Wait);
        await StaleClick.InputAsync(cut, "input.create-note-title", Typed("Weekly"));
        await OpenNote(cut, js, "Beta");

        await BackAndForwardAgain(cut, ".appointment-page", () =>
            Assert.Equal("Weekly", cut.Find("input.create-note-title").GetAttribute("value")));
    }

    // A page whose first load a test ends.
    private sealed class HeldPage : PageComponent
    {
        private bool loaded;

        protected override bool PageLoaded => loaded;

        public void Finish()
        {
            loaded = true;
            StateHasChanged();
        }
    }

    // A journal whose reads, its first one included, the test sees.
    private sealed class ReadJournal : JournalPanel
    {
        public ReadJournal() => ReadBatchAsync = Read;

        public static Func<Journal, Task<IReadOnlyList<JournalDay>>> Read { get; set; } = journal => Task.Run(journal.ReadBatch);
    }

    private static ChangeEventArgs Typed(string text) => new ChangeEventArgs { Value = text };

    private string PathOf(string name) => Path.Combine(data.Root, name + ".md");

    // From the note opened over the page: Back shows it as check says, and so does Forward from the entry before.
    private async Task BackAndForwardAgain(IRenderedComponent<Main> cut, string panel, Action check)
    {
        await StepAsync(cut, Back, -1, panel);
        cut.WaitForAssertion(check, Wait);
        await StepAsync(cut, Back, -1, "Alpha");
        await StepAsync(cut, Forward, -1, panel);
        cut.WaitForAssertion(check, Wait);
    }

    private async Task WriteAndRefresh(string name, string text)
    {
        data.WriteFile(name + ".md", text);
        await data.State!.Refresh();
        await data.State!.ReloadsSettled().WaitAsync(Wait);
    }

    // A step or a button that shows something else; waits until it shows.
    private async Task StepAsync(IRenderedComponent<Main> cut, string selector, int pane, string what)
    {
        await ClickAsync(cut, () => InPane(cut, selector));
        await ShowsAsync(cut, pane, what);
    }

    // As StepAsync; what shows is scrolled to Place, exactly once.
    private async Task StepScrolled(IRenderedComponent<Main> cut, string selector, int pane, string what)
    {
        int before = data.RegionScrolls().Count(t => t == Place);
        Task scrolled = data.RegionScrolledTo(Place);
        await StepAsync(cut, selector, pane, what);
        await scrolled.WaitAsync(Wait);
        await SettledAsync(cut);
        Assert.Equal(before + 1, data.RegionScrolls().Count(t => t == Place));
    }

    // The active pane's own button, when the selector is in both panes.
    private static IElement InPane(IRenderedComponent<Main> cut, string selector) =>
        cut.FindAll(".note-pane.active " + selector).FirstOrDefault() ?? cut.Find(selector);

    // Waits until the pane (-1: the single one) shows the page (a selector) or the note and nothing in it loads.
    private async Task ShowsAsync(IRenderedComponent<Main> cut, int pane, string what)
    {
        cut.WaitForAssertion(Check, Wait);
        await SettledAsync(cut);
        cut.WaitForAssertion(Check, Wait);

        void Check()
        {
            IElement root = pane < 0 ? cut.Find("main") : Panes(cut)[pane];
            string[] shown = SplitPageTests.Pages.Select(p => (string)p[1]).Where(p => root.QuerySelector(p) is not null).ToArray();
            if (what[0] == '.')
            {
                // The notes of a tag chosen on the Tags page stand below its list.
                Assert.Equal([what], what == ".tags-panel" ? shown.Where(p => p != ".tag-panel") : shown);
            }
            else
            {
                Assert.Empty(shown);
                Assert.Equal(what, root.QuerySelector(".note-title")?.GetAttribute("title"));
            }

            // The Journal's last line stays "Loading…" while more days may come.
            Assert.DoesNotContain(
                root.QuerySelectorAll("*"),
                e => e.ChildElementCount == 0 && e.TextContent.Contains("Loading…", StringComparison.Ordinal) && e.Closest(".journal-panel") is null);
            Assert.All(cut.FindComponents<NoteEditor>(), e => Assert.True(e.Instance.IsReady));
        }
    }

    private static void AssertButtons(IRenderedComponent<Main> cut, bool back, bool forward) =>
        cut.WaitForAssertion(
            () => Assert.Equal((!back, !forward), (cut.Find(Back).HasAttribute("disabled"), cut.Find(Forward).HasAttribute("disabled"))), Wait);

    private async Task MouseUp(IRenderedComponent<Main> cut, long button)
    {
        await data.State!.ReloadsSettled().WaitAsync(Wait);
        await StaleClick.FireAsync(cut, ".layout", e => e.MouseUpAsync(new MouseEventArgs { Button = button }));
    }

    private static IReadOnlyList<IElement> Panes(IRenderedComponent<Main> cut) => cut.FindAll(".note-area.split > .note-pane");

    private static async Task ActivateAsync(IRenderedComponent<Main> cut, int pane)
    {
        await StaleClick.FireAsync(cut, () => cut.FindAll(".note-pane")[pane], e => e.PointerDownAsync(new PointerEventArgs()));
        cut.WaitForAssertion(() => Assert.Equal("true", Panes(cut)[pane].GetAttribute("aria-current")), Wait);
    }

    private async Task SettledAsync(IRenderedComponent<Main> cut)
    {
        await data.State!.ReloadsSettled().WaitAsync(Wait);
        await cut.InvokeAsync(() => { });
    }

    // Starts the app on the note, with every other note the tests step through.
    private async Task<(IRenderedComponent<Main> Cut, EditorJs Js)> OpenAsync(string name)
    {
        foreach (string note in new[] { "Alpha", "Beta", "Gamma", "Delta" }.Where(n => !File.Exists(PathOf(n))))
        {
            data.WriteNote(note, $"# {note}\n");
        }

        EditorJs js = new EditorJs(data.Bunit);
        js.SetHeadings("[]");
        data.Bunit.JSInterop.SetupVoid("ContextJournal.watch", _ => true).SetVoidResult();
        data.Bunit.JSInterop.SetupVoid("ContextJournal.stop", _ => true).SetVoidResult();
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await OpenNote(cut, js, name);
        return (cut, js);
    }

    private async Task OpenShownAsync(IRenderedComponent<Main> cut, string what)
    {
        if (what[0] == '.')
        {
            await OpenPageAsync(cut, "button.todos-open");
        }
        else
        {
            await NoteOpener.OpenAsync(cut, what);
        }
    }

    private async Task OpenNote(IRenderedComponent<Main> cut, EditorJs js, string name)
    {
        await SettledAsync(cut);
        await NoteOpener.OpenAsync(cut, name);
        cut.WaitForAssertion(() => Assert.Equal(name, js.MountedName()), Wait);
        int pane = Panes(cut).ToList().FindIndex(p => p.ClassList.Contains("active"));
        await ShowsAsync(cut, pane, name);
    }

    private async Task SplitAsync(IRenderedComponent<Main> cut, EditorJs js, string name)
    {
        await SettledAsync(cut);
        await StaleClick.ClickAsync(cut, ".top-bar button.split-open");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".switcher-input")), Wait);
        await StaleClick.InputAsync(cut, ".switcher-input", Typed(name));
        await StaleClick.KeyDownAsync(cut, ".switcher-input", new KeyboardEventArgs { Key = "Enter" });
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".note-pane").Count), Wait);
        cut.WaitForAssertion(() => Assert.Equal(name, js.MountedName()), Wait);
        await ShowsAsync(cut, 1, name);
    }

    // As SplitPageTests.OpenPageAsync: a palette line, a button, or (question) its row in the Decisions view.
    private async Task OpenPageAsync(IRenderedComponent<Main> cut, string open)
    {
        await SettledAsync(cut);
        if (open == "question")
        {
            await ClickAsync(cut, "button.decisions-open");
            cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".question-rows .decision-number button")), Wait);
            await SettledAsync(cut);
            await ClickAsync(cut, ".question-rows .decision-number button");
        }
        else if (open[0] == '/')
        {
            await StaleClick.KeyDownAsync(cut, ".layout", new KeyboardEventArgs { Key = "K", CtrlKey = true });
            await StaleClick.InputAsync(cut, ".palette-input", Typed(open));
            await StaleClick.KeyDownAsync(cut, ".palette-input", new KeyboardEventArgs { Key = "Enter" });
        }
        else
        {
            if (open.StartsWith("button.on-this-day", StringComparison.Ordinal) && cut.FindAll(open).Count == 0)
            {
                await StaleClick.ClickAsync(cut, "button.on-this-day-open");
            }

            cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(open)), Wait);
            await ClickAsync(cut, open);
        }
    }

    private Task ClickAsync(IRenderedComponent<Main> cut, string selector) => ClickAsync(cut, () => cut.Find(selector));

    // As the web view sends a click: pointerdown (it activates a pane), then click.
    private async Task ClickAsync(IRenderedComponent<Main> cut, Func<IElement> find)
    {
        await data.State!.ReloadsSettled().WaitAsync(Wait);
        if (find().Closest(".note-pane") is not null)
        {
            await StaleClick.FireAsync(cut, find, e => e.PointerDownAsync(new PointerEventArgs()));
        }

        await StaleClick.FireAsync(cut, find, e => e.ClickAsync(new MouseEventArgs()));
    }

    // Content for every page, as in SplitPageTests.
    private void WriteEverything()
    {
        data.WriteDecisionFolder();
        data.WriteNote("Anna", $"# Anna\n#work\n{DesktopFixture.DecisionFolderLine}\n\n!d ab12-7 ship it\n");
        data.WriteNote("Ask", $"# Ask\n#work\n{DesktopFixture.DecisionFolderLine}\n\n?d ab12-9 Which question?\n\n- SQLite\n- Postgres\n");
        data.WriteNote("Gamma", "# Gamma\n\nrole:: writer\nreview:2026-10-01\n\n## Part\n");
        data.WriteNote("Budget", "# Budget\n\nthe forecast\n");
        data.WriteNote("Terms", "# Terms\n\nKPI:: a number\nOKR:: a goal\n");
        foreach (string day in new[] { "2026-09-29", "2026-07-29", "2026-04-29", "2025-10-29", "2024-10-29", "2023-10-29", "2022-10-29" })
        {
            data.WriteNote(day, $"# {day}\n");
        }

        data.WriteCalendar("work.ics", DesktopFixture.Calendar(
            DesktopFixture.Event("Sync", "20261029T110000", "20261029T113000").Replace(
                "END:VEVENT", "ATTENDEE;CN=Anna:mailto:anna@x.org\r\nEND:VEVENT", StringComparison.Ordinal),
            DesktopFixture.Event("Lunch", "20261029T120000", "20261029T123000")));
    }
}
