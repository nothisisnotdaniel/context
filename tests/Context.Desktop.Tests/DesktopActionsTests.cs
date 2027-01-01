namespace Context.Tests;

public sealed class DesktopActionsTests : IDisposable
{
    private readonly DesktopFixture data = new();

    public void Dispose() => data.Dispose();

    // AC-1: a stored todo and a confirmation remove exactly that todo (by id), return Done with its text, refresh once.
    // 662 AC-9 / AC-6: a folder that is no LogSeq graph is refused without a plan; without the dialog's Confirmation the
    // import is refused and writes nothing.
    [Fact]
    public async Task LogseqImport_NoGraphOrNotConfirmed_Refused()
    {
        string empty = data.Outside("empty");
        Directory.CreateDirectory(empty);
        await data.RefreshAsync();

        LogseqPreview refused = await data.Actions!.PreviewLogseqImport(empty);

        Assert.Null(refused.Plan);
        Assert.Equal((ActionKind.Refused, DesktopActions.LogseqNotGraphText), (refused.Result.Kind, refused.Result.Text));
        LogseqPreview inside = await data.Actions.PreviewLogseqImport(data.Root);
        Assert.Equal(DesktopActions.LogseqInsideText, inside.Result.Text);

        string graph = data.Outside("graph");
        Directory.CreateDirectory(Path.Combine(graph, "pages"));
        File.WriteAllText(Path.Combine(graph, "pages", "New.md"), "n\n");
        LogseqPreview preview = await data.Actions.PreviewLogseqImport(graph);
        Assert.Equal("1 notes, 0 daily notes, 0 assets", preview.Result.Text);
        Assert.Equal(["New"], preview.Notes);

        LogseqImportReport report = await data.Actions.ImportLogseqGraph(preview.Plan!, null);

        Assert.Equal((ActionKind.Refused, ActionReason.NotConfirmed), (report.Result.Kind, report.Result.Reason));
        Assert.Equal(DesktopActions.LogseqNotConfirmedText, report.Result.Text);
        Assert.False(File.Exists(Path.Combine(data.Root, "New.md")));
    }

    [Fact]
    public async Task CompleteTodo_Matching_RemovesItAndRefreshesOnce()
    {
        data.AddTodo("First", DesktopFixture.Today);
        data.AddTodo("Second", DesktopFixture.Today.AddDays(1));
        data.AddTodo("Third", DesktopFixture.Today.AddDays(2));
        DesktopSnapshot before = await data.RefreshAsync();
        int builds = data.State!.Builds;

        ActionResult result = await data.Actions!.CompleteTodo(before.Todos[1]);

        Assert.Equal(ActionKind.Done, result.Kind);
        Assert.Equal(ActionReason.None, result.Reason);
        Assert.Equal("Second", result.Text);
        Assert.Equal(["First", "Third"], data.Todos!.List().Select(t => t.Text).ToArray());
        Assert.Equal(builds + 1, data.State.Builds);
        Assert.Equal(["First", "Third"], data.State.Snapshot!.Todos.Select(t => t.Text).ToArray());
    }

    // AC-1: the result never shows its raw text through formatting.
    [Fact]
    public void ActionResult_ToString_IsTypeName()
    {
        Assert.Equal("ActionResult", new ActionResult(ActionKind.Done, ActionReason.None, "secret").ToString());
    }

    // AC-2: a todo that is no longer stored (done elsewhere, or an id the file never had) leaves the file
    // byte-for-byte unchanged and is refused.
    [Fact]
    public async Task CompleteTodo_TodoGone_RefusedUnchanged()
    {
        data.AddTodo("First", DesktopFixture.Today);
        data.AddTodo("Second", DesktopFixture.Today.AddDays(1));
        DesktopSnapshot before = await data.RefreshAsync();
        data.Todos!.Complete(before.Todos[1]);
        SortedDictionary<string, string> files = Files();
        int builds = data.State!.Builds;

        ActionResult gone = await data.Actions!.CompleteTodo(before.Todos[1]);
        ActionResult unknown = await data.Actions.CompleteTodo(
            new TodoItem(Guid.NewGuid(), "First", before.Todos[0].Due, before.Todos[0].Created));

        AssertRefused(gone, ActionReason.Changed, "The todo list changed. Nothing was done.");
        AssertRefused(unknown, ActionReason.Changed, DesktopActions.TodosChangedText);
        Assert.Equal(files, Files());
        Assert.Equal(builds, data.State.Builds);
        Assert.Equal(["First"], data.Todos.List().Select(t => t.Text).ToArray());
    }

    // 940 AC-3: the shown todo's text or due date was changed elsewhere (same id) since render: refused with
    // TodosChangedText, both todo files byte for byte unchanged, the edited todo still listed.
    [Theory]
    [InlineData("\"Second\"", "\"Second edited\"", "Second edited")]
    [InlineData("\"2026-10-30\"", "\"2026-11-05\"", "Second")]
    public async Task CompleteTodo_EditedSinceRender_RefusedUnchanged(string from, string to, string listed)
    {
        data.AddTodo("First", DesktopFixture.Today);
        data.AddTodo("Second", DesktopFixture.Today.AddDays(1));
        DesktopSnapshot before = await data.RefreshAsync();
        string path = Path.Combine(data.Root, TodoStore.FileName);
        string json = File.ReadAllText(path);
        Assert.Contains(from, json);
        File.WriteAllText(path, json.Replace(from, to));
        SortedDictionary<string, string> files = Files();

        ActionResult result = await data.Actions!.CompleteTodo(before.Todos[1]);

        AssertRefused(result, ActionReason.Changed, DesktopActions.TodosChangedText);
        Assert.Equal(files, Files());
        Assert.Equal(["First", listed], data.Todos!.List().Select(t => t.Text).ToArray());
    }

