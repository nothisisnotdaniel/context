using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace Context.Tests;

/// <summary>
/// Job 1101 (page side): Suggest todos shows the preview of its AI request, then one row per suggestion with the note's
/// line it comes from; only a row's Add stores a todo. Add to note and Add as checkbox (job 1102) hand one line to the
/// note's editor; <see cref="TodoLineBundleTests"/> covers where it goes. Every reply is canned; no request leaves the test.
/// </summary>
public sealed class TodoSuggestionsTests : IDisposable
{
    private const string Text = "# Plan\n\nAnna, please **send the report** by 15 January.\n- Call Bob\n- [ ] Book a room\n- Order paper\n";
    private const string Row = "[role=dialog] li.todo-suggestion";
    private const string Field = "[role=dialog] li.todo-suggestion:first-child input.todo-suggestion-text";
    private const string DueField = "[role=dialog] li.todo-suggestion:first-child input.todo-suggestion-due";
    private const string AddButton = "[role=dialog] li.todo-suggestion:first-child button.add";
    private const string AddToNoteButton = "[role=dialog] li.todo-suggestion:first-child button.add-to-note";
    private const string AddCheckboxButton = "[role=dialog] li.todo-suggestion:first-child button.add-checkbox";
    private const string IgnoreButton = "[role=dialog] li.todo-suggestion:first-child button.ignore";

