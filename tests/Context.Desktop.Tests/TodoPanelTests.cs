using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace Context.Tests;

public sealed class TodoPanelTests : IDisposable
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);

    private readonly DesktopFixture data = new();

    private IRenderedComponent<StatusBarView>? bar;

    // 455: feedback goes to the status bar, which Main renders; tests render the bar next to the panel.
    private IRenderedComponent<StatusBarView> Bar => bar ??= data.Bunit.Render<StatusBarView>();

    public void Dispose() => data.Dispose();

    // AC-3 / 080: every todo in TodoStore.List order as "<yyyy-MM-dd> <text>" with the date class, no number.
    [Fact]
    public async Task Render_Todos_InListOrderWithDateClasses()
    {
        data.AddTodo("Later one", DesktopFixture.Today.AddDays(5));
        data.AddTodo("Due\ntoday", DesktopFixture.Today);
        data.AddTodo("Overdue", DesktopFixture.Today.AddDays(-2));

        IRenderedComponent<TodoPanel> cut = await data.RenderAsync<TodoPanel>();

        IReadOnlyList<IElement> items = cut.FindAll("li.todo");
        Assert.Equal(
            ["2026-10-27 Overdue", "2026-10-29 Due today", "2026-11-03 Later one"],
            items.Select(Line).ToArray());
        Assert.Equal(
            ["overdue", "today", "later"],
            items.Select(i => i.QuerySelector(".date")!.ClassList.Single(c => c != "date")).ToArray());
        Assert.Equal("Due today", items[1].QuerySelector(".text")!.GetAttribute("title"));
        Assert.Empty(cut.FindAll(".number"));
    }

    // AC-3: the empty state.
    [Fact]
    public async Task Render_NoTodos_EmptyLine()
    {
        IRenderedComponent<TodoPanel> cut = await data.RenderAsync<TodoPanel>();

        IElement line = cut.Find("p");
        Assert.Equal("No todos yet", line.TextContent);
        Assert.True(line.ClassList.Contains("grey"));
        Assert.Empty(cut.FindAll("li"));
    }

    // AC-3: a bad file shows the red line.
    [Fact]
    public async Task Render_BadFile_RedLine()
    {
        data.WriteFile(TodoStore.FileName, "[ {");

        IRenderedComponent<TodoPanel> cut = await data.RenderAsync<TodoPanel>();

        IElement line = cut.Find("p");
        Assert.Equal("Can't read todos.json", line.TextContent);
        Assert.True(line.ClassList.Contains("red"));
    }

    // AC-5: hostile todo text is encoded text with control chars shown as U+FFFD.
    [Fact]
    public async Task Render_HostileText_Encoded()
    {
        data.AddTodo("<script>alert(1)</script> <img src=x onerror=alert(1)> \u0001", DesktopFixture.Today);

        IRenderedComponent<TodoPanel> cut = await data.RenderAsync<TodoPanel>();

        Assert.Empty(cut.FindAll("script"));
        Assert.Empty(cut.FindAll("img"));
        Assert.Equal(
            "<script>alert(1)</script> <img src=x onerror=alert(1)> �",
            cut.Find(".text").TextContent);
    }

    // AC-6 / 080: every todo is a line with an unchecked checkbox, named by its text; no id shows.
    [Fact]
    public async Task Render_Todos_CheckboxLines()
    {
        data.AddTodo("First", DesktopFixture.Today);
        data.AddTodo("Second", DesktopFixture.Today.AddDays(1));

        IRenderedComponent<TodoPanel> cut = await data.RenderAsync<TodoPanel>();

        IReadOnlyList<IElement> boxes = cut.FindAll("li.todo .todo-line input[type=checkbox]");
        Assert.Equal(2, boxes.Count);
        Assert.All(boxes, b => Assert.False(b.HasAttribute("checked")));
        Assert.All(boxes, b => Assert.False(b.HasAttribute("disabled")));
        Assert.Equal(["First", "Second"], boxes.Select(b => b.GetAttribute("aria-label")!).ToArray());
        Assert.Equal(
            ["First 2026-10-29", "Second 2026-10-30"],
            cut.FindAll("li.todo .todo-line").Select(l => System.Text.RegularExpressions.Regex.Replace(l.TextContent, "\\s+", " ").Trim()).ToArray());
        // 657: each stored row has its Start button, outside the line.
        Assert.Equal(["Start", "Start"], cut.FindAll(".todo-list button").Select(b => b.TextContent).ToArray());
        Assert.All(cut.FindAll(".todo-list button"), b => Assert.True(b.ClassList.Contains("todo-start"), b.OuterHtml));
        Assert.Empty(cut.FindAll(".todo-list .todo-line button"));
        Assert.Empty(cut.FindAll("[role=dialog]"));
        foreach (TodoItem todo in data.Todos!.List())
        {
            Assert.DoesNotContain(todo.Id.ToString(), cut.Markup, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(todo.Id.ToString("N"), cut.Markup, StringComparison.OrdinalIgnoreCase);
        }
    }

    // AC-6, 1077 AC-6: one tick removes the second todo without a dialog and shows "Done: <text>" in the accent colour;
    // the ticked box shows ticked and every control is disabled meanwhile.
    [Fact]
    public async Task Tick_RemovesTodoAndShowsResult()
    {
        IRenderedComponent<TodoPanel> cut = await ThreeTodos();
        using ManualResetEventSlim release = new ManualResetEventSlim();
        data.Actions!.BeforeWrite = () => release.Wait(TimeSpan.FromSeconds(10));

        Task tick = StaleClick.FireAsync(cut, () => Box(cut, 1), e => e.ChangeAsync(new ChangeEventArgs { Value = true }));

        cut.WaitForAssertion(() =>
        {
            Assert.Empty(cut.FindAll("[role=dialog]"));
            Assert.Equal(3, cut.FindAll(".todo-list input").Count);
            Assert.All(cut.FindAll(".todo-list input"), b => Assert.True(b.HasAttribute("disabled"), b.OuterHtml));
            Assert.Equal([false, true, false], cut.FindAll(".todo-list input").Select(b => b.HasAttribute("checked")).ToArray());
            Assert.Equal(5, cut.FindAll(".todo-entry input, .todo-entry button").Count);
            Assert.All(cut.FindAll(".todo-entry input, .todo-entry button"), b => Assert.True(b.HasAttribute("disabled"), b.OuterHtml));
        }, Wait);
        release.Set();
        await tick;

        Bar.WaitForAssertion(() =>
        {
            IElement result = Bar.Find(".main-status");
            Assert.Equal("Done: Second todo", result.TextContent);
            Assert.True(result.ClassList.Contains("accent"));
            Assert.Equal("status", result.GetAttribute("role"));
        }, Wait);
        cut.WaitForAssertion(() =>
        {
            Assert.Empty(cut.FindAll("[role=dialog]"));
            Assert.Equal(["First todo", "Third todo"], cut.FindAll("li.todo .text").Select(t => t.TextContent).ToArray());
            Assert.All(cut.FindAll(".todo-list input, .todo-entry input, .todo-entry button"), b => Assert.False(b.HasAttribute("disabled")));
            Assert.All(cut.FindAll(".todo-list input"), b => Assert.False(b.HasAttribute("checked")));
        }, Wait);
        Assert.Equal(["First todo", "Third todo"], data.Todos!.List().Select(t => t.Text).ToArray());
    }

    // AC-2 through the panel: a sooner todo added since render doesn't change which todo goes.
    [Fact]
    public async Task Tick_ListChangedSinceRender_RemovesTheTickedTodo()
    {
        IRenderedComponent<TodoPanel> cut = await ThreeTodos();
        data.AddTodo("Sooner", DesktopFixture.Today.AddDays(-1));

        await StaleClick.FireAsync(cut, () => Box(cut, 1), e => e.ChangeAsync(new ChangeEventArgs { Value = true }));

        Bar.WaitForAssertion(() => Assert.Equal("Done: Second todo", data.StatusBar.Text), Wait);
        Assert.Equal(["Sooner", "First todo", "Third todo"], data.Todos!.List().Select(t => t.Text).ToArray());
    }

    // AC-2 through the panel: a todo removed elsewhere since render shows the fixed red text and deletes nothing.
    [Fact]
    public async Task Tick_TodoGone_RedFixedText()
    {
        IRenderedComponent<TodoPanel> cut = await ThreeTodos();
        new TodoStore(data.Root).Complete(data.Todos!.List()[1]);
        SortedDictionary<string, string> files = Files();

        await StaleClick.FireAsync(cut, () => Box(cut, 1), e => e.ChangeAsync(new ChangeEventArgs { Value = true }));

        Bar.WaitForAssertion(() =>
        {
            IElement result = Bar.Find(".main-status");
            Assert.Equal("The todo list changed. Nothing was done.", result.TextContent);
            Assert.True(result.ClassList.Contains("red"));
        }, Wait);
        Assert.Equal(files, Files());
    }

    // 940 AC-3 through the panel: a todo whose text was changed elsewhere (same id) since render shows the fixed red
    // text, writes nothing and the edited todo stays.
    [Fact]
    public async Task Tick_TodoEditedSinceRender_RedFixedText()
    {
        IRenderedComponent<TodoPanel> cut = await ThreeTodos();
        string path = Path.Combine(data.Root, TodoStore.FileName);
        string json = File.ReadAllText(path);
        Assert.Contains("\"Second todo\"", json, StringComparison.Ordinal);
        File.WriteAllText(path, json.Replace("\"Second todo\"", "\"Second todo, edited\"", StringComparison.Ordinal));
        SortedDictionary<string, string> files = Files();

        await StaleClick.FireAsync(cut, () => Box(cut, 1), e => e.ChangeAsync(new ChangeEventArgs { Value = true }));

        Bar.WaitForAssertion(() =>
        {
            IElement result = Bar.Find(".main-status");
            Assert.Equal(DesktopActions.TodosChangedText, result.TextContent);
            Assert.True(result.ClassList.Contains("red"));
        }, Wait);
        Assert.Equal(files, Files());
        Assert.Contains("Second todo, edited", data.Todos!.List().Select(t => t.Text));
    }

    // 159 AC-8: each mention is a typed button showing the raw text, between plain-text spans; the text still reads
    // as before and the full text stays in the title.
    [Fact]
    public async Task Render_Mentions_ButtonsBetweenPlainSpans()
    {
        data.AddTodo("Call @[ Anna ] and @[Bob] about `@[Carl]`", DesktopFixture.Today);
        data.AddTodo("No mention here", DesktopFixture.Today.AddDays(1));
        await data.RefreshAsync();

        IRenderedComponent<TodoPanel> cut = data.Bunit.Render<TodoPanel>();

        IElement text = cut.Find("li.todo:nth-child(1) .text");
        Assert.Equal(
            ["SPAN:Call ", "BUTTON:@[ Anna ]", "SPAN: and ", "BUTTON:@[Bob]", "SPAN: about `@[Carl]`"],
            text.Children.Select(c => c.TagName + ":" + c.TextContent).ToArray());
        Assert.Equal("Call @[ Anna ] and @[Bob] about `@[Carl]`", text.TextContent);
        Assert.Equal("Call @[ Anna ] and @[Bob] about `@[Carl]`", text.GetAttribute("title"));
        Assert.All(cut.FindAll("button.mention"), b => Assert.Equal("button", b.GetAttribute("type")));
        Assert.Equal(["@[ Anna ]", "@[Bob]"], cut.FindAll("button.mention").Select(b => b.GetAttribute("title")!).ToArray());
        Assert.NotNull(cut.Find("li.todo:nth-child(1) .todo-line button.mention"));

        // A todo without a mention renders as before: one text span, no button.
        IElement plain = cut.Find("li.todo:nth-child(2) .text");
        Assert.Empty(plain.Children);
        Assert.Equal("No mention here", plain.TextContent);
        Assert.Empty(cut.FindAll("li.todo:nth-child(2) .todo-line button"));
        IElement start = Assert.Single(cut.FindAll("li.todo:nth-child(2) button"));
        Assert.True(start.ClassList.Contains("todo-start"), start.OuterHtml);
    }

    // 159 AC-8: clicking a mention calls OnPerson with the normalized name; the checkbox stays unticked, no dialog
    // opens and nothing is written.
    [Fact]
    public async Task Mention_Click_CallsOnPerson_NoTickNoDialog()
    {
        data.AddTodo("Call @[ anna   Schmidt ] now", DesktopFixture.Today);
        await data.RefreshAsync();
        List<string> people = [];
        IRenderedComponent<TodoPanel> cut = data.Bunit.Render<TodoPanel>(p => p
            .Add(c => c.OnPerson, (string name) => people.Add(name)));
        SortedDictionary<string, string> files = Files();

        await StaleClick.ClickAsync(cut, "button.mention");

        Assert.Equal(["anna Schmidt"], people);
        Assert.False(Box(cut, 0).HasAttribute("checked"));
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Equal(files, Files());
        Assert.Contains("onclick:stopPropagation", SourceOf("TodoPanel.razor"), StringComparison.Ordinal);
    }

    // 159 AC-8: hostile text in a mentioning todo is still text; the button carries only the raw mention.
    [Fact]
    public async Task Mention_HostileText_Encoded()
    {
        data.AddTodo("<img src=x onerror=alert(1)> @[Anna] \u0001", DesktopFixture.Today);
        await data.RefreshAsync();

        IRenderedComponent<TodoPanel> cut = data.Bunit.Render<TodoPanel>();

        Assert.Empty(cut.FindAll("img"));
        Assert.Equal("<img src=x onerror=alert(1)> @[Anna] �", cut.Find(".text").TextContent);
        Assert.Equal("@[Anna]", cut.Find("button.mention").TextContent);
    }

    // 159 AC-8: done todos are not shown in the list.
    [Fact]
    public async Task Render_DoneTodos_NotShown()
    {
        data.AddTodo("Open @[Anna]", DesktopFixture.Today);
        data.AddTodo("Done @[Anna]", DesktopFixture.Today);
        TodoStore store = new TodoStore(data.Root);
        store.Complete(store.List().Single(t => t.Text == "Done @[Anna]"));

        IRenderedComponent<TodoPanel> cut = await data.RenderAsync<TodoPanel>();

        Assert.Equal(["Open @[Anna]"], cut.FindAll("li.todo .text").Select(t => t.TextContent).ToArray());
    }

    private static string SourceOf(string file) => File.ReadAllText(Path.Combine(RepoFiles.Root(), "src", "Context.Desktop", file));

    private static IElement Box(IRenderedComponent<TodoPanel> cut, int index) =>
        cut.FindAll("li.todo input[type=checkbox]")[index];

    private async Task<IRenderedComponent<TodoPanel>> ThreeTodos()
    {
        data.AddTodo("First todo", DesktopFixture.Today);
        data.AddTodo("Second todo", DesktopFixture.Today.AddDays(1));
        data.AddTodo("Third todo", DesktopFixture.Today.AddDays(2));
        return await data.RenderAsync<TodoPanel>();
    }

    private SortedDictionary<string, string> Files() => FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName);

    // 590: a row as "<date> [<time>] <text>"; the row draws the text first, so the parts are picked in this order.
    private static string Line(IElement item) =>
        string.Join(" ", new[] { ".date", ".time", ".text" }.Select(item.QuerySelector).OfType<IElement>().Select(e => e.TextContent));

    // 201 ----------------------------------------------------------------------------------------

    private void WriteNoteInPast(string name, string text)
    {
        data.WriteNote(name, text);
        File.SetLastWriteTimeUtc(Path.Combine(data.Root, name + ".md"), new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc));
    }

    // 201 AC-5, AC-4: note todos merge into the list with their date class (none when undated), the text with
    // mention buttons and a typed note button carrying the full name.
    [Fact]
    public async Task Render_NoteTodos_MergedWithNoteButtons()
    {
        data.AddTodo("Stored today", DesktopFixture.Today);
        WriteNoteInPast("Meeting", "- GLATER call @[Anna] due:2026-10-29\n- GLATER undated\n- GLATER late due:2026-10-01\n");
        WriteNoteInPast("Projects", "# Projects\n");
        Directory.CreateDirectory(Path.Combine(data.Root, "Projects"));
        WriteNoteInPast(Path.Combine("Projects", "Big plan"), "- GLATER later due:2026-12-01\n");

        IRenderedComponent<TodoPanel> cut = await data.RenderAsync<TodoPanel>();

        IReadOnlyList<IElement> items = cut.FindAll("li.todo");
        Assert.Equal(
            ["late", "Stored today", "call @[Anna]", "later", "undated"],
            items.Select(i => i.QuerySelector(".text")!.TextContent).ToArray());
        Assert.Equal(
            ["overdue", "today", "today", "later", "none"],
            items.Select(i => i.QuerySelector(".date")?.ClassList.Single(c => c != "date") ?? "none").ToArray());
        Assert.Equal(
            ["Meeting", "Meeting", "Projects/Big plan", "Meeting"],
            cut.FindAll("button.todo-note").Select(b => b.TextContent).ToArray());
        Assert.All(cut.FindAll("button.todo-note"), b => Assert.Equal("button", b.GetAttribute("type")));
        Assert.All(cut.FindAll("button.todo-note"), b => Assert.Equal(b.TextContent, b.GetAttribute("title")));
        Assert.Empty(items[1].QuerySelectorAll("button.todo-note"));
        Assert.Equal("Anna", cut.Find("li.todo:nth-child(3) button.mention").TextContent.Trim('@', '[', ']'));
        Assert.Empty(cut.FindAll("p.grey"));
    }

    // 201 AC-5: "No todos yet" only when both lists are empty.
    [Fact]
    public async Task Render_OnlyNoteTodos_NoEmptyLine()
    {
        WriteNoteInPast("Meeting", "- GLATER call Anna\n");

        IRenderedComponent<TodoPanel> cut = await data.RenderAsync<TodoPanel>();

        Assert.Single(cut.FindAll("li.todo"));
        Assert.DoesNotContain("No todos yet", cut.Markup, StringComparison.Ordinal);
    }

    // 329 AC-2: a note's "- LATER" checkbox is no row; its "- GLATER" todo is the only one.
    [Fact]
    public async Task Render_CheckboxAndTodo_OnlyTheTodoRow()
    {
        WriteNoteInPast("Meeting", "- LATER a checkbox\n- GLATER b todo\n");

        IRenderedComponent<TodoPanel> cut = await data.RenderAsync<TodoPanel>();

        Assert.Contains("b todo", Assert.Single(cut.FindAll("li.todo")).TextContent, StringComparison.Ordinal);
        Assert.DoesNotContain("a checkbox", cut.Markup, StringComparison.Ordinal);
    }

    // 201 AC-5: the note button calls OnOpen with the full name; no tick, no dialog, nothing written.
    [Fact]
    public async Task NoteButton_Click_CallsOnOpen_NoTick()
    {
        WriteNoteInPast("Meeting", "- GLATER call Anna\n");
        await data.RefreshAsync();
        List<string> opened = [];
        IRenderedComponent<TodoPanel> cut = data.Bunit.Render<TodoPanel>(p => p
            .Add(c => c.OnOpen, (string name) => opened.Add(name)));
        SortedDictionary<string, string> files = Files();

        await StaleClick.ClickAsync(cut, "button.todo-note");

        Assert.Equal(["Meeting"], opened);
        Assert.False(Box(cut, 0).HasAttribute("checked"));
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Equal(files, Files());
    }

    // 201 AC-6, 1077 AC-6: one tick writes GDONE without a dialog and the todo is gone.
    [Fact]
    public async Task TickNoteTodo_WritesX_ShowsDone_AndRemoves()
    {
        string path = Path.Combine(data.Root, "Meeting.md");
        Directory.CreateDirectory(data.Root);
        File.WriteAllBytes(path, [0xEF, 0xBB, 0xBF, .. System.Text.Encoding.UTF8.GetBytes("a\r\n- GLATER call Anna\r\nb\r\n")]);
        File.SetLastWriteTimeUtc(path, new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc));
        data.AddTodo("Stored", DesktopFixture.Today);
        IRenderedComponent<TodoPanel> cut = await data.RenderAsync<TodoPanel>();

        await StaleClick.FireAsync(cut, () => Box(cut, 1), e => e.ChangeAsync(new ChangeEventArgs { Value = true }));

        Bar.WaitForAssertion(() =>
        {
            IElement result = Bar.Find(".main-status");
            Assert.Equal("Done: call Anna", result.TextContent);
            Assert.True(result.ClassList.Contains("accent"));
        }, Wait);
        cut.WaitForAssertion(() =>
        {
            Assert.Empty(cut.FindAll("[role=dialog]"));
            Assert.Equal(["Stored"], cut.FindAll("li.todo .text").Select(t => t.TextContent).ToArray());
        }, Wait);
        Assert.Equal(
            [0xEF, 0xBB, 0xBF, .. System.Text.Encoding.UTF8.GetBytes("a\r\n- GDONE call Anna\r\nb\r\n")],
            File.ReadAllBytes(path));
        Assert.Equal(["Stored"], data.Todos!.List().Select(t => t.Text).ToArray());
    }

    // 201 AC-7: a changed line or a gone note shows the red fixed text and writes nothing.
    [Theory]
    [InlineData("changed", "The todo's line in Meeting changed. Open the note and tick it there.")]
    [InlineData("gone", "Meeting no longer exists. Nothing was done.")]
    public async Task TickNoteTodo_ChangedOrGone_RedText(string how, string text)
    {
        WriteNoteInPast("Meeting", "- GLATER call Anna\n");
        IRenderedComponent<TodoPanel> cut = await data.RenderAsync<TodoPanel>();
        string path = Path.Combine(data.Root, "Meeting.md");
        if (how == "gone")
        {
            File.Delete(path);
        }
        else
        {
            File.WriteAllText(path, "- GLATER call Anna today\n");
        }

        SortedDictionary<string, string> files = Files();

        await StaleClick.FireAsync(cut, () => Box(cut, 0), e => e.ChangeAsync(new ChangeEventArgs { Value = true }));

        Bar.WaitForAssertion(() =>
        {
            IElement result = Bar.Find(".main-status");
            Assert.Equal(text, result.TextContent);
            Assert.True(result.ClassList.Contains("red"));
            Assert.Equal("status", result.GetAttribute("role"));
        }, Wait);
        Assert.Equal(files, Files());
    }

    // 201 AC-9: a bad context.db shows the red line while the todos.json todos still show.
    [Fact]
    public async Task Render_BadDb_RedLine_StoredTodosStay()
    {
        WriteNoteInPast("Meeting", "- GLATER call Anna\n");
        data.AddTodo("Stored", DesktopFixture.Today);
        data.WriteFile(TagIndex.FileName, "not a database at all, not at all, really not");

        IRenderedComponent<TodoPanel> cut = await data.RenderAsync<TodoPanel>();

        IElement line = cut.Find("p.red");
        Assert.Equal("Can't read the note todos.", line.TextContent);
        Assert.Equal(["Stored"], cut.FindAll("li.todo .text").Select(t => t.TextContent).ToArray());
        Assert.DoesNotContain("No todos yet", cut.Markup, StringComparison.Ordinal);
    }

    // 201 AC-9: a bad todos.json shows its red line while the note todos still show.
    [Fact]
    public async Task Render_BadTodosJson_NoteTodosStay()
    {
        WriteNoteInPast("Meeting", "- GLATER call Anna\n");
        data.WriteFile(TodoStore.FileName, "[ {");

        IRenderedComponent<TodoPanel> cut = await data.RenderAsync<TodoPanel>();

        Assert.Equal("Can't read todos.json", cut.Find("p.red").TextContent);
        Assert.Equal(["call Anna"], cut.FindAll("li.todo .text").Select(t => t.TextContent).ToArray());
        Assert.Single(cut.FindAll("button.todo-note"));
    }

    // 201 AC-9: with sensitive notes set up, a plain note's todo lists and ticks; the key store is never asked.
    [Fact]
    public async Task SensitiveSetUp_TickPlainNoteTodo_NoKeyStoreCall()
    {
        data.Keys = FakeKeyStore.Ready();
        data.WriteSensitive("Secret", "- GLATER secret todo\n");
        WriteNoteInPast("Meeting", "- GLATER call Anna\n");
        IRenderedComponent<TodoPanel> cut = await data.RenderAsync<TodoPanel>();
        Assert.Equal(["call Anna"], cut.FindAll("li.todo .text").Select(t => t.TextContent).ToArray());

        await StaleClick.FireAsync(cut, () => Box(cut, 0), e => e.ChangeAsync(new ChangeEventArgs { Value = true }));

        Bar.WaitForAssertion(() =>
        {
            Assert.Equal("Done: call Anna", data.StatusBar.Text);
        }, Wait);
        cut.WaitForAssertion(() =>
        {
            Assert.Empty(cut.FindAll("li.todo"));
        }, Wait);
        Assert.Equal("- GDONE call Anna\n", File.ReadAllText(Path.Combine(data.Root, "Meeting.md")));
        Assert.Equal(0, data.Keys.Agrees);
    }

    // 201 AC-5: hostile note names and texts are encoded text.
    [Fact]
    public async Task Render_NoteTodo_HostileTextEncoded()
    {
        WriteNoteInPast("R&D", "- GLATER <img src=x onerror=alert(1)> \u0001\n");

        IRenderedComponent<TodoPanel> cut = await data.RenderAsync<TodoPanel>();

        Assert.Empty(cut.FindAll("img"));
        Assert.Equal("<img src=x onerror=alert(1)> \uFFFD", cut.Find(".text").TextContent);
        Assert.Equal("R&D", cut.Find("button.todo-note").TextContent);
    }

    // 243 ----------------------------------------------------------------------------------------

    // 243 AC-2: open waiting-for todos (stored and in notes) leave the todo list and show in their own group below it,
    // in the same order, each row built like a todo row.
    [Fact]
    public async Task Render_WaitingFor_OwnGroupBelowTheList()
    {
        data.AddTodo("Plain", DesktopFixture.Today);
        data.AddTodo("waiting: @[Anna] slides", DesktopFixture.Today.AddDays(-1));
        data.AddTodo("Waiting:@[Bob] contract", DesktopFixture.Today.AddDays(2), time: new TimeOnly(9, 30));
        WriteNoteInPast("Meeting", "- GLATER waiting: @[Cleo] notes due:2026-10-30\n- GLATER plain note todo\n");

        IRenderedComponent<TodoPanel> cut = await data.RenderAsync<TodoPanel>();

        Assert.Equal(
            ["Plain", "plain note todo"],
            cut.FindAll("ul.todo-list li.todo .text").Select(t => t.TextContent).ToArray());
        IElement group = cut.Find("section.waiting-for");
        Assert.Equal("Waiting for", group.GetAttribute("aria-label"));
        Assert.Equal("Waiting for", group.QuerySelector("h3")!.TextContent);
        IReadOnlyList<IElement> rows = cut.FindAll("section.waiting-for ul.waiting-list li.todo");
        Assert.Equal(
            ["waiting: @[Anna] slides 2026-10-28", "waiting: @[Cleo] notes 2026-10-30", "Waiting:@[Bob] contract 2026-10-31 09:30"],
            rows.Select(r => string.Join(" ", r.QuerySelectorAll(".date, .time, .text").Select(e => e.TextContent))).ToArray());
        Assert.All(rows, r => Assert.Single(r.QuerySelectorAll("input[type=checkbox].done")));
        Assert.Equal("Cleo", rows[1].QuerySelector("button.mention")!.TextContent.Trim('@', '[', ']'));
        Assert.Equal("Meeting", rows[1].QuerySelector("button.todo-note")!.TextContent);
        Assert.Empty(rows[0].QuerySelectorAll("button.todo-note"));
        Assert.Contains("overdue", rows[0].QuerySelector(".date")!.ClassList);
        // The group comes after the list in the panel.
        string markup = cut.Markup;
        Assert.True(markup.IndexOf("todo-list", StringComparison.Ordinal) < markup.IndexOf("waiting-for", StringComparison.Ordinal));
        Assert.Empty(cut.FindAll("p.grey"));
    }

    // 243 AC-2: the group's heading is styled like the sidebar's h2 and the group is set off by a line, in theme colours.
    [Fact]
    public void AppCss_WaitingForGroup_HeadingAndLine()
    {
        string css = File.ReadAllText(Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "wwwroot", "app.css"));

        string heading = Block(css, ".todos .waiting-for h3 {");
        Assert.Contains("color: var(--grey);", heading, StringComparison.Ordinal);
        Assert.Contains("font-size: 13px;", heading, StringComparison.Ordinal);
        Assert.Contains("text-transform: uppercase;", heading, StringComparison.Ordinal);
        Assert.Contains("border-top: 1px solid var(--line);", Block(css, ".todos .waiting-for {"), StringComparison.Ordinal);
        Assert.DoesNotMatch(@"#[0-9a-fA-F]{3,8}\b|\b(rgb|rgba|hsl|hsla)\(", heading);
    }

    private static string Block(string css, string selector)
    {
        int at = css.IndexOf("\n" + selector, StringComparison.Ordinal);
        Assert.True(at >= 0, selector);
        return css[at..css.IndexOf('}', at)];
    }

    // 243 AC-2: no waiting-for todo, no group; only waiting-for todos: no todo list and no empty line.
    [Fact]
    public async Task Render_WaitingFor_ShownOnlyWithRows()
    {
        data.AddTodo("Plain", DesktopFixture.Today);
        data.AddTodo("waiting @[Anna] not a waiting-for todo", DesktopFixture.Today);
        IRenderedComponent<TodoPanel> cut = await data.RenderAsync<TodoPanel>();
        Assert.Empty(cut.FindAll("section.waiting-for"));
        Assert.Equal(2, cut.FindAll("ul.todo-list li.todo").Count);

        using DesktopFixture only = new DesktopFixture();
        only.AddTodo("waiting: @[Anna] slides", DesktopFixture.Today);
        IRenderedComponent<TodoPanel> waiting = await only.RenderAsync<TodoPanel>();
        Assert.Empty(waiting.FindAll("ul.todo-list"));
        Assert.Single(waiting.FindAll("ul.waiting-list li.todo"));
        Assert.DoesNotContain("No todos yet", waiting.Markup, StringComparison.Ordinal);
    }

    // 243 AC-3: ticking a stored waiting-for row completes it in todos.json.
    [Fact]
    public async Task TickWaiting_Stored_CompletesTodo()
    {
        data.AddTodo("Plain", DesktopFixture.Today);
        data.AddTodo("waiting: @[Anna] slides", DesktopFixture.Today);
        IRenderedComponent<TodoPanel> cut = await data.RenderAsync<TodoPanel>();

        await StaleClick.FireAsync(cut, () => cut.Find("ul.waiting-list input.done"), e => e.ChangeAsync(new ChangeEventArgs { Value = true }));

        Bar.WaitForAssertion(() =>
        {
            Assert.Equal("Done: waiting: @[Anna] slides", data.StatusBar.Text);
        }, Wait);
        cut.WaitForAssertion(() =>
        {
            Assert.Empty(cut.FindAll("section.waiting-for"));
        }, Wait);
        Assert.Equal(["Plain"], data.Todos!.List().Select(t => t.Text).ToArray());
        Assert.Equal(["waiting: @[Anna] slides"], data.Todos.ListDone().Select(t => t.Text).ToArray());
    }

    // 243 AC-3: ticking a note's waiting-for row turns its GLATER into GDONE.
    [Fact]
    public async Task TickWaiting_NoteTodo_WritesX()
    {
        WriteNoteInPast("Meeting", "- GLATER waiting: @[Cleo] notes\n");
        IRenderedComponent<TodoPanel> cut = await data.RenderAsync<TodoPanel>();

        await StaleClick.FireAsync(cut, () => cut.Find("ul.waiting-list input.done"), e => e.ChangeAsync(new ChangeEventArgs { Value = true }));

        Bar.WaitForAssertion(() =>
        {
            Assert.Equal("Done: waiting: @[Cleo] notes", data.StatusBar.Text);
        }, Wait);
        cut.WaitForAssertion(() =>
        {
            Assert.Empty(cut.FindAll("section.waiting-for"));
        }, Wait);
        Assert.Equal("- GDONE waiting: @[Cleo] notes\n", File.ReadAllText(Path.Combine(data.Root, "Meeting.md")));
    }

    // 287 AC-13: a tied todo shows its meeting's title in grey span.todo-meeting (full title in title) and keeps its due
    // date; only the todo whose occurrence was removed from the .ics shows "Meeting cancelled or moved".
    [Fact]
    public async Task Render_TiedTodo_MeetingMarkerAndHint()
    {
        data.WriteCalendar("meetings.ics", DesktopFixture.Calendar(MeetingCalendar.Sync("EXDATE:20261105T110000")));
        TodoStore store = MeetingCalendar.Store(data);
        store.Add("Untied", DesktopFixture.Today);
        store.Add("Bring budget", DesktopFixture.Today, null, null, MeetingCalendar.SyncLink());
        store.Add("Ask about Q4", DesktopFixture.Today.AddDays(2), null, null, MeetingCalendar.SyncLink(1));

        IRenderedComponent<TodoPanel> cut = await data.RenderAsync<TodoPanel>();
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("li.todo span.todo-meeting").Count), Wait);

        IReadOnlyList<IElement> items = cut.FindAll("li.todo");
        Assert.Equal(["Untied", "Bring budget", "Ask about Q4"], items.Select(i => i.QuerySelector(".text")!.TextContent).ToArray());
        Assert.Null(items[0].QuerySelector(".todo-meeting"));
        IElement marker = items[1].QuerySelector("span.todo-meeting")!;
        Assert.Equal("Sync", marker.TextContent);
        Assert.Equal("Sync", marker.GetAttribute("title"));
        Assert.Contains("grey", marker.ClassList);
        Assert.Contains("cut", marker.ClassList);
        Assert.Equal("2026-10-29", items[1].QuerySelector(".date")!.TextContent);
        Assert.Equal("2026-10-31", items[2].QuerySelector(".date")!.TextContent);
        Assert.Null(items[1].QuerySelector(".meeting-hint"));
        IElement hint = items[2].QuerySelector(".meeting-hint")!;
        Assert.Equal("Meeting cancelled or moved", hint.TextContent);
        Assert.Contains("grey", hint.ClassList);
    }

    // 590 ----------------------------------------------------------------------------------------

    // An overdue timed todo, a today todo, a later recurring todo, a tied todo whose occurrence is gone, an overdue
    // note todo and an undated note todo.
    private void TwoLineRows()
    {
        data.WriteCalendar("meetings.ics", DesktopFixture.Calendar(MeetingCalendar.Sync("EXDATE:20261105T110000")));
        TodoStore store = MeetingCalendar.Store(data);
        store.Add("Late call", DesktopFixture.Today.AddDays(-2), null, new TimeOnly(9, 30));
        store.Add("Today plain", DesktopFixture.Today);
        store.Add("Stretch", DesktopFixture.Today.AddDays(3), TodoRepeat.Daily);
        store.Add("Ask about Q4", DesktopFixture.Today.AddDays(7), null, null, MeetingCalendar.SyncLink(1));
        WriteNoteInPast("Meeting", "- GLATER late note due:2026-10-01\n- GLATER undated @[Anna]\n");
    }

    // The tag and first class of each child, for example "span.date".
    private static string[] Parts(IElement parent) =>
        parent.Children.Select(c => c.LocalName + "." + c.ClassList.First()).ToArray();

    private static IElement RowOf(IRenderedComponent<TodoPanel> cut, string text) =>
        Assert.Single(cut.FindAll("li.todo"), r => r.QuerySelector(".text")!.TextContent == text);

    // 590 AC-1, AC-2: every row is the checkbox, the hidden tick and a two-line body: the text, then the grey line with
    // Overdue (overdue rows only), the date, time, repeat, meeting and hint, or the note.
    [Fact]
    public async Task Render_TwoLineRows_ChildOrderAndOverdue()
    {
        TwoLineRows();

        IRenderedComponent<TodoPanel> cut = await data.RenderAsync<TodoPanel>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("li.todo .meeting-hint")), Wait);

        IReadOnlyList<IElement> rows = cut.FindAll("li.todo");
        Assert.Equal(6, rows.Count);
        foreach (IElement row in rows)
        {
            // 657: a stored row also has its actions after the line; a note row only the line.
            IElement line = row.Children[0];
            Assert.Equal(
                row.ClassList.Contains("note-todo") ? ["div.todo-line"] : ["div.todo-line", "span.todo-actions"],
                Parts(row));
            Assert.Equal("div.todo-line", line.LocalName + "." + line.ClassName);
            Assert.Equal(["input.done", "span.tick", "span.todo-body"], Parts(line));
            Assert.Equal("checkbox", line.Children[0].GetAttribute("type"));
            Assert.Equal("true", line.Children[1].GetAttribute("aria-hidden"));
            Assert.Equal(string.Empty, line.Children[1].InnerHtml);
            Assert.Equal(["span.text", "span.todo-meta"], Parts(line.Children[2]));
            Assert.Contains("cut", line.Children[2].Children[0].ClassList);
        }

        Dictionary<string, string[]> meta = new()
        {
            ["Late call"] = ["span.overdue-label", "span.date", "span.time"],
            ["Today plain"] = ["span.date"],
            ["Stretch"] = ["span.date", "span.repeat"],
            ["Ask about Q4"] = ["span.date", "span.todo-meeting", "span.meeting-hint"],
            ["late note"] = ["span.overdue-label", "span.date", "button.todo-note"],
            ["undated @[Anna]"] = ["button.todo-note"],
        };
        foreach ((string text, string[] parts) in meta)
        {
            Assert.Equal(parts, Parts(RowOf(cut, text).QuerySelector(".todo-meta")!));
        }

        Assert.Equal(["Overdue", "Overdue"], cut.FindAll(".todo-meta > .overdue-label").Select(l => l.TextContent).ToArray());
        Assert.Contains("overdue", RowOf(cut, "Late call").QuerySelector(".date")!.ClassList);
        Assert.Contains("today", RowOf(cut, "Today plain").QuerySelector(".date")!.ClassList);
        Assert.Equal("09:30", RowOf(cut, "Late call").QuerySelector(".todo-meta .time")!.TextContent);
        Assert.Equal("every day", RowOf(cut, "Stretch").QuerySelector(".todo-meta .repeat")!.TextContent);
        Assert.Equal("Sync", RowOf(cut, "Ask about Q4").QuerySelector(".todo-meta .todo-meeting")!.GetAttribute("title"));
        Assert.Equal("Anna", RowOf(cut, "undated @[Anna]").QuerySelector(".text button.mention")!.TextContent.Trim('@', '[', ']'));
        Assert.Equal(
            "Late call Overdue 2026-10-27 09:30",
            System.Text.RegularExpressions.Regex.Replace(RowOf(cut, "Late call").QuerySelector(".todo-line")!.TextContent, "\\s+", " ").Trim());
    }

    // 590 AC-6, 1089 AC-1: the row has no label, so only the checkbox ticks; ticking the box removes the todo from
    // todos.json at once (1077); the note and mention buttons on the row open their targets and never tick it.
    [Fact]
    public async Task TwoLineRow_CheckboxStillWorks_ButtonsNeverTick()
    {
        TwoLineRows();
        await data.RefreshAsync();
        List<string> opened = [];
        List<string> people = [];
        IRenderedComponent<TodoPanel> cut = data.Bunit.Render<TodoPanel>(p => p
            .Add(c => c.OnOpen, (string name) => opened.Add(name))
            .Add(c => c.OnPerson, (string name) => people.Add(name)));
        cut.WaitForAssertion(() => Assert.Equal(6, cut.FindAll("li.todo").Count), Wait);

        Assert.Empty(cut.FindAll("label"));
        Assert.Equal("Today plain", RowOf(cut, "Today plain").QuerySelector("input.done")!.GetAttribute("aria-label"));

        IElement NoteRowButton(string selector) => RowOf(cut, "undated @[Anna]").QuerySelector(selector)!;
        await StaleClick.FireAsync(cut, () => NoteRowButton(".todo-meta button.todo-note"), e => e.ClickAsync(new MouseEventArgs()));
        await StaleClick.FireAsync(cut, () => NoteRowButton(".text button.mention"), e => e.ClickAsync(new MouseEventArgs()));
        Assert.Equal(["Meeting"], opened);
        Assert.Equal(["Anna"], people);
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Empty(cut.FindAll("li.todo input.done[checked]"));

        IElement TodayBox() => RowOf(cut, "Today plain").QuerySelector("input.done")!;
        await StaleClick.FireAsync(cut, TodayBox, e => e.ChangeAsync(new ChangeEventArgs { Value = true }));
        cut.WaitForAssertion(() =>
        {
            Assert.Empty(cut.FindAll("[role=dialog]"));
            Assert.Equal(5, cut.FindAll("li.todo").Count);
        }, Wait);
        Assert.DoesNotContain("Today plain", data.Todos!.List().Select(t => t.Text));
    }

    // 657 ----------------------------------------------------------------------------------------

    private string TodosText() => File.ReadAllText(Path.Combine(data.Root, TodoStore.FileName));

    private static string[] Texts(IRenderedComponent<TodoPanel> cut, string list) =>
        cut.FindAll(list + " li.todo .text").Select(t => t.TextContent).ToArray();

    private Guid IdOf(string text) => new TodoStore(data.Root).List().Single(t => t.Text == text).Id;

    private static IElement StartOf(IRenderedComponent<TodoPanel> cut, string text) =>
        RowOf(cut, text).QuerySelector("button.todo-start")!;

    private static IElement PriorityOf(IRenderedComponent<TodoPanel> cut, string text) =>
        RowOf(cut, text).QuerySelector("select.todo-priority")!;

    // 657 AC-8: both groups in focus order (active, high, normal and note todos, low); an active row says Active first
    // on its grey line; a stored row has its actions, a note row none.
    [Fact]
    public async Task Render_FocusOrder_ActiveRow_NoteRowsWithoutActions()
    {
        data.AddTodo("A low", DesktopFixture.Today);
        data.AddTodo("B normal", DesktopFixture.Today);
        data.AddTodo("C high", DesktopFixture.Today);
        data.AddTodo("D active", DesktopFixture.Today, time: new TimeOnly(9, 0));
        data.AddTodo("waiting: @[Anna] slides", DesktopFixture.Today);
        data.AddTodo("waiting: @[Bob] contract", DesktopFixture.Today.AddDays(1));
        WriteNoteInPast("Meeting", "- GLATER note todo due:2026-11-02\n");
        TodoStore store = new TodoStore(data.Root);
        store.SetPriority(IdOf("A low"), TodoPriority.Low);
        store.SetPriority(IdOf("C high"), TodoPriority.High);
        store.SetActive(IdOf("D active"), true);
        store.SetPriority(IdOf("waiting: @[Bob] contract"), TodoPriority.High);

        IRenderedComponent<TodoPanel> cut = await data.RenderAsync<TodoPanel>();
        cut.WaitForAssertion(() => Assert.Equal(5, cut.FindAll("ul.todo-list li.todo").Count), Wait);

        Assert.Equal(["D active", "C high", "B normal", "note todo", "A low"], Texts(cut, "ul.todo-list"));
        Assert.Equal(["waiting: @[Bob] contract", "waiting: @[Anna] slides"], Texts(cut, "ul.waiting-list"));
        IElement active = RowOf(cut, "D active");
        Assert.True(active.ClassList.Contains("active"));
        IElement first = active.QuerySelector(".todo-meta")!.Children[0];
        Assert.Equal("span.active-label", first.LocalName + "." + first.ClassName);
        Assert.Equal("Active", first.TextContent);
        Assert.Equal(
            "D active Active 2026-10-29 09:00",
            System.Text.RegularExpressions.Regex.Replace(active.QuerySelector(".todo-line")!.TextContent, "\\s+", " ").Trim());
        Assert.Equal("Stop", StartOf(cut, "D active").TextContent);
        Assert.Single(cut.FindAll("li.todo.active"));
        Assert.Single(cut.FindAll(".active-label"));
        Assert.All(new[] { "A low", "B normal", "C high" }, t => Assert.Equal("Start", StartOf(cut, t).TextContent));
        IElement note = RowOf(cut, "note todo");
        Assert.Empty(note.QuerySelectorAll("span.todo-actions, button.todo-start, select.todo-priority"));
        Assert.Equal(6, cut.FindAll("span.todo-actions").Count);

        // The select shows the stored priority; it is typed, labelled and has the three choices.
        IElement select = PriorityOf(cut, "C high");
        Assert.Equal("Priority", select.GetAttribute("aria-label"));
        Assert.Equal(
            ["high:High", ":Normal", "low:Low"],
            select.Children.Select(o => o.GetAttribute("value") + ":" + o.TextContent).ToArray());
        Assert.True(select.QuerySelector("option[value=high]")!.HasAttribute("selected"));
        Assert.True(PriorityOf(cut, "A low").QuerySelector("option[value=low]")!.HasAttribute("selected"));
        Assert.True(PriorityOf(cut, "B normal").QuerySelector("option[value='']")!.HasAttribute("selected"));
        Assert.Single(PriorityOf(cut, "B normal").QuerySelectorAll("option[selected]"));
        Assert.Equal("button", StartOf(cut, "B normal").GetAttribute("type"));
    }

    // 657 AC-9: Start writes "status":"active", the row shows Stop and moves to the top; Stop removes the key; neither
    // ticks the checkbox nor opens the done dialog.
    [Fact]
    public async Task Start_Stop_WritesStatusAndReorders_NoTick()
    {
        IRenderedComponent<TodoPanel> cut = await ThreeTodos();

        await StaleClick.FireAsync(cut, () => StartOf(cut, "Third todo"), e => e.ClickAsync(new MouseEventArgs()));

        cut.WaitForAssertion(() =>
        {
            Assert.Equal(["Third todo", "First todo", "Second todo"], Texts(cut, "ul.todo-list"));
            Assert.Equal("Stop", StartOf(cut, "Third todo").TextContent);
        }, Wait);
        Assert.Contains("\"status\": \"active\"", TodosText(), StringComparison.Ordinal);
        Assert.True(data.Todos!.List().Single(t => t.Text == "Third todo").Active);
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Empty(cut.FindAll("li.todo input.done[checked]"));

        await StaleClick.FireAsync(cut, () => StartOf(cut, "Third todo"), e => e.ClickAsync(new MouseEventArgs()));

        cut.WaitForAssertion(() =>
        {
            Assert.Equal(["First todo", "Second todo", "Third todo"], Texts(cut, "ul.todo-list"));
            Assert.Equal("Start", StartOf(cut, "Third todo").TextContent);
        }, Wait);
        Assert.DoesNotContain("\"status\"", TodosText(), StringComparison.Ordinal);
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Empty(cut.FindAll("li.todo input.done[checked]"));
        Assert.Equal(string.Empty, data.StatusBar.Text);
    }

    // 657 AC-9: High and Low write the priority and reorder the list; Normal removes it; no tick, no dialog.
    [Fact]
    public async Task Priority_HighLowNormal_WritesAndReorders_NoTick()
    {
        IRenderedComponent<TodoPanel> cut = await ThreeTodos();

        await StaleClick.FireAsync(cut, () => PriorityOf(cut, "Third todo"), e => e.ChangeAsync(new ChangeEventArgs { Value = "high" }));
        cut.WaitForAssertion(() => Assert.Equal(["Third todo", "First todo", "Second todo"], Texts(cut, "ul.todo-list")), Wait);
        Assert.Contains("\"priority\": \"high\"", TodosText(), StringComparison.Ordinal);
        Assert.True(PriorityOf(cut, "Third todo").QuerySelector("option[value=high]")!.HasAttribute("selected"));

        await StaleClick.FireAsync(cut, () => PriorityOf(cut, "First todo"), e => e.ChangeAsync(new ChangeEventArgs { Value = "low" }));
        cut.WaitForAssertion(() => Assert.Equal(["Third todo", "Second todo", "First todo"], Texts(cut, "ul.todo-list")), Wait);
        Assert.Equal(TodoPriority.Low, data.Todos!.List().Single(t => t.Text == "First todo").Priority);

        await StaleClick.FireAsync(cut, () => PriorityOf(cut, "Third todo"), e => e.ChangeAsync(new ChangeEventArgs { Value = string.Empty }));
        cut.WaitForAssertion(() => Assert.Equal(["Second todo", "Third todo", "First todo"], Texts(cut, "ul.todo-list")), Wait);
        Assert.Null(data.Todos.List().Single(t => t.Text == "Third todo").Priority);
        Assert.DoesNotContain("\"priority\": \"high\"", TodosText(), StringComparison.Ordinal);
        Assert.Contains("\"priority\": \"low\"", TodosText(), StringComparison.Ordinal);
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Empty(cut.FindAll("li.todo input.done[checked]"));
        Assert.Equal(string.Empty, data.StatusBar.Text);
    }

    // 657 AC-10: a todo gone from the file since render: the red changed text and nothing is written.
    [Fact]
    public async Task StartOrPriority_TodoGone_RedChangedText_NoWrite()
    {
        IRenderedComponent<TodoPanel> cut = await ThreeTodos();
        new TodoStore(data.Root).Complete(new TodoStore(data.Root).List().Single(t => t.Text == "Second todo"));
        SortedDictionary<string, string> files = Files();

        await StaleClick.FireAsync(cut, () => StartOf(cut, "Second todo"), e => e.ClickAsync(new MouseEventArgs()));

        Bar.WaitForAssertion(() =>
        {
            IElement result = Bar.Find(".main-status");
            Assert.Equal("The todo list changed. Nothing was changed.", result.TextContent);
            Assert.True(result.ClassList.Contains("red"));
        }, Wait);
        Assert.Equal(files, Files());

        data.StatusBar.Show(string.Empty, "grey");
        await StaleClick.FireAsync(cut, () => PriorityOf(cut, "Second todo"), e => e.ChangeAsync(new ChangeEventArgs { Value = "low" }));

        Bar.WaitForAssertion(() => Assert.Equal(DesktopActions.TodoChangedText, data.StatusBar.Text), Wait);
        Assert.Equal(files, Files());
        Assert.True(PriorityOf(cut, "Second todo").QuerySelector("option[value='']")!.HasAttribute("selected"));
    }

    // 657 AC-10: an unreadable todos.json shows the red unreadable text.
    [Fact]
    public async Task Start_UnreadableFile_RedUnreadableText()
    {
        IRenderedComponent<TodoPanel> cut = await ThreeTodos();
        data.WriteFile(TodoStore.FileName, "[ {");

        await StaleClick.FireAsync(cut, () => StartOf(cut, "First todo"), e => e.ClickAsync(new MouseEventArgs()));

        Bar.WaitForAssertion(() =>
        {
            IElement result = Bar.Find(".main-status");
            Assert.Equal(DesktopActions.TodosUnreadableText, result.TextContent);
            Assert.True(result.ClassList.Contains("red"));
        }, Wait);
        Assert.Equal("[ {", TodosText());
    }

    // 657 AC-10: a todos.json locked by another holder shows the red failed-write text.
    [Fact]
    public async Task Priority_LockedFile_RedWriteFailedText()
    {
        data.TodoLockWait = _ => { };
        IRenderedComponent<TodoPanel> cut = await ThreeTodos();
        string before = TodosText();

        using (FileStream held = PrivateFile.OpenLock(Path.Combine(data.Root, TodoStore.LockFileName)))
        {
            await StaleClick.FireAsync(cut, () => PriorityOf(cut, "First todo"), e => e.ChangeAsync(new ChangeEventArgs { Value = "high" }));

            Bar.WaitForAssertion(() =>
            {
                IElement result = Bar.Find(".main-status");
                Assert.Equal(DesktopActions.TodosWriteFailedText, result.TextContent);
                Assert.True(result.ClassList.Contains("red"));
            }, Wait);
        }

        Assert.Equal(before, TodosText());
    }

    // 657 AC-10, 1077: while a Start or a tick runs, every Start button and priority select is disabled; they are
    // enabled again after.
    [Fact]
    public async Task Controls_DisabledWhileChangeOrTickRuns()
    {
        IRenderedComponent<TodoPanel> cut = await ThreeTodos();
        using ManualResetEventSlim release = new ManualResetEventSlim();
        data.Actions!.BeforeWrite = () => release.Wait(Wait);
        const string Controls = "button.todo-start, select.todo-priority";

        Task start = StaleClick.FireAsync(cut, () => StartOf(cut, "Second todo"), e => e.ClickAsync(new MouseEventArgs()));

        cut.WaitForAssertion(() =>
        {
            Assert.Equal(6, cut.FindAll(Controls).Count);
            Assert.All(cut.FindAll(Controls), c => Assert.True(c.HasAttribute("disabled"), c.OuterHtml));
        }, Wait);
        release.Set();
        await start;
        cut.WaitForAssertion(() =>
        {
            Assert.Equal(["Second todo", "First todo", "Third todo"], Texts(cut, "ul.todo-list"));
            Assert.All(cut.FindAll(Controls), c => Assert.False(c.HasAttribute("disabled"), c.OuterHtml));
        }, Wait);

        release.Reset();
        Task tick = StaleClick.FireAsync(cut, () => Box(cut, 1), e => e.ChangeAsync(new ChangeEventArgs { Value = true }));
        cut.WaitForAssertion(() =>
        {
            Assert.Equal(6, cut.FindAll(Controls).Count);
            Assert.All(cut.FindAll(Controls), c => Assert.True(c.HasAttribute("disabled"), c.OuterHtml));
        }, Wait);
        release.Set();
        await tick;
        cut.WaitForAssertion(() =>
        {
            Assert.Equal(4, cut.FindAll(Controls).Count);
            Assert.All(cut.FindAll(Controls), c => Assert.False(c.HasAttribute("disabled"), c.OuterHtml));
        }, Wait);
    }

    // 675 ----------------------------------------------------------------------------------------

    // 675 AC-7: a note todo's sub-bullets show as a nested ul.todo-children tree inside the row, outside its line; a
    // todo without children has none.
    [Fact]
    public async Task Render_NoteTodoChildren_NestedTreeOutsideLine()
    {
        WriteNoteInPast("Meeting", TodoChildrenAssert.Note);
        WriteNoteInPast("Other", "- GLATER plain\n");
        data.AddTodo("Stored", DesktopFixture.Today);

        IRenderedComponent<TodoPanel> cut = await data.RenderAsync<TodoPanel>();
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("li.note-todo").Count), Wait);

        IElement row = cut.FindAll("li.note-todo").Single(r => r.QuerySelector(".text")!.TextContent == "a");
        TodoChildrenAssert.Tree(row);
        IElement plain = cut.FindAll("li.note-todo").Single(r => r.QuerySelector(".text")!.TextContent == "plain");
        Assert.Empty(plain.QuerySelectorAll("ul.todo-children"));
    }

    // 675 AC-9: a child's control character shows as U+FFFD and markup as literal text; clicking a child opens no
    // dialog and ticks nothing.
    [Fact]
    public async Task NoteTodoChild_HostileText_Encoded_ClickNoDialog()
    {
        WriteNoteInPast("Meeting", "- GLATER a\n  - bell \u0007 <b>bold</b>\n");

        IRenderedComponent<TodoPanel> cut = await data.RenderAsync<TodoPanel>();
        cut.WaitForElement("li.note-todo li.todo-child", Wait);

        Assert.Empty(cut.FindAll("li.todo-child b"));
        Assert.Equal("bell \uFFFD <b>bold</b>", cut.Find(".todo-child-text").TextContent);
        Assert.Equal("bell \uFFFD <b>bold</b>", cut.Find(".todo-child-text").GetAttribute("title"));
        SortedDictionary<string, string> files = Files();

        // No click handler sits on a child or above it, so the click reaches nothing.
        await Assert.ThrowsAsync<MissingEventHandlerException>(
            () => StaleClick.ClickAsync(cut, "li.todo-child"));

        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.False(Box(cut, 0).HasAttribute("checked"));
        Assert.Equal(files, Files());
    }

    // 1089 ---------------------------------------------------------------------------------------

    private static Task ClickText(IRenderedComponent<TodoPanel> cut, string text) =>
        StaleClick.FireAsync(cut, () => RowOf(cut, text).QuerySelector(".text")!, e => e.ClickAsync(new MouseEventArgs()));

    // AC-1, AC-8, AC-9: a click on a row's text, or Enter on its checkbox, opens the details of that todo and ticks and
    // writes nothing; a plain todo, a waiting-for one and a note's one alike.
    [Theory]
    [InlineData("Stored", false)]
    [InlineData("Stored", true)]
    [InlineData("waiting: @[Bob] contract", false)]
    [InlineData("undated", false)]
    [InlineData("undated", true)]
    public async Task Row_OpensDetails_TicksNothing(string text, bool enter)
    {
        data.AddTodo("Stored", DesktopFixture.Today);
        data.AddTodo("waiting: @[Bob] contract", DesktopFixture.Today.AddDays(2));
        WriteNoteInPast("Meeting", "- GLATER undated\n");
        IRenderedComponent<TodoPanel> cut = await data.RenderAsync<TodoPanel>();
        cut.WaitForAssertion(() => Assert.Equal(3, cut.FindAll("li.todo").Count), Wait);
        SortedDictionary<string, string> files = Files();

        if (enter)
        {
            await StaleClick.FireAsync(cut, () => RowOf(cut, text).QuerySelector("input.done")!, e => e.KeyDownAsync(new KeyboardEventArgs { Key = "Enter" }));
        }
        else
        {
            await ClickText(cut, text);
        }

        Assert.Equal(text, cut.Find("[role=dialog] .todo-dialog-text").TextContent);
        Assert.All(cut.FindAll("li.todo input.done"), b => Assert.False(b.HasAttribute("checked"), b.OuterHtml));
        await data.State!.ReloadsSettled().WaitAsync(Wait);
        Assert.Equal(files, Files());
    }

    // Review 1 of 1089: Shift+Tab reaches the rows behind the open details. Enter or a click there opens nothing: the
    // fields, the draft and the save stay with the first todo.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SecondRow_WhileDetailsOpen_Ignored(bool enter)
    {
        data.AddTodo("First", DesktopFixture.Today);
        data.AddTodo("Second", DesktopFixture.Today.AddDays(1));
        IRenderedComponent<TodoPanel> cut = await data.RenderAsync<TodoPanel>();
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("li.todo").Count), Wait);
        await ClickText(cut, "First");
        await StaleClick.InputAsync(cut, "input.todo-dialog-edit", new ChangeEventArgs { Value = "Draft" });

        if (enter)
        {
            await StaleClick.FireAsync(cut, () => RowOf(cut, "Second").QuerySelector("input.done")!, e => e.KeyDownAsync(new KeyboardEventArgs { Key = "Enter" }));
        }
        else
        {
            await ClickText(cut, "Second");
        }

        Assert.Equal("Draft", cut.Find("input.todo-dialog-edit").GetAttribute("value"));

        await StaleClick.ClickAsync(cut, ".todo-dialog button.confirm");

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[role=dialog]")), Wait);
        Assert.Equal(
            [("Draft", DesktopFixture.Today), ("Second", DesktopFixture.Today.AddDays(1))],
            new TodoStore(data.Root).List().Select(t => (t.Text, t.Due)).Order().ToArray());
    }

    // AC-8: Space on the checkbox is left to the browser, which ticks it; it opens nothing.
    [Fact]
    public async Task Space_OnCheckbox_OpensNothing()
    {
        data.AddTodo("Stored", DesktopFixture.Today);
        IRenderedComponent<TodoPanel> cut = await data.RenderAsync<TodoPanel>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("li.todo")), Wait);

        Assert.Equal("Enter", cut.Find("li.todo input.done").GetAttribute("aria-keyshortcuts"));
        await StaleClick.KeyDownAsync(cut, "li.todo input.done", new KeyboardEventArgs { Key = " " });

        Assert.Empty(cut.FindAll("[role=dialog]"));
    }

    // AC-2, AC-12: a save updates the row at once and closes the details, and the window is told to take the focus.
    [Fact]
    public async Task SaveDetails_UpdatesTheRow()
    {
        data.AddTodo("Stored", DesktopFixture.Today);
        IRenderedComponent<TodoPanel> cut = await data.RenderAsync<TodoPanel>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("li.todo")), Wait);
        int closed = 0;
        cut.Render(p => p.Add(c => c.OnTicked, () => closed++));
        await ClickText(cut, "Stored");
        await StaleClick.InputAsync(cut, "input.todo-dialog-edit", new ChangeEventArgs { Value = "Changed" });
        await StaleClick.InputAsync(cut, "input.todo-dialog-due", new ChangeEventArgs { Value = "2026-11-05" });

        await StaleClick.ClickAsync(cut, ".todo-dialog button.confirm");

        cut.WaitForAssertion(() =>
        {
            Assert.Empty(cut.FindAll("[role=dialog]"));
            IElement row = Assert.Single(cut.FindAll("li.todo"));
            Assert.Equal(("Changed", "2026-11-05"), (row.QuerySelector(".text")!.TextContent, row.QuerySelector(".date")!.TextContent));
        }, Wait);
        cut.WaitForAssertion(() => Assert.Equal(1, closed), Wait);
    }

    // AC-7: a reload behind the open details keeps what is typed, also when the todo is gone from the list.
    [Fact]
    public async Task Reload_KeepsWhatIsTyped()
    {
        data.AddTodo("Stored", DesktopFixture.Today);
        IRenderedComponent<TodoPanel> cut = await data.RenderAsync<TodoPanel>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("li.todo")), Wait);
        await ClickText(cut, "Stored");
        await StaleClick.InputAsync(cut, "input.todo-dialog-edit", new ChangeEventArgs { Value = "Draft" });
        TodoStore other = new TodoStore(data.Root);
        other.Complete(other.List().Single());

        await data.State!.Refresh();

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("li.todo")), Wait);
        Assert.Equal("Draft", cut.Find("input.todo-dialog-edit").GetAttribute("value"));
    }

    // AC-5, AC-11: Show in note closes the details and hands over the note and line, not the focus.
    [Fact]
    public async Task ShowInNote_HandsOverNoteAndLine()
    {
        WriteNoteInPast("Meeting", "# Meeting\n\n- GLATER undated\n");
        IRenderedComponent<TodoPanel> cut = await data.RenderAsync<TodoPanel>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("li.note-todo")), Wait);
        List<(string Note, int Line)> shown = [];
        int closed = 0;
        cut.Render(p => p
            .Add(c => c.OnTicked, () => closed++)
            .Add(c => c.OnShowLine, ((string Note, int Line) target) => shown.Add(target)));
        await ClickText(cut, "undated");

        await StaleClick.ClickAsync(cut, "button.show-in-note");

        Assert.Equal([("Meeting", 3)], shown);
        Assert.Equal(0, closed);
        Assert.Empty(cut.FindAll("[role=dialog]"));
    }
}