    // AC-2: the list changed since render (a sooner todo now sits where the shown one was); the shown todo, found
    // by its id, is the one removed.
    [Fact]
    public async Task CompleteTodo_ListChangedSinceRender_RemovesTheShownTodo()
    {
        data.AddTodo("Later", DesktopFixture.Today.AddDays(3));
        DesktopSnapshot before = await data.RefreshAsync();
        data.AddTodo("Sooner", DesktopFixture.Today);

        ActionResult result = await data.Actions!.CompleteTodo(before.Todos[0]);

        Assert.Equal(ActionKind.Done, result.Kind);
        Assert.Equal("Later", result.Text);
        Assert.Equal(["Sooner"], data.Todos!.List().Select(t => t.Text).ToArray());
    }

    // AC-2: no todos.json at all: refused, and nothing is created.
    [Fact]
    public async Task CompleteTodo_NoFile_RefusedNothingCreated()
    {
        await data.RefreshAsync();
        SortedDictionary<string, string> files = Files();

        ActionResult result = await data.Actions!.CompleteTodo(
            new TodoItem(Guid.NewGuid(), "Gone", DesktopFixture.Today, DateTime.UnixEpoch));

        AssertRefused(result, ActionReason.Changed, DesktopActions.TodosChangedText);
        Assert.Equal(files, Files());
        Assert.False(File.Exists(Path.Combine(data.Root, TodoStore.FileName)));
    }

    // AC-3: an unparsable todos.json fails with the console's text and stays as it is.
    [Theory]
    [InlineData("[ {")]
    [InlineData("null")]
    [InlineData("[{\"text\":\"no due\"}]")]
    public async Task CompleteTodo_Unreadable_FailedUnchanged(string json)
    {
        data.WriteFile(TodoStore.FileName, json);
        await data.RefreshAsync();
        SortedDictionary<string, string> files = Files();

        ActionResult result = await data.Actions!.CompleteTodo(
            new TodoItem(Guid.NewGuid(), "x", DesktopFixture.Today, DateTime.UnixEpoch));

        Assert.Equal(ActionKind.Failed, result.Kind);
        Assert.Equal(ActionReason.Unreadable, result.Reason);
        Assert.Equal(
            "Can't read todos.json, so nothing was changed. Fix or move the file and try again.", result.Text);
        Assert.Equal(files, Files());
    }