    // "Buy a boat" is not in the note and "Book a room" is a todo there, so three stay.
    private static readonly string Reply = List(
        ("Buy a boat", "Buy a boat", null),
        ("Send the report", "Anna, please send the report by 15 January.", "2027-01-15"),
        ("Book a room", "Book a room", null),
        ("Call Bob", "Call Bob", null),
        ("Order paper", "- Order paper", null));

    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);
    private static readonly string[] BackgroundPanels = [".links-panel", ".person-panel", ".item-panel", ".history-panel"];

    private readonly DesktopFixture data = new();
    private EditorJs js = null!;

    public void Dispose() => data.Dispose();

    // AC-1 to AC-4, AC-6: the preview is what is sent; then each usable suggestion shows with its line and date.
    [Fact]
    public async Task Suggest_PreviewThenRows()
    {
        FakeHttpHandler http = Answer(Reply);
        IRenderedComponent<Main> cut = await OpenPlan(http);

        await Ask(cut);
        Assert.Equal("Feature: Todo suggestions", cut.Find(".ai-request-feature").TextContent);
        Assert.Equal(["Plan"], cut.FindAll(".ai-request-notes li").Select(l => l.TextContent));
        string shown = cut.Find(".ai-request-text").TextContent;
        Assert.Equal(Lf(AiTodoSuggestions.RequestText("Plan", Text, DesktopFixture.Today)), shown);
        Assert.Equal(0, http.Requests);

        await Send(cut);
        WaitRows(cut, 3);

        Assert.Equal(1, http.Requests);
        using JsonDocument body = JsonDocument.Parse(http.Bodies[0]!);
        Assert.Contains(JsonSerializer.Serialize(shown, Relaxed), JsonSerializer.Serialize(body.RootElement, Relaxed), StringComparison.Ordinal);
        Assert.Equal(AiTodoSuggestions.MaxReplyTokens, body.RootElement.GetProperty("max_tokens").GetInt32());
        Assert.Equal("Todos from Plan", cut.Find("#todo-suggestions-title").TextContent);
        Assert.Equal(["Send the report", "Call Bob", "Order paper"], Values(cut, "input.todo-suggestion-text"));
        Assert.Equal(["2027-01-15", "2026-10-29", "2026-10-29"], Values(cut, "input.todo-suggestion-due"));
        Assert.Equal(
            ["Anna, please **send the report** by 15 January.", "Call Bob", "Order paper"],
            cut.FindAll(".todo-suggestion-line").Select(l => l.TextContent));
        Assert.Equal(TodoSuggestionsDialog.ReadyText, State(cut));
        AssertNoTodoFile();
    }

    // Each Add button's title says where the todo goes; the checkbox one that the due date is left out.
    [Fact]
    public async Task AddButtons_TitlesSayWhere()
    {
        IRenderedComponent<Main> cut = await OpenPlan(Answer(Reply));
        await AskAndSend(cut);

        Assert.Equal(TodoSuggestionsDialog.AddTitle, cut.Find(AddButton).GetAttribute("title"));
        Assert.Equal(TodoSuggestionsDialog.AddToNoteTitle, cut.Find(AddToNoteButton).GetAttribute("title"));
        Assert.Equal(TodoSuggestionsDialog.AddCheckboxTitle, cut.Find(AddCheckboxButton).GetAttribute("title"));
        Assert.Contains("without the due date", TodoSuggestionsDialog.AddCheckboxTitle, StringComparison.Ordinal);
    }

    // AC-4, AC-9: an open stored todo with the same text is left out, a done one is not. The store is read when the reply
    // arrives, so a todo added after Send counts too.
    [Fact]
    public async Task StoredTodos_OpenOnesLeftOut()
    {
        TodoStore store = new TodoStore(data.Root);
        store.Complete(store.Add("Order paper", DesktopFixture.Today));
        TaskCompletionSource<string> held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        IRenderedComponent<Main> cut = await OpenPlan(Held(held));
        await Ask(cut);
        Task click = Send(cut);
        cut.WaitForAssertion(() => Assert.Equal(TodoSuggestionsDialog.LookingText, State(cut)), Wait);
        store.Add("call  BOB", DesktopFixture.Today);

        held.SetResult(ReplyJson(Reply));
        await click.WaitAsync(Wait);

        WaitRows(cut, 2);
        Assert.Equal(["Send the report", "Order paper"], Values(cut, "input.todo-suggestion-text"));
    }

    // AC-3, AC-10, AC-11: Add stores the row's text and date as they stand, the row goes and the next one has the focus,
    // then Close. The note is never changed.
    [Fact]
    public async Task Add_StoresTheEditedTodo()
    {
        IRenderedComponent<Main> cut = await OpenPlan(Answer(Reply));
        await AskAndSend(cut);
        await Type(cut, Field, "Send the long report");
        await Type(cut, DueField, "2027-01-14");
        await Type(cut, DueField, string.Empty);
        string next = FieldId(cut, 1);

        await StaleClick.ClickAsync(cut, AddButton);

        WaitRows(cut, 2);
        WaitStatus(cut, "Added: Send the long report", "accent");
        WaitFocus(cut, next);
        TodoItem stored = Assert.Single(Todos());
        Assert.Equal(("Send the long report", new DateOnly(2027, 1, 14)), (stored.Text, stored.Due));

        await StaleClick.ClickAsync(cut, IgnoreButton);
        WaitRows(cut, 1);
        await StaleClick.ClickAsync(cut, AddButton);
        cut.WaitForAssertion(() => Assert.Equal(TodoSuggestionsDialog.NoneLeftText, State(cut)), Wait);

        WaitFocus(cut, CloseId(cut));
        Assert.Equal(
            [("Order paper", DesktopFixture.Today), ("Send the long report", new DateOnly(2027, 1, 14))],
            Todos().Select(t => (t.Text, t.Due)).Order());
        Assert.Equal(Text, File.ReadAllText(PlanPath));
    }

    // AC-3, AC-10: Ignore and Close store nothing; an ignored suggestion is there again next time.
    [Fact]
    public async Task IgnoreAndClose_StoreNothing()
    {
        IRenderedComponent<Main> cut = await OpenPlan(Answer(Reply));
        for (int i = 0; i < 2; i++)
        {
            await AskAndSend(cut);
            string next = FieldId(cut, 1);
            await StaleClick.ClickAsync(cut, IgnoreButton);
            WaitRows(cut, 2);
            WaitFocus(cut, next);
            Assert.Equal(["Call Bob", "Order paper"], Values(cut, "input.todo-suggestion-text"));
            await StaleClick.ClickAsync(cut, "[role=dialog] button.close");
            cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[role=dialog]")), Wait);
        }

        Assert.Equal(string.Empty, cut.Find(".main-status").TextContent);
        AssertNoTodoFile();
    }

    // AC-10: a refused or failed Add keeps the row with what was typed, and says why; then it can be tried again.
    [Theory]
    [InlineData("empty")]
    [InlineData("long")]
    [InlineData("unreadable")]
    [InlineData("write")]
    public async Task Add_Refused_RowStays(string why)
    {
        IRenderedComponent<Main> cut = await OpenPlan(Answer(Reply));
        await AskAndSend(cut);
        string typed = why switch
        {
            "empty" => "  ",
            "long" => new string('a', DesktopActions.MaxTodoLength + 1),
            _ => "Typed",
        };
        string reason = why switch
        {
            "empty" => DesktopActions.EmptyTodoText,
            "long" => DesktopActions.TodoTooLongText,
            "unreadable" => DesktopActions.TodosUnreadableText,
            _ => DesktopActions.TodosWriteFailedText,
        };
        if (why == "unreadable")
        {
            File.WriteAllText(TodosPath, "{ not json");
        }
        else if (why == "write")
        {
            // A folder with the lock's name: the store can't take the lock.
            Directory.CreateDirectory(new TodoStore(data.Root).LockPath);
        }

        await Type(cut, Field, typed);
        await Type(cut, DueField, "2027-02-01");
        string field = FieldId(cut, 0);
        await StaleClick.ClickAsync(cut, AddButton);

        cut.WaitForAssertion(() => Assert.Equal(reason, cut.Find(Row + " [role=alert]").TextContent), Wait);
        Assert.Contains("red", cut.Find(Row + " [role=alert]").ClassList);
        WaitFocus(cut, field);
        Assert.Equal([typed, "Call Bob", "Order paper"], Values(cut, "input.todo-suggestion-text"));
        if (why == "unreadable")
        {
            Assert.Equal("{ not json", File.ReadAllText(TodosPath));
            File.Delete(TodosPath);
        }
        else
        {
            AssertNoTodoFile();
        }

        if (why == "write")
        {
            Directory.Delete(new TodoStore(data.Root).LockPath);
        }

        await Type(cut, Field, "Now it works");
        await StaleClick.ClickAsync(cut, AddButton);
        WaitRows(cut, 2);
        TodoItem stored = Assert.Single(Todos());
        Assert.Equal(("Now it works", new DateOnly(2027, 2, 1)), (stored.Text, stored.Due));
        Assert.Empty(cut.FindAll(Row + " [role=alert]"));
    }

    // AC-10: while an Add runs nothing in the rows can be clicked or typed into, so a second click adds nothing.
    [Fact]
    public async Task Add_SecondClickWhileItRuns_OneTodo()
    {
        IRenderedComponent<Main> cut = await OpenPlan(Answer(Reply));
        await AskAndSend(cut);
        using ManualResetEventSlim release = new ManualResetEventSlim();
        data.Actions!.BeforeWrite = () => release.Wait(Wait);

        Task add = StaleClick.ClickAsync(cut, AddButton);
        cut.WaitForAssertion(
            () => Assert.All(cut.FindAll(Row + " button"), b => Assert.True(b.HasAttribute("disabled"), b.OuterHtml)), Wait);
        Assert.All(cut.FindAll(Row + " input"), i => Assert.True(i.HasAttribute("readonly"), i.OuterHtml));
        await StaleClick.ClickAsync(cut, AddButton).WaitAsync(Wait);
        Assert.Equal(3, cut.FindAll(Row).Count);
        release.Set();
        await add.WaitAsync(Wait);

        WaitRows(cut, 2);
        Assert.Equal("Send the report", Assert.Single(Todos()).Text);
    }

    // AC-10: the dialog closed while an Add runs: the status bar still says what happened.
    [Fact]
    public async Task CloseWhileAddRuns_StatusSaysIt()
    {
        IRenderedComponent<Main> cut = await OpenPlan(Answer(Reply));
        await AskAndSend(cut);
        using ManualResetEventSlim release = new ManualResetEventSlim();
        data.Actions!.BeforeWrite = () => release.Wait(Wait);
        Task add = StaleClick.ClickAsync(cut, AddButton);
        cut.WaitForAssertion(() => Assert.True(cut.Find(AddButton).HasAttribute("disabled")), Wait);

        await StaleClick.ClickAsync(cut, "[role=dialog] button.close");
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[role=dialog]")), Wait);
        release.Set();
        await add.WaitAsync(Wait);

        WaitStatus(cut, "Added: Send the report", "accent");
        Assert.Single(Todos());
    }

    // AC-5: a list without a usable suggestion says so, with the focus on Close; Esc closes it.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NothingUsable_SaysSo(bool entries)
    {
        IRenderedComponent<Main> cut = await OpenPlan(Answer(entries ? List(("Buy a boat", "Buy a boat", null)) : "[]"));
        await Ask(cut);
        await Send(cut);

        cut.WaitForAssertion(() => Assert.Equal(TodoSuggestionsDialog.NoneText, State(cut)), Wait);
        Assert.Equal("Close", Assert.Single(cut.FindAll("[role=dialog] button")).TextContent);
        WaitFocus(cut, CloseId(cut));
        await StaleClick.KeyDownAsync(cut, "[role=dialog]", new KeyboardEventArgs { Key = "Escape" });
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[role=dialog]")), Wait);
        AssertNoTodoFile();
    }

    // Cancel in the preview sends nothing.
    [Fact]
    public async Task Cancel_SendsNothing()
    {
        FakeHttpHandler http = Answer(Reply);
        IRenderedComponent<Main> cut = await OpenPlan(http);
        await Ask(cut);

        await StaleClick.ClickAsync(cut, "[role=dialog] button.cancel");

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[role=dialog]")), Wait);
        Assert.Equal(0, http.Requests);
        AssertNoTodoFile();
    }

    // AC-5, AC-6: each reason shows in red in the status bar; nothing is sent and no todo is made.
    [Theory]
    [InlineData("private", "The text contains #private. Nothing was sent.")]
    [InlineData("under-private", "A #private note, or a page under one, is never sent to AI. Nothing was sent.")]
    [InlineData("off", "AI is off in this graph. Turn it on in Settings.")]
    [InlineData("budget", "of this month's $5.00 AI budget is left. Nothing was sent.")]
    [InlineData("title-only", "There is no text to send.")]
    public async Task Refused_ShowsWhy_SendsNothing(string why, string reason)
    {
        FakeHttpHandler http = Answer(Reply);
        string text = why switch
        {
            "private" => "# Plan\n\n#private\n\nCall Bob\n",
            "title-only" => "# Plan\n",
            _ => Text,
        };
        data.WriteNote("Secret", "#private\n");
        Directory.CreateDirectory(Path.Combine(data.Root, "Secret"));
        IRenderedComponent<Main> cut = await OpenPlan(http, why == "under-private" ? "Secret/Plan" : "Plan", text, on: why != "off");
        if (why == "budget")
        {
            AiCostEntry spent = new AiCostEntry(data.UtcNow, "Todo suggestions", "claude-opus-5-6", 1, 1, 4.999m, false);
            File.AppendAllText(Path.Combine(data.Root, AiCosts.FileName), Encoding.UTF8.GetString(spent.ToLine()));
        }

        await MainTests.ChooseAsync(cut, "suggest-todos");

        WaitStatusEnd(cut, reason);
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Equal(0, http.Requests);
        AssertNoTodoFile();
    }

    // AC-5, AC-6: a sensitive note is refused by its source, and its text is never read from the editor for it.
    [Fact]
    public async Task Sensitive_Refused_TextNeverRead()
    {
        const string Secret = "# Plan\n\nCall Secret-1101\n";
        FakeHttpHandler http = Answer(Reply);
        data.Keys = FakeKeyStore.Ready();
        Arrange(http, on: true);
        data.WriteSensitive("Plan", Secret);
        js = new EditorJs(data.Bunit, markdown: Secret);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, "Plan");
        int reads = js.Calls("ContextEditor.getMarkdown").Count;

        await MainTests.ChooseAsync(cut, "suggest-todos");

        WaitStatus(cut, "A sensitive note is never sent to AI. Nothing was sent.", "red");
        Assert.Equal(reads, js.Calls("ContextEditor.getMarkdown").Count);
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Equal(0, http.Requests);
        AssertNoTodoFile();
    }

    // AC-5, AC-7: a failed request, or a reply that is no list, closes the dialog and says why in red.
    [Theory]
    [InlineData(true, "Claude has a problem or is overloaded. Try again later.")]
    [InlineData(false, "Claude's reply was not a usable list. No todo was added.")]
    public async Task Failed_ShowsWhy(bool http500, string reason)
    {
        FakeHttpHandler http = http500 ? FakeHttpHandler.Status(HttpStatusCode.InternalServerError) : Answer("Call Bob");
        IRenderedComponent<Main> cut = await OpenPlan(http);

        await Ask(cut);
        await Send(cut);

        WaitStatus(cut, reason, "red");
        Assert.Empty(cut.FindAll("[role=dialog]"));
        AssertNoTodoFile();
    }

    // AC-6, AC-8: the request holds the editor's text, not the file's, and the lines are looked up in it.
    [Fact]
    public async Task UnsavedText_IsWhatIsSentAndSearched()
    {
        const string Unsaved = "# Plan\n\nBuy a boat\n";
        IRenderedComponent<Main> cut = await OpenPlan(Answer(Reply));
        js.Edit(Unsaved);

        await Ask(cut);
        Assert.EndsWith("\n\n" + Unsaved, cut.Find(".ai-request-text").TextContent, StringComparison.Ordinal);
        await Send(cut);

        WaitRows(cut, 1);
        Assert.Equal(["Buy a boat"], Values(cut, "input.todo-suggestion-text"));
    }

    // AC-11: while Claude writes there is only Close, with the focus; closing drops the reply when it arrives.
    [Fact]
    public async Task CloseWhileWriting_DropsTheReply()
    {
        TaskCompletionSource<string> held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        IRenderedComponent<Main> cut = await OpenPlan(Held(held));
        await Ask(cut);
        Task click = Send(cut);
        cut.WaitForAssertion(() => Assert.Equal("Claude is looking for todos…", State(cut)), Wait);
        Assert.Equal("Close", Assert.Single(cut.FindAll("[role=dialog] button")).TextContent);
        WaitFocus(cut, CloseId(cut));

        await StaleClick.ClickAsync(cut, "[role=dialog] button.close");
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[role=dialog]")), Wait);
        held.SetResult(ReplyJson(Reply));
        await click.WaitAsync(Wait);
        await cut.Instance.TodoSuggestionsSend.WaitAsync(Wait);

        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Equal(string.Empty, cut.Find(".main-status").TextContent);
        AssertNoTodoFile();
    }

    // AC-11: the same when the window is gone before the reply: nothing throws.
    [Fact]
    public async Task WindowGoneWhileWriting_NothingHappens()
    {
        TaskCompletionSource<string> held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        IRenderedComponent<Main> cut = await OpenPlan(Held(held));
        await Ask(cut);
        Task click = Send(cut);
        cut.WaitForAssertion(() => Assert.Equal(TodoSuggestionsDialog.LookingText, State(cut)), Wait);
        Task sent = cut.Instance.TodoSuggestionsSend;

        await data.Bunit.DisposeComponentsAsync();
        held.SetResult(ReplyJson(Reply));
        await click.WaitAsync(Wait);
        await sent.WaitAsync(Wait);

        AssertNoTodoFile();
    }

    // AC-12: markup in a reply or a note is text, and an invisible character shows as a placeholder and is stored so.
    [Fact]
    public async Task OutsideText_IsShownAsText()
    {
        const string Note = "# Plan\n\nCall <b>Bob</b>\u202E now\n";
        IRenderedComponent<Main> cut = await OpenPlan(Answer(List(("<b>Call</b>\u202E\nBob", "Call <b>Bob</b> now", null))), text: Note);
        await AskAndSend(cut, 1);

        Assert.Empty(cut.FindAll("[role=dialog] b"));
        Assert.Equal(["<b>Call</b>\uFFFD Bob"], Values(cut, "input.todo-suggestion-text"));
        await StaleClick.ClickAsync(cut, AddButton);
        WaitStatus(cut, "Added: <b>Call</b>\uFFFD Bob", "accent");

        Assert.Equal("<b>Call</b>\uFFFD Bob", Assert.Single(Todos()).Text);
        Assert.Equal(Note, File.ReadAllText(PlanPath));
    }

    // Job 1102, AC-1, AC-2, AC-5: both buttons hand the row's text, as it stands and trimmed, to the editor with the line it
    // comes from; the date only with Add to note. Then the row goes and the next one has the focus, then Close.
    [Fact]
    public async Task AddToNote_HandsTheLineToTheEditor()
    {
        IRenderedComponent<Main> cut = await OpenPlan(Answer(Reply));
        await AskAndSend(cut);
        Assert.Equal(
            ["Add", "Add to note", "Add as checkbox", "Ignore"],
            cut.FindAll("[role=dialog] li.todo-suggestion:first-child button").Select(b => b.TextContent));
        string line = cut.Find("[role=dialog] li.todo-suggestion:first-child .todo-suggestion-line").Id!;
        Assert.All(
            cut.FindAll("[role=dialog] li.todo-suggestion:first-child button"),
            b => Assert.Equal(line, b.GetAttribute("aria-describedby")));
        await Type(cut, Field, "  Send the long #report ");
        await Type(cut, DueField, "2027-01-14");
        string next = FieldId(cut, 1);

        await StaleClick.ClickAsync(cut, AddToNoteButton);

        WaitRows(cut, 2);
        WaitStatus(cut, "Added to the note: Send the long #report", "accent");
        WaitFocus(cut, next);

        await StaleClick.ClickAsync(cut, AddCheckboxButton);
        WaitRows(cut, 1);
        WaitStatus(cut, "Added to the note: Call Bob", "accent");
        await StaleClick.ClickAsync(cut, AddToNoteButton);
        cut.WaitForAssertion(() => Assert.Equal(TodoSuggestionsDialog.NoneLeftText, State(cut)), Wait);

        WaitFocus(cut, CloseId(cut));
        Assert.Equal(
            [
                (Text, 3, "- GLATER Send the long #report due:2027-01-14"),
                (Text, 4, "- LATER Call Bob"),
                (Text, 6, "- GLATER Order paper due:2026-10-29"),
            ],
            js.TodoLines());
        AssertNoTodoFile();
        Assert.Equal(Text, File.ReadAllText(PlanPath));
    }

    // Job 1102, AC-9: the line is looked up in the editor's text at the click, also when it moved.
    [Fact]
    public async Task AddToNote_LineMoved_FoundInTheTextOfNow()
    {
        IRenderedComponent<Main> cut = await OpenPlan(Answer(Reply));
        await AskAndSend(cut);
        string moved = Text.Replace("\n\nAnna", "\n\nNew line\n\nAnna", StringComparison.Ordinal);
        js.Edit(moved);

        await StaleClick.ClickAsync(cut, AddToNoteButton);

        WaitRows(cut, 2);
        Assert.Equal([(moved, 5, "- GLATER Send the report due:2027-01-15")], js.TodoLines());
    }

    // Job 1102, AC-3, AC-10, AC-11: a refused add keeps the row as typed with the reason in red, and the editor is not asked
    // to add anything (only when it is the one that could not); then it can be tried again.
    [Theory]
    [InlineData("empty", false, DesktopActions.EmptyTodoText)]
    [InlineData("long", false, "A todo can be at most 200 characters. Nothing was done.")]
    [InlineData("marker", false, TodoSuggestionsDialog.MarkerText)]
    [InlineData("marker", true, TodoSuggestionsDialog.MarkerText)]
    [InlineData("gone", false, "That line is no longer in the note. Nothing was added.")]
    [InlineData("gone", true, "That line is no longer in the note. Nothing was added.")]
    [InlineData("editor", false, "Can't add the todo to the note. Nothing was added.")]
    public async Task AddToNote_Refused_RowStays(string why, bool checkbox, string reason)
    {
        IRenderedComponent<Main> cut = await OpenPlan(Answer(Reply));
        await AskAndSend(cut);
        string typed = why switch
        {
            "empty" => "  ",
            "long" => new string('a', DesktopActions.MaxTodoLength + 1),
            "marker" => "Typed #private",
            _ => "Typed",
        };
        if (why == "gone")
        {
            js.Edit(Text.Replace("send the report", "send a report", StringComparison.Ordinal));
        }
        else if (why == "editor")
        {
            data.Bunit.JSInterop.Setup<bool>("ContextEditor.addTodoLine", _ => true).SetResult(false);
        }

        await Type(cut, Field, typed);
        await Type(cut, DueField, "2027-02-01");
        string field = FieldId(cut, 0);
        await StaleClick.ClickAsync(cut, checkbox ? AddCheckboxButton : AddToNoteButton);

        cut.WaitForAssertion(() => Assert.Equal(reason, cut.Find(Row + " [role=alert]").TextContent), Wait);
        Assert.Contains("red", cut.Find(Row + " [role=alert]").ClassList);
        WaitFocus(cut, field);
        Assert.Equal([typed, "Call Bob", "Order paper"], Values(cut, "input.todo-suggestion-text"));
        Assert.Equal(why == "editor" ? 1 : 0, js.TodoLines().Count);
        AssertNoTodoFile();

        js.Edit(Text);
        data.Bunit.JSInterop.Setup<bool>("ContextEditor.addTodoLine", _ => true).SetResult(true);
        await Type(cut, Field, "Now it works");
        await StaleClick.ClickAsync(cut, AddToNoteButton);
        WaitRows(cut, 2);
        Assert.Equal("- GLATER Now it works due:2027-02-01", js.TodoLines()[^1].Todo);
        Assert.Empty(cut.FindAll(Row + " [role=alert]"));
    }

    // Job 1102, AC-11: Add still stores a text with a marker.
    [Fact]
    public async Task Add_TextWithAMarker_Stored()
    {
        IRenderedComponent<Main> cut = await OpenPlan(Answer(Reply));
        await AskAndSend(cut);
        await Type(cut, Field, "Send it #private");

        await StaleClick.ClickAsync(cut, AddButton);

        WaitRows(cut, 2);
        Assert.Equal("Send it #private", Assert.Single(Todos()).Text);
    }

    // Job 1102, AC-10: with another note open, the row says which note to open, and the other note's text isn't read.
    [Fact]
    public async Task AddToNote_OtherNoteOpen_SaysWhichToOpen()
    {
        data.WriteNote("Other", "other\n");
        data.WriteRecent("Other");
        IRenderedComponent<Main> cut = await OpenPlan(Answer(Reply));
        await AskAndSend(cut);
        await StaleClick.ClickAsync(cut, "li.note button.name[title='Other']");
        cut.WaitForAssertion(() => Assert.Equal("Other", js.MountedName()), Wait);
        await Settled(cut);
        int reads = js.Calls("ContextEditor.getMarkdown").Count;

        await StaleClick.ClickAsync(cut, AddToNoteButton);

        cut.WaitForAssertion(
            () => Assert.Equal("Open Plan to add the todo to it.", cut.Find(Row + " [role=alert]").TextContent), Wait);
        Assert.Equal(3, cut.FindAll(Row).Count);
        Assert.Equal(reads, js.Calls("ContextEditor.getMarkdown").Count);
        Assert.Empty(js.TodoLines());
        AssertNoTodoFile();
    }

    // Job 1102, AC-5: while the editor adds the line every row is locked, so a second click on any button adds nothing.
    [Fact]
    public async Task AddToNote_SecondClickWhileItRuns_OneLine()
    {
        IRenderedComponent<Main> cut = await OpenPlan(Answer(Reply));
        await AskAndSend(cut);
        JSRuntimeInvocationHandler<bool> held = data.Bunit.JSInterop.Setup<bool>("ContextEditor.addTodoLine", _ => true);

        Task add = StaleClick.ClickAsync(cut, AddToNoteButton);
        cut.WaitForAssertion(() => Assert.Single(js.TodoLines()), Wait);
        cut.WaitForAssertion(
            () => Assert.All(cut.FindAll(Row + " button"), b => Assert.True(b.HasAttribute("disabled"), b.OuterHtml)), Wait);
        Assert.All(cut.FindAll(Row + " input"), i => Assert.True(i.HasAttribute("readonly"), i.OuterHtml));
        foreach (string button in new[] { AddButton, AddToNoteButton, AddCheckboxButton, IgnoreButton })
        {
            await StaleClick.ClickAsync(cut, button).WaitAsync(Wait);
        }

        Assert.Equal(3, cut.FindAll(Row).Count);
        held.SetResult(true);
        await add.WaitAsync(Wait);

        WaitRows(cut, 2);
        Assert.Single(js.TodoLines());
        AssertNoTodoFile();
    }

    // Job 1102, AC-10: the dialog closed while the editor adds the line: the status bar says how it ended.
    [Theory]
    [InlineData(true, "Added to the note: Send the report", "accent")]
    [InlineData(false, "Can't add the todo to the note. Nothing was added.", "red")]
    public async Task CloseWhileAddToNoteRuns_StatusSaysIt(bool added, string status, string kind)
    {
        IRenderedComponent<Main> cut = await OpenPlan(Answer(Reply));
        await AskAndSend(cut);
        JSRuntimeInvocationHandler<bool> held = data.Bunit.JSInterop.Setup<bool>("ContextEditor.addTodoLine", _ => true);
        Task add = StaleClick.ClickAsync(cut, AddToNoteButton);
        cut.WaitForAssertion(() => Assert.Single(js.TodoLines()), Wait);

        await StaleClick.ClickAsync(cut, "[role=dialog] button.close");
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[role=dialog]")), Wait);
        held.SetResult(added);
        await add.WaitAsync(Wait);

        WaitStatus(cut, status, kind);
    }

    private static readonly JsonSerializerOptions Relaxed = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private string PlanPath => Path.Combine(data.Root, "Plan.md");

    private static string Lf(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);

    private static string ReplyJson(string text) =>
        "{\"id\":\"msg_1\",\"type\":\"message\",\"role\":\"assistant\",\"model\":\"claude-sonnet-5-6\",\"content\":["
        + "{\"type\":\"text\",\"text\":" + JsonSerializer.Serialize(text) + ",\"citations\":null}],\"stop_reason\":\"end_turn\","
        + "\"stop_sequence\":null,\"usage\":{\"input_tokens\":1,\"output_tokens\":1}}";

    private static FakeHttpHandler Answer(string reply) => FakeHttpHandler.Json(ReplyJson(reply));

    // Answers only once the test hands over the reply.
    private static FakeHttpHandler Held(TaskCompletionSource<string> reply) => new(
        async (request, token) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(await reply.Task.WaitAsync(token), Encoding.UTF8, "application/json"),
            RequestMessage = request,
        });

    private void Arrange(HttpMessageHandler http, bool on)
    {
        data.AiHttp = http;
        data.ClaudeKey.Stored = "sk-ant-test-keyTok8b2f6c";
        new SettingsStore(data.Root).SaveAiEnabled(on);
        data.CreateState();
    }

    private async Task<IRenderedComponent<Main>> OpenPlan(
        HttpMessageHandler http, string name = "Plan", string text = Text, bool on = true)
    {
        data.WriteNote(name, text);
        Arrange(http, on);
        js = new EditorJs(data.Bunit, markdown: text);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, name);
        return cut;
    }

    private async Task Open(IRenderedComponent<Main> cut, string name)
    {
        int mounts = js.Calls("ContextEditor.mount").Count;
        await NoteOpener.OpenAsync(cut, name);
        cut.WaitForAssertion(() => Assert.Equal(mounts + 1, js.Calls("ContextEditor.mount").Count), Wait);
        await Settled(cut);
    }

    // The editor is ready and every panel that loads behind Task.Run is in.
    private static Task Settled(IRenderedComponent<Main> cut)
    {
        cut.WaitForAssertion(() => Assert.True(cut.FindComponent<NoteEditor>().Instance.IsReady), Wait);
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".links-panel")), Wait);
        foreach (string panel in BackgroundPanels)
        {
            cut.WaitForAssertion(
                () => Assert.All(cut.FindAll(panel), p => Assert.DoesNotContain("Loading…", p.TextContent, StringComparison.Ordinal)),
                Wait);
        }

        cut.WaitForAssertion(() => Assert.All(cut.FindAll(".sources-panel"), p => Assert.False(p.HasAttribute("aria-busy"))), Wait);
        return Task.CompletedTask;
    }

    // More actions > Suggest todos, until the preview shows.
    private static async Task Ask(IRenderedComponent<Main> cut)
    {
        await MainTests.ChooseAsync(cut, "suggest-todos");
        cut.WaitForElement("[role=dialog] .ai-request", Wait);
    }

    // The click ends only with the reply, so a test that holds the reply awaits it later.
    private static Task Send(IRenderedComponent<Main> cut) => StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");

    private static async Task AskAndSend(IRenderedComponent<Main> cut, int rows = 3)
    {
        await Ask(cut);
        await Send(cut);
        WaitRows(cut, rows);
    }

    private static void WaitRows(IRenderedComponent<Main> cut, int count) =>
        cut.WaitForAssertion(() => Assert.Equal(count, cut.FindAll(Row).Count), Wait);

    private static Task Type(IRenderedComponent<Main> cut, string field, string text) =>
        StaleClick.InputAsync(cut, field, new ChangeEventArgs { Value = text });

    private static string State(IRenderedComponent<Main> cut) => cut.Find("[role=dialog] [role=status]").TextContent;

    private static IEnumerable<string?> Values(IRenderedComponent<Main> cut, string input) =>
        cut.FindAll(Row + " " + input).Select(i => i.GetAttribute("value"));

    private static string CloseId(IRenderedComponent<Main> cut) => ElementRefs.Id<TodoSuggestionsDialog, Main>(cut, "closeButton");

    private static string FieldId(IRenderedComponent<Main> cut, int row) =>
        ElementRefs.Id<TodoSuggestionsDialog, Main>(cut, $"rows[{row}].TextField");

    // The last element that got the focus is this one.
    private void WaitFocus(IRenderedComponent<Main> cut, string id) => cut.WaitForAssertion(
        () => Assert.Equal(id, Assert.IsType<ElementReference>(data.JsCalls("Blazor._internal.domWrapper.focus")[^1].Arguments[0]).Id),
        Wait);

    private static void WaitStatus(IRenderedComponent<Main> cut, string text, string kind)
    {
        cut.WaitForAssertion(() => Assert.Equal(text, cut.Find(".main-status").TextContent), Wait);
        Assert.Contains(kind, cut.Find(".main-status").ClassList);
    }

    private static void WaitStatusEnd(IRenderedComponent<Main> cut, string end)
    {
        cut.WaitForAssertion(() => Assert.EndsWith(end, cut.Find(".main-status").TextContent, StringComparison.Ordinal), Wait);
        Assert.Contains("red", cut.Find(".main-status").ClassList);
    }

    private static string List(params (string Todo, string Line, string? Due)[] entries) =>
        JsonSerializer.Serialize(entries.Select(e => new { todo = e.Todo, line = e.Line, due = e.Due }));

    private string TodosPath => Path.Combine(data.Root, TodoStore.FileName);

    private IReadOnlyList<TodoItem> Todos() => new TodoStore(data.Root).List();

    private void AssertNoTodoFile() => Assert.False(File.Exists(TodosPath));
}
