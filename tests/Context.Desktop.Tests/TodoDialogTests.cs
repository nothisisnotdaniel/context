using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;

namespace Context.Tests;

// 1089: the todo's details dialog on its own: what it shows, what can be changed, the refusals, keys, focus and hostile
// text. TodoPanelTests, AllTodosPanelTests and AppointmentPanelTests open it from their rows.
public sealed class TodoDialogTests : IDisposable
{
    // A save runs in Task.Run.
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);

    private const string Text = "input.todo-dialog-edit";
    private const string Due = "input.todo-dialog-due";

    private readonly DesktopFixture data = new();

    private int closed;
    private readonly List<(string Note, int Line)> shownInNote = [];

    public void Dispose() => data.Dispose();

    private string TodosPath => Path.Combine(data.Root, TodoStore.FileName);

    private IRenderedComponent<TodoDialog> Render(TodoDetails details) =>
        data.Bunit.Render<TodoDialog>(p => p
            .Add(c => c.Details, details)
            .Add(c => c.OnClose, () => closed++)
            .Add(c => c.OnShowInNote, ((string Note, int Line) target) => shownInNote.Add(target)));

    // Stores one todo and shows it.
    private async Task<(IRenderedComponent<TodoDialog> Cut, TodoItem Todo)> Stored(string text = "Call Anna")
    {
        data.AddTodo(text, DesktopFixture.Today);
        await data.RefreshAsync();
        TodoItem todo = data.Todos!.List().Single();
        return (Render(new TodoDetails(todo)), todo);
    }

    private static Task Type(IRenderedComponent<TodoDialog> cut, string selector, string value) =>
        StaleClick.InputAsync(cut, selector, new ChangeEventArgs { Value = value });

    private static Task Press(IRenderedComponent<TodoDialog> cut, string selector, string key) =>
        StaleClick.KeyDownAsync(cut, selector, new KeyboardEventArgs { Key = key });

    private static string Detail(IRenderedComponent<TodoDialog> cut, string name) => cut.Find("dd.detail-" + name).TextContent;

    private static string[] Labels(IRenderedComponent<TodoDialog> cut) =>
        cut.FindAll("dl.todo-dialog-details dt").Select(e => e.TextContent).ToArray();

    private static string[] Buttons(IRenderedComponent<TodoDialog> cut) =>
        cut.FindAll(".dialog-buttons button").Select(b => b.TextContent).ToArray();

    private string? LastFocusId() =>
        data.JsCalls("Blazor._internal.domWrapper.focus").LastOrDefault() is { Arguments: [ElementReference element, ..] } ? element.Id : null;

    private static TodoItem Item(
        string text = "Call Anna", DateTime? done = null, TodoRepeat? repeat = null, TimeOnly? time = null, MeetingLink? meeting = null) =>
        new TodoItem(
            Guid.NewGuid(), text, DesktopFixture.Today, new DateTime(2026, 10, 1, 23, 30, 0, DateTimeKind.Utc), done, repeat, time, null,
            meeting, false, null);

    // AC-1, AC-9: an open todo's text and date in fields, the other details below, times in the user's zone (UTC+1).
    [Fact]
    public async Task OpenTodo_ShowsEveryDetail()
    {
        await data.RefreshAsync();

        IRenderedComponent<TodoDialog> cut = Render(new TodoDetails(Item(
            repeat: TodoRepeat.Weekly(DayOfWeek.Friday), time: new TimeOnly(9, 30), meeting: MeetingCalendar.SyncLink())));

        AngleSharp.Dom.IElement dialog = cut.Find("[role=dialog]");
        Assert.Equal("true", dialog.GetAttribute("aria-modal"));
        Assert.Equal("Todo details", dialog.GetAttribute("aria-label"));
        Assert.Equal("Call Anna", cut.Find(".todo-dialog-text").TextContent);
        Assert.Equal(("Call Anna", "Text"), (cut.Find(Text).GetAttribute("value"), cut.Find(Text).GetAttribute("aria-label")));
        Assert.Equal(("2026-10-29", "Due date"), (cut.Find(Due).GetAttribute("value"), cut.Find(Due).GetAttribute("aria-label")));
        Assert.Equal(["Text", "Due date"], cut.FindAll("label.todo-dialog-field > span").Select(e => e.TextContent).ToArray());
        Assert.Equal(["Time", "Repeat", "Meeting", "Created"], Labels(cut));
        Assert.Equal("09:30", Detail(cut, "time"));
        Assert.Equal(TodoRepeat.Weekly(DayOfWeek.Friday).Label, Detail(cut, "repeat"));
        Assert.Equal("Sync, 2026-10-29 11:00", Detail(cut, "meeting"));
        Assert.Equal("2026-10-02 00:30", Detail(cut, "created"));
        Assert.Equal(["Save", "Cancel"], Buttons(cut));
        Assert.Empty(cut.FindAll("[role=alert]"));
    }

    // AC-9: what a todo does not have reads None.
    [Fact]
    public async Task PlainTodo_None()
    {
        (IRenderedComponent<TodoDialog> cut, _) = await Stored();

        Assert.Equal(["None", "None", "None"], new[] { "time", "repeat", "meeting" }.Select(n => Detail(cut, n)).ToArray());
    }

    // AC-10: a done todo is read-only, with its done time.
    [Fact]
    public async Task DoneTodo_ReadOnly()
    {
        await data.RefreshAsync();

        IRenderedComponent<TodoDialog> cut = Render(new TodoDetails(Item(done: new DateTime(2026, 10, 3, 12, 5, 0, DateTimeKind.Utc))));

        Assert.Empty(cut.FindAll("input"));
        Assert.Equal(["Due date", "Time", "Repeat", "Meeting", "Created", "Done"], Labels(cut));
        Assert.Equal("2026-10-29", Detail(cut, "due"));
        Assert.Equal("2026-10-03 13:05", Detail(cut, "done"));
        Assert.Equal(["Close"], Buttons(cut));
        Assert.Equal(ElementRefs.Id<TodoDialog, TodoDialog>(cut, "closeButton"), LastFocusId());

        await StaleClick.ClickAsync(cut, "button.cancel");

        Assert.Equal(1, closed);
    }

    // AC-5, AC-11: a note's todo is read-only and names its note; Show in note hands over the note and line.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NoteTodo_ReadOnly_ShowInNote(bool dated)
    {
        await data.RefreshAsync();
        NoteTodo todo = new NoteTodo("Projects/Big plan", 4, "call Anna", dated ? DesktopFixture.Today : null, "- GLATER call Anna");

        IRenderedComponent<TodoDialog> cut = Render(new TodoDetails(todo));

        Assert.Equal("call Anna", cut.Find(".todo-dialog-text").TextContent);
        Assert.Empty(cut.FindAll("input"));
        Assert.Equal(["Due date", "Note"], Labels(cut));
        Assert.Equal(dated ? "2026-10-29" : "None", Detail(cut, "due"));
        Assert.Equal("Projects/Big plan", Detail(cut, "note"));
        Assert.Equal(["Show in note", "Close"], Buttons(cut));
        Assert.Equal(ElementRefs.Id<TodoDialog, TodoDialog>(cut, "closeButton"), LastFocusId());

        await StaleClick.ClickAsync(cut, "button.show-in-note");

        Assert.Equal([("Projects/Big plan", 4)], shownInNote);
        Assert.Equal(0, closed);
    }

    // AC-2, AC-12: Save, and Enter in either field, save both values and close; the focus starts in the text field.
    [Theory]
    [InlineData(null)]
    [InlineData(Text)]
    [InlineData(Due)]
    public async Task Save_ByButtonOrEnter(string? enterIn)
    {
        (IRenderedComponent<TodoDialog> cut, TodoItem todo) = await Stored();
        Assert.Equal(ElementRefs.Id<TodoDialog, TodoDialog>(cut, "textField"), LastFocusId());
        await Type(cut, Text, "Call Bob");
        await Type(cut, Due, "2026-11-05");

        await (enterIn is null ? StaleClick.ClickAsync(cut, "button.confirm") : Press(cut, enterIn, "Enter"));

        cut.WaitForAssertion(() => Assert.Equal(1, closed), Wait);
        TodoItem stored = new TodoStore(data.Root).List().Single();
        Assert.Equal((todo.Id, "Call Bob", new DateOnly(2026, 11, 5)), (stored.Id, stored.Text, stored.Due));
    }

    // AC-12: the Enter that opened the dialog and is still held saves nothing.
    [Fact]
    public async Task HeldEnter_Ignored()
    {
        (IRenderedComponent<TodoDialog> cut, _) = await Stored();
        byte[] bytes = File.ReadAllBytes(TodosPath);
        await Type(cut, Text, "Call Bob");

        await StaleClick.KeyDownAsync(cut, Text, new KeyboardEventArgs { Key = "Enter", Repeat = true });

        Assert.Equal(0, closed);
        Assert.Equal(bytes, File.ReadAllBytes(TodosPath));
    }

    // AC-3, AC-6: a refused save says why, keeps the dialog and what was typed, and writes nothing.
    [Theory]
    [InlineData("", "2026-11-05", DesktopActions.EmptyTodoText)]
    [InlineData("   ", "2026-11-05", DesktopActions.EmptyTodoText)]
    [InlineData("Call Bob", "", DesktopActions.TodoDueInvalidText)]
    [InlineData("Call Bob", "2026-02-30", DesktopActions.TodoDueInvalidText)]
    [InlineData("201", "2026-11-05", null)]
    public async Task Refused_SaysWhy_KeepsTyped_WritesNothing(string text, string due, string? expected)
    {
        (IRenderedComponent<TodoDialog> cut, _) = await Stored();
        byte[] bytes = File.ReadAllBytes(TodosPath);
        string typed = text == "201" ? new string('a', DesktopActions.MaxTodoLength + 1) : text;
        await Type(cut, Text, typed);
        await Type(cut, Due, due);

        await StaleClick.ClickAsync(cut, "button.confirm");

        cut.WaitForAssertion(
            () => Assert.Equal(expected ?? DesktopActions.TodoTooLongText, cut.Find("p.red[role=alert]").TextContent), Wait);
        Assert.Equal(typed, cut.Find(Text).GetAttribute("value"));
        Assert.False(cut.Find("button.confirm").HasAttribute("disabled"));
        Assert.Equal(0, closed);
        Assert.Equal(bytes, File.ReadAllBytes(TodosPath));

        // The date kept its typed value too: with a good text and date the next save goes through.
        await Type(cut, Text, "Call Cleo");
        if (expected == DesktopActions.TodoDueInvalidText)
        {
            await Type(cut, Due, "2026-11-05");
        }

        await StaleClick.ClickAsync(cut, "button.confirm");
        cut.WaitForAssertion(() => Assert.Equal(1, closed), Wait);
        Assert.Equal(new DateOnly(2026, 11, 5), new TodoStore(data.Root).List().Single().Due);
    }

    // AC-4, AC-7: ticked by another window meanwhile.
    [Fact]
    public async Task ChangedElsewhere_SaysSo_KeepsTyped()
    {
        (IRenderedComponent<TodoDialog> cut, TodoItem todo) = await Stored();
        await Type(cut, Text, "Call Bob");
        new TodoStore(data.Root).Complete(todo);
        byte[] bytes = File.ReadAllBytes(TodosPath);

        await StaleClick.ClickAsync(cut, "button.confirm");

        cut.WaitForAssertion(
            () => Assert.Equal(DesktopActions.TodoEditChangedText, cut.Find("p.red[role=alert]").TextContent), Wait);
        Assert.Equal("Call Bob", cut.Find(Text).GetAttribute("value"));
        Assert.Equal(0, closed);
        Assert.Equal(bytes, File.ReadAllBytes(TodosPath));
    }

    // AC-12: Escape and Cancel close and write nothing.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EscapeOrCancel_Closes_WritesNothing(bool escape)
    {
        (IRenderedComponent<TodoDialog> cut, _) = await Stored();
        byte[] bytes = File.ReadAllBytes(TodosPath);
        await Type(cut, Text, "Call Bob");

        await (escape ? Press(cut, Text, "Escape") : StaleClick.ClickAsync(cut, "button.cancel"));

        Assert.Equal(1, closed);
        Assert.Equal(bytes, File.ReadAllBytes(TodosPath));
    }

    // AC-12: while a save runs both buttons are off and Escape does nothing.
    [Fact]
    public async Task WhileSaving_ButtonsOff_EscapeIgnored()
    {
        (IRenderedComponent<TodoDialog> cut, _) = await Stored();
        await Type(cut, Text, "Call Bob");
        using ManualResetEventSlim release = new ManualResetEventSlim();
        data.Actions!.BeforeWrite = () => release.Wait(Wait);

        Task save = StaleClick.ClickAsync(cut, "button.confirm");

        cut.WaitForAssertion(
            () => Assert.All(cut.FindAll(".dialog-buttons button"), b => Assert.True(b.HasAttribute("disabled"), b.OuterHtml)), Wait);
        await Press(cut, ".todo-dialog", "Escape");
        Assert.Equal(0, closed);

        release.Set();
        await save;
        cut.WaitForAssertion(() => Assert.Equal(1, closed), Wait);
        Assert.Equal("Call Bob", new TodoStore(data.Root).List().Single().Text);
    }

    // AC-13: the whole text stands above the field and follows it.
    [Fact]
    public async Task WholeText_FollowsTyping()
    {
        string text = string.Join(' ', Enumerable.Repeat("word", 40));
        (IRenderedComponent<TodoDialog> cut, _) = await Stored(text);
        Assert.Equal(text, cut.Find(".todo-dialog-text").TextContent);

        await Type(cut, Text, text + "!");

        Assert.Equal(text + "!", cut.Find(".todo-dialog-text").TextContent);
    }

    // AC-13: control characters are shown cleaned and markup as text; a field left alone keeps the stored text exactly.
    [Fact]
    public async Task HostileText_Cleaned_Encoded_StoredTextKept()
    {
        const string Hostile = "bell \u0007 <b>bold</b>\nnext\tline \u202E";
        (IRenderedComponent<TodoDialog> cut, _) = await Stored(Hostile);

        Assert.Empty(cut.FindAll("b"));
        Assert.Equal(SafeText.Clean(Hostile), cut.Find(".todo-dialog-text").TextContent);
        Assert.Equal(DesktopText.OneLine(Hostile), cut.Find(Text).GetAttribute("value"));
        Assert.DoesNotContain('\u0007', cut.Markup);

        await Type(cut, Due, "2026-11-05");
        await StaleClick.ClickAsync(cut, "button.confirm");

        cut.WaitForAssertion(() => Assert.Equal(1, closed), Wait);
        TodoItem stored = new TodoStore(data.Root).List().Single();
        Assert.Equal((Hostile, new DateOnly(2026, 11, 5)), (stored.Text, stored.Due));
    }

    // AC-13: a hostile meeting title and note name are cleaned too.
    [Fact]
    public async Task HostileMeetingAndNote_Cleaned()
    {
        await data.RefreshAsync();
        MeetingLink link = MeetingLink.For(MeetingCalendar.At("<i>x</i> \u0007", MeetingCalendar.SyncToday, "u-1"))!;

        IRenderedComponent<TodoDialog> stored = Render(new TodoDetails(Item(meeting: link)));
        IRenderedComponent<TodoDialog> note = Render(new TodoDetails(new NoteTodo("a \u202E b", 1, "t", null, "- GLATER t")));

        Assert.Empty(stored.FindAll("i"));
        Assert.Equal("<i>x</i> \uFFFD, 2026-10-29 11:00", Detail(stored, "meeting"));
        Assert.Equal("a \uFFFD b", Detail(note, "note"));
    }

    // AC-6: a stored text over the limit can get a new date.
    [Fact]
    public async Task LongStoredText_NewDate_Saved()
    {
        string text = new string('b', DesktopActions.MaxTodoLength + 50);
        (IRenderedComponent<TodoDialog> cut, _) = await Stored(text);
        await Type(cut, Due, "2026-11-05");

        await StaleClick.ClickAsync(cut, "button.confirm");

        cut.WaitForAssertion(() => Assert.Equal(1, closed), Wait);
        Assert.Equal(text, new TodoStore(data.Root).List().Single().Text);
    }
}