    // AC-4: a call made while another action runs is refused as Busy; the first one still finishes.
    [Fact]
    public async Task CompleteTodo_WhileRunning_SecondRefusedBusy()
    {
        data.AddTodo("First", DesktopFixture.Today);
        data.AddTodo("Second", DesktopFixture.Today);
        DesktopSnapshot before = await data.RefreshAsync();
        using ManualResetEventSlim entered = new ManualResetEventSlim();
        using ManualResetEventSlim release = new ManualResetEventSlim();
        data.Actions!.BeforeWrite = () =>
        {
            entered.Set();
            release.Wait(TimeSpan.FromSeconds(10));
        };

        Task<ActionResult> first = data.Actions.CompleteTodo(before.Todos[0]);
        Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));
        ActionResult second = await data.Actions.CompleteTodo(before.Todos[1]);
        release.Set();
        ActionResult firstResult = await first;

        AssertRefused(second, ActionReason.Busy, DesktopActions.BusyText);
        Assert.Equal(ActionKind.Done, firstResult.Kind);
        Assert.Equal(["Second"], data.Todos!.List().Select(t => t.Text).ToArray());

        data.Actions.BeforeWrite = null;
        ActionResult third = await data.Actions.CompleteTodo(data.Todos.List()[0]);
        Assert.Equal(ActionKind.Done, third.Kind);
    }

    // AC-5 / never throws: a null expected item and a throwing hook both come back as results, not exceptions.
    [Fact]
    public async Task CompleteTodo_NullExpectedOrHookThrows_NoException()
    {
        data.AddTodo("First", DesktopFixture.Today);
        await data.RefreshAsync();
        SortedDictionary<string, string> files = Files();

        ActionResult nullExpected = await data.Actions!.CompleteTodo(null!);
        data.Actions.BeforeWrite = () => throw new InvalidOperationException("secret detail");
        ActionResult thrown = await data.Actions.CompleteTodo(data.Todos!.List()[0]);

        AssertRefused(nullExpected, ActionReason.Changed, DesktopActions.TodosChangedText);
        Assert.Equal(ActionKind.Failed, thrown.Kind);
        Assert.Equal(DesktopActions.FailedText, thrown.Text);
        Assert.Equal(files, Files());
    }

    // 132 AC-5: a leftover key file of the removed feature refuses nothing: adding and completing a todo work.
    [Fact]
    public async Task WithALeftoverKeyFile_AddAndCompleteTodoSucceed()
    {
        string key = Path.Combine(data.Root, RemovedFeature.KeyFileName);
        data.WriteFile(RemovedFeature.KeyFileName, "{}");
        await data.RefreshAsync();

        ActionResult added = await data.Actions!.AddTodo("Buy milk", DesktopFixture.Today);
        string written = File.ReadAllText(Path.Combine(data.Root, TodoStore.FileName));
        ActionResult completed = await data.Actions.CompleteTodo(data.Todos!.List()[0]);

        Assert.Equal(ActionKind.Done, added.Kind);
        Assert.StartsWith("[", written.TrimStart());
        Assert.Contains("Buy milk", written);
        Assert.Equal(ActionKind.Done, completed.Kind);
        Assert.Empty(data.Todos.List());
        Assert.Equal("{}", File.ReadAllText(key));
    }

    private static void AssertRefused(ActionResult result, ActionReason reason, string text)
    {
        Assert.Equal(ActionKind.Refused, result.Kind);
        Assert.Equal(reason, result.Reason);
        Assert.Equal(text, result.Text);
    }

    // context.db* is the tag index the state's refresh keeps; it is not user data.
    private SortedDictionary<string, string> Files() => FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName, TodoStore.LockFileName);

    // 287 AC-6: AddMeetingTodo stores the trimmed text due on the appointment's date, tied to it; the result's NextDue
    // is that date.
    [Fact]
    public async Task AddMeetingTodo_StoresTodoTiedToTheAppointment()
    {
        await data.RefreshAsync();
        Appointment sync = MeetingCalendar.At("Sync", MeetingCalendar.SyncToday.AddDays(7), MeetingCalendar.SyncUid);

        ActionResult result = await data.Actions!.AddMeetingTodo(sync, "  Bring budget  ");

        Assert.Equal(ActionKind.Done, result.Kind);
        Assert.Equal("Bring budget", result.Text);
        Assert.Equal(new DateOnly(2026, 11, 5), result.NextDue);
        TodoItem added = Assert.Single(data.Todos!.List());
        Assert.Equal("Bring budget", added.Text);
        Assert.Equal(new DateOnly(2026, 11, 5), added.Due);
        Assert.Equal(MeetingCalendar.SyncLink(1), added.Meeting);
        Assert.Null(added.Time);
        Assert.Null(added.Repeat);
    }

    // 287 AC-4/AC-8: an appointment without a UID, a blank text and a too long text are refused and write nothing.
    [Fact]
    public async Task AddMeetingTodo_NoUidOrBadText_RefusedNothingWritten()
    {
        await data.RefreshAsync();
        Appointment sync = MeetingCalendar.At("Sync", MeetingCalendar.SyncToday, MeetingCalendar.SyncUid);

        ActionResult noUid = await data.Actions!.AddMeetingTodo(MeetingCalendar.At("Plain", MeetingCalendar.SyncToday, null), "x");
        ActionResult longUid = await data.Actions.AddMeetingTodo(
            MeetingCalendar.At("Sync", MeetingCalendar.SyncToday, new string('u', MeetingLink.MaxUidLength + 1)), "x");
        ActionResult blank = await data.Actions.AddMeetingTodo(sync, "   ");
        ActionResult tooLong = await data.Actions.AddMeetingTodo(sync, new string('x', DesktopActions.MaxTodoLength + 1));

        Assert.Equal((ActionKind.Refused, ActionReason.Invalid, "This appointment can't hold todos."), (noUid.Kind, noUid.Reason, noUid.Text));
        Assert.Equal("This appointment can't hold todos.", longUid.Text);
        Assert.Equal(DesktopActions.EmptyTodoText, blank.Text);
        Assert.Equal(DesktopActions.TodoTooLongText, tooLong.Text);
        Assert.False(File.Exists(Path.Combine(data.Root, "todos.json")));
    }

    // 287 AC-3/AC-9: TieTodo moves an open todo to the appointment: due its date (the result's NextDue), time kept.
    [Fact]
    public async Task TieTodo_Open_TiesAndMovesDue()
    {
        TodoItem todo = MeetingCalendar.Store(data).Add("Later", DesktopFixture.Today.AddDays(3), null, new TimeOnly(9, 30));
        await data.RefreshAsync();

        ActionResult result = await data.Actions!.TieTodo(
            todo.Id, MeetingCalendar.At("Sync", MeetingCalendar.SyncToday.AddDays(7), MeetingCalendar.SyncUid));

        Assert.Equal((ActionKind.Done, "Later", new DateOnly(2026, 11, 5)), (result.Kind, result.Text, result.NextDue));
        TodoItem tied = Assert.Single(data.Todos!.List());
        Assert.Equal(new DateOnly(2026, 11, 5), tied.Due);
        Assert.Equal(new TimeOnly(9, 30), tied.Time);
        Assert.Equal(MeetingCalendar.SyncLink(1), tied.Meeting);
        Assert.Equal(tied.Meeting, Assert.Single(data.State!.Snapshot!.Todos).Meeting);
    }

    // 287 AC-11: TieTodo on a done or unknown todo is the changed line and leaves the file's bytes; an appointment
    // without a UID is refused the same way.
    [Fact]
    public async Task TieTodo_DoneUnknownOrNoUid_RefusedNothingWritten()
    {
        TodoStore store = MeetingCalendar.Store(data);
        TodoItem done = store.Add("Done", DesktopFixture.Today);
        TodoItem open = store.Add("Open", DesktopFixture.Today);
        store.Complete(done);
        await data.RefreshAsync();
        string path = Path.Combine(data.Root, "todos.json");
        byte[] before = File.ReadAllBytes(path);
        Appointment sync = MeetingCalendar.At("Sync", MeetingCalendar.SyncToday, MeetingCalendar.SyncUid);

        ActionResult doneResult = await data.Actions!.TieTodo(done.Id, sync);
        ActionResult unknown = await data.Actions.TieTodo(Guid.NewGuid(), sync);
        ActionResult noUid = await data.Actions.TieTodo(open.Id, MeetingCalendar.At("Plain", MeetingCalendar.SyncToday, null));

        Assert.Equal(
            (ActionKind.Refused, ActionReason.Changed, "The todo list changed. Nothing was moved."),
            (doneResult.Kind, doneResult.Reason, doneResult.Text));
        Assert.Equal("The todo list changed. Nothing was moved.", unknown.Text);
        Assert.Equal((ActionKind.Refused, "This appointment can't hold todos."), (noUid.Kind, noUid.Text));
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    // Job 584 AC-2: New note, New subpage and a link to a missing note flag the note; the file holds only its title.
    [Fact]
    public async Task Create_FlagsTheNewNote()
    {
        data.WriteNote("Plan", "# Plan\n");
        await data.RefreshAsync();

        Assert.Equal(ActionKind.Done, (await data.Actions!.CreateNote("Ideas").WaitAsync(Wait)).Kind);
        Assert.Equal(ActionKind.Done, (await data.Actions.CreateSubpage("Plan", "Sub").WaitAsync(Wait)).Kind);
        Assert.Equal(ActionKind.Done, (await data.Actions.CreateLinkedNote("Topic").WaitAsync(Wait)).Kind);

        Assert.Equal(["Ideas", "Plan/Sub", "Topic"], Outline());
        Assert.Equal("# Ideas\n", File.ReadAllText(Path.Combine(data.Root, "Ideas.md")));
        Assert.Equal("# Sub\n", File.ReadAllText(Path.Combine(data.Root, "Plan", "Sub.md")));
        Assert.Equal("# Topic\n", File.ReadAllText(Path.Combine(data.Root, "Topic.md")));
        Assert.True(data.State!.IsOutline("Ideas"));
        Assert.False(data.State.IsOutline("Plan"));
    }

    // Job 584 AC-2: a note from a template or an appointment is not flagged; a refused create flags nothing.
    [Fact]
    public async Task Create_TemplateAppointmentOrRefused_NotFlagged()
    {
        string template = Path.Combine(data.Root, NoteTemplates.FolderName, "Meeting.md");
        Directory.CreateDirectory(Path.GetDirectoryName(template)!);
        File.WriteAllText(template, "Agenda\n");
        data.WriteNote("Plan", "# Plan\n");
        await data.RefreshAsync();

        Assert.Equal(ActionKind.Done, (await data.Actions!.CreateNoteFromTemplate("Sync", "Meeting.md").WaitAsync(Wait)).Kind);
        Appointment budget = new Appointment(
            "Budget", null, new DateTime(2026, 10, 29, 11, 0, 0), new DateTime(2026, 10, 29, 12, 0, 0), false);
        Assert.Equal(ActionKind.Done, (await data.Actions.CreateAppointmentNote(budget, "Follow-up").WaitAsync(Wait)).Kind);
        Assert.Equal(ActionKind.Refused, (await data.Actions.CreateNote("plan").WaitAsync(Wait)).Kind);

        Assert.False(File.Exists(OutlinePath));
    }

    // Job 584 AC-2: rename and move carry the flag (subpages too); delete, merge and seal drop it.
    [Fact]
    public async Task RenameMoveDeleteMergeSeal_CarryOrDropTheFlag()
    {
        data.Keys = FakeKeyStore.Ready();
        foreach (string name in new[] { "A", "C", "Gone", "Target", "Source", "Secret" })
        {
            data.WriteNote(name, "# " + name + "\n");
        }

        data.WriteFile(Path.Combine("A", "Sub.md"), "# Sub\n");
        new OutlineNotesStore(data.Root).Write(["A", "A/Sub", "Gone", "Source", "Secret", "Target"]);
        await data.RefreshAsync();

        Assert.Equal(ActionKind.Done, (await data.Actions!.RenameNote("A", "D", null).WaitAsync(Wait)).Kind);
        Assert.Equal(["D", "D/Sub", "Gone", "Source", "Secret", "Target"], Outline());
        Assert.Equal(ActionKind.Done, (await data.Actions.MoveNote("D", "C").WaitAsync(Wait)).Kind);
        Assert.Equal(["C/D", "C/D/Sub", "Gone", "Source", "Secret", "Target"], Outline());
        Assert.True(data.State!.IsOutline("C/D/Sub"));

        Assert.Equal(ActionKind.Done, (await data.Actions.DeleteNote("Gone", new Confirmation()).WaitAsync(Wait)).Kind);
        Assert.Equal(
            ActionKind.Done,
            (await data.Actions.MergeNotes("Target", "Source", new Confirmation()).WaitAsync(Wait)).Kind);
        Assert.Equal(ActionKind.Done, (await data.Actions.MarkSensitive("Secret", new Confirmation()).WaitAsync(Wait)).Kind);

        Assert.Equal(["C/D", "C/D/Sub", "Target"], Outline());
        Assert.False(data.State.IsOutline("Secret"));
    }

    // Job 584 AC-13: SetOutline makes an empty note an outline note and back; the file is never touched.
    [Fact]
    public async Task SetOutline_EmptyNote_OnAndOff()
    {
        data.WriteNote("Plan", "# Plan\n\n");
        await data.RefreshAsync();

        ActionResult on = await data.Actions!.SetOutline("Plan", true).WaitAsync(Wait);
        ActionResult again = await data.Actions.SetOutline("Plan", true).WaitAsync(Wait);

        Assert.Equal((ActionKind.Done, ActionReason.None), (on.Kind, on.Reason));
        Assert.Equal((ActionKind.Done, ActionReason.Unchanged), (again.Kind, again.Reason));
        Assert.Equal(["Plan"], Outline());
        Assert.True(data.State!.IsOutline("Plan"));

        data.WriteNote("Plan", "# Plan\n- a\n");
        ActionResult off = await data.Actions.SetOutline("Plan", false).WaitAsync(Wait);

        Assert.Equal((ActionKind.Done, ActionReason.None), (off.Kind, off.Reason));
        Assert.Empty(Outline());
        Assert.False(data.State.IsOutline("Plan"));
        Assert.Equal("# Plan\n- a\n", File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
    }

    // Job 584 AC-13: a note with text, a missing or invalid name is refused; a broken file fails and stays as it is.
    [Fact]
    public async Task SetOutline_Refusals_AndBrokenFile()
    {
        data.WriteNote("Plan", "# Plan\ntext\n");
        data.WriteNote("Empty", "# Empty\n");
        await data.RefreshAsync();

        AssertRefused(
            await data.Actions!.SetOutline("Plan", true).WaitAsync(Wait),
            ActionReason.Invalid,
            DesktopActions.OutlineNotEmptyText("Plan"));
        AssertRefused(
            await data.Actions.SetOutline("Missing", true).WaitAsync(Wait),
            ActionReason.Missing,
            DesktopActions.OutlineMissingText("Missing"));
        AssertRefused(
            await data.Actions.SetOutline("../x", true).WaitAsync(Wait),
            ActionReason.Invalid,
            DesktopActions.OutlineMissingText("../x"));
        Assert.False(File.Exists(OutlinePath));

        File.WriteAllText(OutlinePath, "{ broken");
        ActionResult failed = await data.Actions.SetOutline("Empty", true).WaitAsync(Wait);

        Assert.Equal((ActionKind.Failed, DesktopActions.OutlineWriteFailedText), (failed.Kind, failed.Text));
        Assert.Equal("{ broken", File.ReadAllText(OutlinePath));
        Assert.False(data.State!.IsOutline("Empty"));
    }

    // Job 587 AC-8: SetCollapsed stores a plain note's paths (sorted, distinct), writes only when they differ, an empty
    // list removes the entry, CollapsedOf follows and no Changed is raised; the note's file is never written.
    [Fact]
    public async Task SetCollapsed_PlainNote_StoresOnlyWhenChanged()
    {
        data.WriteNote("Plan", "# Plan\n- a\n  - b\n");
        await data.RefreshAsync();
        int changed = 0;
        data.State!.Changed += () => Interlocked.Increment(ref changed);

        ActionResult set = await data.Actions!.SetCollapsed("Plan", ["0.1", "0.0", "0.1"]).WaitAsync(Wait);
        DateTime written = File.GetLastWriteTimeUtc(CollapsedPath);
        File.SetLastWriteTimeUtc(CollapsedPath, written.AddDays(-1));
        ActionResult again = await data.Actions.SetCollapsed("Plan", ["0.0", "0.1"]).WaitAsync(Wait);

        Assert.Equal((ActionKind.Done, ActionReason.None, "Plan"), (set.Kind, set.Reason, set.Text));
        Assert.Equal((ActionKind.Done, ActionReason.Unchanged), (again.Kind, again.Reason));
        Assert.Equal(written.AddDays(-1), File.GetLastWriteTimeUtc(CollapsedPath));
        Assert.Equal("{\"notes\":{\"Plan\":[\"0.0\",\"0.1\"]}}\n", File.ReadAllText(CollapsedPath));
        Assert.Equal(["0.0", "0.1"], data.State.CollapsedOf("Plan"));

        ActionResult cleared = await data.Actions.SetCollapsed("Plan", []).WaitAsync(Wait);

        Assert.Equal((ActionKind.Done, ActionReason.None), (cleared.Kind, cleared.Reason));
        Assert.Equal("{\"notes\":{}}\n", File.ReadAllText(CollapsedPath));
        Assert.Empty(data.State.CollapsedOf("Plan"));
        Assert.Equal(0, Volatile.Read(ref changed));
        Assert.Equal("# Plan\n- a\n  - b\n", File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(CollapsedPath));
        }
    }

    // Job 587 AC-8: a sensitive, missing or invalid note and invalid paths are refused and nothing is written; a broken
    // file gives Failed with the fixed text and keeps its bytes.
    [Fact]
    public async Task SetCollapsed_Refusals_AndBrokenFile()
    {
        data.Keys = FakeKeyStore.Ready();
        data.WriteNote("Plan", "# Plan\n- a\n  - b\n");
        data.WriteSensitive("Secret", "# Secret\n- a\n  - b\n");
        await data.RefreshAsync();

        AssertRefused(
            await data.Actions!.SetCollapsed("Secret", ["0.0"]).WaitAsync(Wait),
            ActionReason.Missing,
            DesktopActions.CollapsedMissingText("Secret"));
        AssertRefused(
            await data.Actions.SetCollapsed("Missing", ["0.0"]).WaitAsync(Wait),
            ActionReason.Missing,
            DesktopActions.CollapsedMissingText("Missing"));
        AssertRefused(
            await data.Actions.SetCollapsed("../x", ["0.0"]).WaitAsync(Wait),
            ActionReason.Invalid,
            DesktopActions.CollapsedMissingText("../x"));
        AssertRefused(
            await data.Actions.SetCollapsed("Plan", ["0..1"]).WaitAsync(Wait),
            ActionReason.Invalid,
            DesktopActions.CollapsedInvalidText);
        Assert.False(File.Exists(CollapsedPath));
        Assert.Empty(data.State!.CollapsedOf("Secret"));

        File.WriteAllText(CollapsedPath, "{ broken");
        ActionResult failed = await data.Actions.SetCollapsed("Plan", ["0.0"]).WaitAsync(Wait);

        Assert.Equal((ActionKind.Failed, DesktopActions.CollapsedWriteFailedText), (failed.Kind, failed.Text));
        Assert.Equal("{ broken", File.ReadAllText(CollapsedPath));
        Assert.Empty(data.State.CollapsedOf("Plan"));
        Assert.Empty(Directory.GetFiles(data.Root, ".collapsed-bullets.json.*"));
    }

    // Job 926 AC-1, AC-7: rename and move carry the collapsed entries (subpages too) and CollapsedOf follows; delete
    // (plain and sensitive) and merge drop them.
    [Fact]
    public async Task RenameMoveDeleteMergeSensitive_CarryOrDropCollapsed()
    {
        data.Keys = FakeKeyStore.Ready();
        foreach (string name in new[] { "A", "C", "Gone", "Target", "Source" })
        {
            data.WriteNote(name, "# " + name + "\n- a\n  - b\n");
        }

        data.WriteFile(Path.Combine("A", "Sub.md"), "# Sub\n- a\n  - b\n");
        data.WriteSensitive("Secret", "# Secret\n- a\n  - b\n");
        File.WriteAllText(
            CollapsedPath,
            "{\"notes\":{\"A\":[\"0.1\"],\"A/Sub\":[\"0.2\"],\"Gone\":[\"0.3\"],\"Secret\":[\"0.6\"],"
                + "\"Source\":[\"0.4\"],\"Target\":[\"0.5\"]}}\n");
        await data.RefreshAsync();

        Assert.Equal(ActionKind.Done, (await data.Actions!.RenameNote("A", "D", null).WaitAsync(Wait)).Kind);
        Assert.Equal(
            "{\"notes\":{\"D\":[\"0.1\"],\"D/Sub\":[\"0.2\"],\"Gone\":[\"0.3\"],\"Secret\":[\"0.6\"],"
                + "\"Source\":[\"0.4\"],\"Target\":[\"0.5\"]}}\n",
            File.ReadAllText(CollapsedPath));
        Assert.Equal(["0.1"], data.State!.CollapsedOf("D"));
        Assert.Empty(data.State.CollapsedOf("A"));

        Assert.Equal(ActionKind.Done, (await data.Actions.MoveNote("D", "C").WaitAsync(Wait)).Kind);
        Assert.Equal(["0.1"], data.State.CollapsedOf("C/D"));
        Assert.Equal(["0.2"], data.State.CollapsedOf("C/D/Sub"));
        Assert.Empty(data.State.CollapsedOf("D"));

        Assert.Equal(ActionKind.Done, (await data.Actions.DeleteNote("Gone", new Confirmation()).WaitAsync(Wait)).Kind);
        Assert.Equal(
            ActionKind.Done,
            (await data.Actions.MergeNotes("Target", "Source", new Confirmation()).WaitAsync(Wait)).Kind);
        Assert.Equal(
            "{\"notes\":{\"C/D\":[\"0.1\"],\"C/D/Sub\":[\"0.2\"],\"Secret\":[\"0.6\"],\"Target\":[\"0.5\"]}}\n",
            File.ReadAllText(CollapsedPath));

        Assert.Equal(ActionKind.Done, (await data.Actions.DeleteNote("Secret", new Confirmation()).WaitAsync(Wait)).Kind);

        Assert.Equal(
            "{\"notes\":{\"C/D\":[\"0.1\"],\"C/D/Sub\":[\"0.2\"],\"Target\":[\"0.5\"]}}\n",
            File.ReadAllText(CollapsedPath));
        Assert.Equal(["0.1"], data.State.CollapsedOf("C/D"));
        Assert.Equal(["0.2"], data.State.CollapsedOf("C/D/Sub"));
        Assert.Equal(["0.5"], data.State.CollapsedOf("Target"));
        foreach (string gone in new[] { "Gone", "Source", "Secret" })
        {
            Assert.Empty(data.State.CollapsedOf(gone));
        }

        Assert.Empty(Directory.GetFiles(data.Root, ".collapsed-bullets.json.*"));
    }

    // Job 926 AC-8: with a broken collapsed-bullets.json a rename, move, delete and merge still succeed, the file's
    // bytes stay as they were and no temp file is left.
    [Fact]
    public async Task RenameMoveDeleteMerge_BrokenCollapsedFile_SucceedAndKeepBytes()
    {
        foreach (string name in new[] { "A", "C", "Gone", "Target", "Source" })
        {
            data.WriteNote(name, "# " + name + "\n");
        }

        File.WriteAllText(CollapsedPath, "{ broken");
        await data.RefreshAsync();

        Assert.Equal(ActionKind.Done, (await data.Actions!.RenameNote("A", "D", null).WaitAsync(Wait)).Kind);
        Assert.Equal(ActionKind.Done, (await data.Actions.MoveNote("D", "C").WaitAsync(Wait)).Kind);
        Assert.Equal(ActionKind.Done, (await data.Actions.DeleteNote("Gone", new Confirmation()).WaitAsync(Wait)).Kind);
        Assert.Equal(
            ActionKind.Done,
            (await data.Actions.MergeNotes("Target", "Source", new Confirmation()).WaitAsync(Wait)).Kind);

        Assert.Equal("{ broken", File.ReadAllText(CollapsedPath));
        Assert.Empty(Directory.GetFiles(data.Root, ".collapsed-bullets.json.*"));
        Assert.True(File.Exists(Path.Combine(data.Root, "C", "D.md")));
        Assert.False(File.Exists(Path.Combine(data.Root, "Gone.md")));
        Assert.False(File.Exists(Path.Combine(data.Root, "Source.md")));
    }

    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private string CollapsedPath => Path.Combine(data.Root, CollapsedBulletsStore.FileName);

    // 1181 ----------------------------------------------------------------------------------------------------

    private const string DailyLine = "template-for:: daily notes\n";

    private const string SecondA =
        "Template A is already for daily notes, and a graph has only one. Change or remove the template-for:: daily notes line.";

    // A template below the templates note, which has only its heading, as NoteTemplates.Save makes it.
    private void WriteTemplate(string title, string text)
    {
        data.WriteNote(NoteTemplates.FolderName, "# " + NoteTemplates.FolderName + "\n");
        WriteNested(Path.Combine(NoteTemplates.FolderName, title), text);
    }

    private void WriteNested(string name, string text)
    {
        string path = Path.Combine(data.Root, name + ".md");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private SortedDictionary<string, string> AllFiles() => FileSnapshot.Take(data.Root, TagIndex.FileName, TodoStore.LockFileName);

    private void AssertSecondRefused(ActionResult result, SortedDictionary<string, string> before)
    {
        Assert.Equal((ActionKind.Refused, ActionReason.SecondTemplate, SecondA), (result.Kind, result.Reason, result.Text));
        Assert.Equal(before, AllFiles());
    }

    // 1181 AC-1: the daily note opened in the app is the filled template; no problem.
    [Fact]
    public async Task OpenDailyNote_WithTemplate_CreatesFromIt()
    {
        data.AddTodo("call Anna", DesktopFixture.Today);
        WriteTemplate("Day", DailyLine + "# {{date}}\n## Plan\n{{todos}}\n");
        SortedDictionary<string, string> template = FileSnapshot.Take(Path.Combine(data.Root, NoteTemplates.FolderName));
        await data.RefreshAsync();

        ActionResult result = await data.Actions!.OpenDailyNote();

        Assert.Equal((ActionKind.Done, "2026-10-29", null), (result.Kind, result.Text, result.TemplateProblem));
        Assert.Equal("# 2026-10-29\n## Plan\n- call Anna\n", File.ReadAllText(Path.Combine(data.Root, "2026-10-29.md")));
        Assert.Equal(template, FileSnapshot.Take(Path.Combine(data.Root, NoteTemplates.FolderName)));
    }

    // 1181 AC-4, AC-10: two templates written straight to the folder: the standard note, and the problem text.
    [Fact]
    public async Task OpenDailyNote_TwoTemplates_StandardNoteAndProblem()
    {
        WriteTemplate("A", DailyLine);
        WriteTemplate("B", DailyLine);
        await data.RefreshAsync();

        ActionResult result = await data.Actions!.OpenDailyNote();

        Assert.Equal((ActionKind.Done, "2026-10-29"), (result.Kind, result.Text));
        Assert.Equal("Templates A and B are both for daily notes, so 2026-10-29 got the standard sections.", result.TemplateProblem);
        Assert.StartsWith("# 2026-10-29\n- ## Appointments\n", File.ReadAllText(Path.Combine(data.Root, "2026-10-29.md")), StringComparison.Ordinal);
    }

    // 1181 AC-1, AC-7: the start note gets the template, and a problem waits in the state for Main.
    [Fact]
    public async Task AutoOpenToday_Template_AndProblemOffered()
    {
        WriteTemplate("Day", DailyLine + "# {{date}}\nfrom template\n");
        await data.RefreshAsync();

        ActionResult result = await data.Actions!.AutoOpenToday();

        Assert.Equal(ActionKind.Done, result.Kind);
        Assert.Equal("# 2026-10-29\nfrom template\n", File.ReadAllText(Path.Combine(data.Root, "2026-10-29.md")));
        Assert.Null(data.State!.TakeStartProblem());

        data.LocalNow = data.LocalNow.AddDays(1);
        WriteTemplate("W", "template-for:: weekly notes\n");
        File.Delete(Path.Combine(data.Root, NoteTemplates.FolderName, "Day.md"));
        await data.Actions.AutoOpenToday();

        Assert.Equal(
            "Template W is for something Context doesn't know, so 2026-10-30 got the standard sections.",
            data.State.TakeStartProblem());
    }

    // 1181: a day's end or standup says the template problem in place of its success text, and after a failure's.
    [Fact]
    public void DayEndStatusText_TemplateProblem_ReplacesSuccess_FollowsFailure()
    {
        ActionResult done = new ActionResult(ActionKind.Done, ActionReason.None, "Done.");
        ActionResult failed = new ActionResult(ActionKind.Done, ActionReason.WriteFailed, "Failed.");

        Assert.Equal("Done.", DesktopActions.DayEndStatusText(done, true));
        Assert.Equal("Why.", DesktopActions.DayEndStatusText(done with { TemplateProblem = "Why." }, true));
        Assert.Equal("Failed.", DesktopActions.DayEndStatusText(failed, false));
        Assert.Equal("Failed. Why.", DesktopActions.DayEndStatusText(failed with { TemplateProblem = "Why." }, false));
    }

    // 1181 AC-7: the desktop texts keep the names; the status bar cleans them.
    [Fact]
    public void DailyTemplateText_EveryKind()
    {
        Assert.Equal(
            "Can't read templates a, b and c, so d got the standard sections.",
            DesktopActions.DailyTemplateText(new DailyTemplateProblem(DailyTemplateKind.Unreadable, ["a", "b", "c"], "d")));
        Assert.Equal(
            "Templates a, b and c are all for daily notes, so d got the standard sections.",
            DesktopActions.DailyTemplateText(new DailyTemplateProblem(DailyTemplateKind.Several, ["a", "b", "c"], "d")));
        Assert.Equal(
            "Templates a and b are for something Context doesn't know, so d got the standard sections.",
            DesktopActions.DailyTemplateText(new DailyTemplateProblem(DailyTemplateKind.UnknownValue, ["a", "b"], "d")));
        Assert.Equal(
            "Can't read template a, so d got the standard sections.",
            DesktopActions.DailyTemplateText(new DailyTemplateProblem(DailyTemplateKind.Unreadable, ["a"], "d")));
        Assert.Equal(
            "templates is sensitive, so its templates can't be used and d got the standard sections.",
            DesktopActions.DailyTemplateText(new DailyTemplateProblem(DailyTemplateKind.TemplatesSensitive, [], "d")));
        Assert.Equal(SecondA, DesktopActions.SecondTemplateText("A"));
    }

    // 1181 AC-5, AC-9: a save and an auto save that add the line to a second template are refused, nothing written.
    [Fact]
    public async Task SaveNote_SecondTemplate_Refused()
    {
        WriteTemplate("A", DailyLine);
        WriteTemplate("B", "plain\n");
        await data.RefreshAsync();
        EditableNote opened = (await data.State!.ReadForEdit("templates/B"))!;
        SortedDictionary<string, string> before = AllFiles();

        AssertSecondRefused(await data.Actions!.SaveNote(opened, DailyLine + "plain\n"), before);
        AssertSecondRefused(await data.Actions.SaveNote(opened, DailyLine + "plain\n", auto: true), before);
        Assert.Equal(ActionKind.Done, (await data.Actions.SaveNote(opened, "plain, changed\n", auto: true)).Kind);
    }

    // 1181 AC-5: a declaring note outside templates and an edit of one of two templates are not refused.
    [Fact]
    public async Task SaveNote_OutsideTemplatesOrOneOfTwo_Saved()
    {
        WriteTemplate("A", DailyLine);
        WriteTemplate("B", DailyLine);
        data.WriteNote("Notes", "n\n");
        await data.RefreshAsync();

        EditableNote notes = (await data.State!.ReadForEdit("Notes"))!;
        Assert.Equal(ActionKind.Done, (await data.Actions!.SaveNote(notes, DailyLine + "n\n")).Kind);
        EditableNote a = (await data.State.ReadForEdit("templates/A"))!;
        Assert.Equal(ActionKind.Done, (await data.Actions.SaveNote(a, DailyLine + "changed\n")).Kind);
        Assert.Equal(DailyLine + "changed\n", File.ReadAllText(Path.Combine(data.Root, "templates", "A.md")));
    }

    // 1181 AC-5, AC-9: restoring a version that declares, while another template does, is refused.
    [Fact]
    public async Task RestoreVersion_SecondTemplate_Refused()
    {
        WriteTemplate("B", DailyLine + "old\n");
        await data.RefreshAsync();
        EditableNote opened = (await data.State!.ReadForEdit("templates/B"))!;
        ActionResult saved = await data.Actions!.SaveNote(opened, "new\n");
        Assert.True(data.Notes!.TryFind("templates/B", out NoteInfo? note));
        string id = Assert.Single(data.State.HistoryStore.Versions(note!)).Id;
        WriteTemplate("A", DailyLine);
        SortedDictionary<string, string> before = AllFiles();

        AssertSecondRefused(await data.Actions.RestoreVersion("templates/B", id, saved.Note!, new Confirmation()), before);
    }

    // 1181 AC-5, AC-9: a merge whose target in templates would declare a second time is refused.
    [Fact]
    public async Task MergeNotes_SecondTemplate_Refused()
    {
        WriteTemplate("A", DailyLine);
        WriteTemplate("B", "b\n");
        data.WriteNote("Old", DailyLine + "old\n");
        await data.RefreshAsync();
        SortedDictionary<string, string> before = AllFiles();

        AssertSecondRefused(await data.Actions!.MergeNotes("templates/B", "Old", new Confirmation()), before);
    }

    // 1181 AC-5, AC-9: renaming a note with declaring subpages to templates is refused before any question.
    [Fact]
    public async Task RenameNote_ToTemplatesWithTwoDeclaringSubpages_Refused()
    {
        data.WriteNote("Stuff", "# Stuff\n");
        WriteNested(Path.Combine("Stuff", "A"), DailyLine);
        WriteNested(Path.Combine("Stuff", "B"), DailyLine);
        await data.RefreshAsync();
        SortedDictionary<string, string> before = AllFiles();

        AssertSecondRefused(await data.Actions!.RenameNote("Stuff", "templates", null), before);
    }

    // 1181 AC-5, AC-9: moving a declaring note under templates next to a template is refused.
    [Fact]
    public async Task MoveNote_UnderTemplates_SecondTemplate_Refused()
    {
        WriteTemplate("A", DailyLine);
        data.WriteNote("B", DailyLine);
        await data.RefreshAsync();
        SortedDictionary<string, string> before = AllFiles();

        AssertSecondRefused(await data.Actions!.MoveNote("B", "templates"), before);
    }

    // 1181 AC-5, AC-9: an imported template for daily notes lands in templates; a second one is refused.
    [Fact]
    public async Task ImportNote_DailyTemplate_FirstToTemplates_SecondRefused()
    {
        string first = data.Outside("A.md");
        File.WriteAllText(first, DailyLine + "a\n");
        string second = data.Outside("B.md");
        File.WriteAllText(second, DailyLine + "b\n");
        await data.RefreshAsync();

        ActionResult imported = await data.Actions!.ImportNote(first, null);

        Assert.Equal(ActionKind.Done, imported.Kind);
        Assert.Equal(DailyLine + "a\n", File.ReadAllText(Path.Combine(data.Root, "templates", "A.md")));
        Assert.False(File.Exists(Path.Combine(data.Root, "A.md")));
        SortedDictionary<string, string> before = AllFiles();
        AssertSecondRefused(await data.Actions.ImportNote(second, null), before);
    }

    // 1181 AC-5, AC-9: the LogSeq plan's skip reads the refusal text.
    [Fact]
    public void LogseqSkipText_SecondDailyTemplate()
    {
        Assert.Equal(
            SecondA + " Skipped: pages/templates___B.md",
            DesktopActions.LogseqSkipText(new LogseqSkip(LogseqSkipKind.SecondDailyTemplate, "pages/templates___B.md", "templates/B", "A")));
    }

    private string OutlinePath => Path.Combine(data.Root, OutlineNotesStore.FileName);

    private IReadOnlyList<string> Outline() => new OutlineNotesStore(data.Root).Read();
}
