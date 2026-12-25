using System.Diagnostics;
using Bunit;

namespace Context.Tests;

public sealed class DataWatcherTests : IDisposable
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);

    private static readonly string Root = Path.Combine(Path.GetTempPath(), "watch-root", "Context");

    private readonly DesktopFixture data = new();
    private readonly FakeFolderWatches watches = new();

    public void Dispose() => data.Dispose();

    // AC-9: the files the window shows.
    [Theory]
    [InlineData("Note.md")]
    [InlineData("NOTE.MD")]
    [InlineData("with space.Md")]
    [InlineData("todos.json")]
    [InlineData("todos-archive.json")] // 361 AC-9
    [InlineData("TODOS-ARCHIVE.JSON")]
    [InlineData("calendar-link.ics")]
    [InlineData("calendar/work.ics")]
    [InlineData("calendar/WORK.ICS")]
    [InlineData("settings.json")]
    [InlineData("SETTINGS.JSON")]
    [InlineData("themes/ocean.json")] // 579 AC-11
    [InlineData("Themes/Ocean.JSON")]
    public void IsRelevant_DataFiles_True(string relative)
    {
        Assert.True(DataWatcher.IsRelevant(Root, Path.Combine(Root, relative)));
    }

    // AC-9: the index, temp files, the link itself, subfolder notes and anything outside the root.
    [Theory]
    [InlineData("context.db")]
    [InlineData("context.db-journal")]
    [InlineData("context.db-wal")]
    [InlineData(".todos.json.0123456789abcdef.tmp")]
    [InlineData(".todos-archive.json.0123456789abcdef.tmp")] // 361 AC-9
    [InlineData(TodoStore.LockFileName)] // 614 AC-10: taking todos.json's lock never refreshes the desktop.
    [InlineData("sub/todos-archive.json")]
    [InlineData(".settings.json.0123456789abcdef.tmp")]
    [InlineData("../settings.json")]
    [InlineData(".Note.md.0123456789abcdef.tmp")]
    [InlineData(".calendar-link.ics.0123456789abcdef.tmp")]
    [InlineData("calendar-link.txt")]
    [InlineData("calendar/sub/work.ics")]
    [InlineData("calendar/notes.md")]
    [InlineData("calendar")]
    [InlineData("other.json")]
    [InlineData(RecentNotesStore.FileName)] // 240 AC-8: recording an open never triggers a rescan.
    [InlineData(".recent.json.0123456789abcdef.tmp")]
    [InlineData(PinnedNotesStore.FileName)] // 278 AC-9: pinning never triggers a rescan.
    [InlineData(".pinned.json.0123456789abcdef.tmp")]
    [InlineData(RemovedFeature.KeyFileName)]
    [InlineData(".md")]
    [InlineData("")]
    [InlineData("../Note.md")]
    [InlineData("../todos.json")]
    [InlineData("../Context2/todos.json")]
    public void IsRelevant_Others_False(string relative)
    {
        Assert.False(DataWatcher.IsRelevant(Root, Path.Combine(Root, relative)));
    }

    // 152 AC-11: a subpage at any depth is relevant.
    [Theory]
    [InlineData("Meetings/Meeting 1.md")]
    [InlineData("Meetings/Meeting 1/Notes.MD")]
    [InlineData("a/b/c/d/e.md")]
    public void IsRelevant_Subpages_True(string relative)
    {
        Assert.True(DataWatcher.IsRelevant(Root, Path.Combine(Root, relative)));
    }

    // 152 AC-11: not below a hidden folder or the top-level calendar folder, and no temp files or other files below.
    [Theory]
    [InlineData(".hidden/Note.md")]
    [InlineData("Meetings/.git/Note.md")]
    [InlineData("calendar/notes.md")]
    [InlineData("Calendar/sub/notes.md")]
    [InlineData("Meetings/.Meeting 1.md.0123456789abcdef.tmp")]
    [InlineData("Meetings/todos.json")]
    [InlineData("sub/settings.json")]
    [InlineData("Meetings/work.ics")]
    [InlineData("Meetings/Meeting 1.ctxs")]
    [InlineData("Meetings/.md")]
    [InlineData("themes/sub/x.json")] // 579 AC-11
    [InlineData("themes/x.tmp")]
    [InlineData("themes/.x.json")]
    [InlineData("themes/.ocean.json.0123456789abcdef.tmp")]
    [InlineData("themes")]
    [InlineData("sub/themes/x.json")]
    [InlineData(".history/Plan/20261029T090000000Z.md")]
    [InlineData("Work/Projects/.history/N/20261029T090000000Z.md")]
    [InlineData(".history/Plan/20261029T090000000Z~Plan.ctxs")]
    public void IsRelevant_Subfolders_False(string relative)
    {
        Assert.False(DataWatcher.IsRelevant(Root, Path.Combine(Root, relative)));
    }

    // 207 AC-10: settings.json edited outside the app shows its saved searches after the refresh the watcher runs.
    [Fact]
    public async Task SettingsEditedOutside_RefreshShowsSavedSearches()
    {
        data.WriteNote("Plan", "p");
        DesktopSnapshot first = await data.RefreshAsync();
        Assert.Empty(first.SavedSearches);
        Assert.False(first.SavedSearchesUnreadable);

        data.WriteFile(
            SettingsStore.FileName, "{\"savedSearches\":[{\"name\":\"Work\",\"query\":\"#work and not #done\"}]}");
        Assert.True(DataWatcher.IsRelevant(data.Root, Path.Combine(data.Root, SettingsStore.FileName)));
        await data.State!.Refresh();

        SavedSearch entry = Assert.Single(data.State.Snapshot!.SavedSearches);
        Assert.Equal("Work", entry.Name);
        Assert.Equal("#work and not #done", entry.Query);

        data.WriteFile(SettingsStore.FileName, "{\"savedSearches\":5}");
        await data.State.Refresh();

        Assert.Empty(data.State.Snapshot!.SavedSearches);
        Assert.True(data.State.Snapshot.SavedSearchesUnreadable);
    }

    // AC-9: absolute paths elsewhere are never relevant.
    [Fact]
    public void IsRelevant_OutsideRoot_False()
    {
        Assert.False(DataWatcher.IsRelevant(Root, Path.Combine(Path.GetTempPath(), "todos.json")));
        Assert.False(DataWatcher.IsRelevant(Root, Path.Combine(Path.GetTempPath(), "x", "Context", "todos.json")));
    }

    // AC-9: a burst of writes to todos.json triggers exactly one refresh, and the panel then shows the new todo.
    // 570: the events come from a fake source, raised right after the writes. A try only proves one refresh when its
    // five events all came within the debounce, so a try the machine held up that long starts again with fresh state,
    // at most ScaledTiming.Runs times.
    [Fact]
    public async Task Watcher_BurstOfWrites_OneRefresh()
    {
        List<string> overLong = [];
        for (int run = 0; run < ScaledTiming.Runs; run++)
        {
            using DesktopFixture fresh = new();
            string? tooLong = await Burst(fresh);
            if (tooLong is null)
            {
                return;
            }

            overLong.Add(tooLong);
        }

        Assert.Fail($"no burst fit the {DataWatcher.Debounce.TotalMilliseconds} ms debounce in {overLong.Count} "
            + $"tries: {string.Join("; ", overLong)}");
    }

    // 579 AC-11: a theme file added outside the app refreshes the state, whose theme list then shows it.
    [Fact]
    public async Task Watcher_ThemeFileAdded_StateListsIt()
    {
        DesktopState state = data.CreateState();
        Directory.CreateDirectory(data.Root);
        await state.Refresh();
        Assert.Empty(await state.ThemeList());
        using DataWatcher watcher = new DataWatcher(data.Root, state) { Watches = watches.Create };
        watcher.Start();

        data.WriteFile(Path.Combine(ThemeStore.FolderName, "ocean.json"), "{\"name\":\"Ocean\",\"base\":\"dark\"}");
        watches.Last.RaiseCreated(Path.Combine(ThemeStore.FolderName, "ocean.json"));

        Assert.True(SpinWait.SpinUntil(() => state.Builds >= 2, Wait), $"waited {Wait} for the refresh (Builds >= 2)");
        CustomTheme listed = Assert.Single(await state.ThemeList());
        Assert.Equal(("ocean", "Ocean", AppTheme.Dark), (listed.Slug, listed.Name, listed.Base));
    }

    // AC-9: a write to a file the window doesn't show triggers no refresh.
    [Fact]
    public async Task Watcher_IrrelevantWrite_NoRefresh()
    {
        DesktopState state = data.CreateState();
        Directory.CreateDirectory(data.Root);
        await state.Refresh();
        using DataWatcher watcher = new DataWatcher(data.Root, state) { Watches = watches.Create };
        watcher.Start();

        data.WriteFile("calendar-link.txt", "x");
        data.WriteFile("context.db-journal", "x");
        watches.Last.RaiseChanged("calendar-link.txt");
        watches.Last.RaiseCreated("context.db-journal");
        WaitQuiet(watcher);

        Assert.Equal(1, state.Builds);
    }

    // 570: the watcher asks for the data folder with its subfolders and the same changes as before the fake source.
    [Fact]
    public void Start_WatchesTheRootWithSubfolders()
    {
        Directory.CreateDirectory(data.Root);
        using DataWatcher watcher = new DataWatcher(data.Root, data.CreateState()) { Watches = watches.Create };

        watcher.Start();

        FakeFolderWatch watch = Assert.Single(watches.Made);
        Assert.True(watch.Started);
        Assert.Equal(Path.GetFullPath(data.Root), watch.Spec.Path);
        Assert.True(watch.Spec.IncludeSubdirectories);
        Assert.Equal(
            NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size
                | NotifyFilters.CreationTime,
            watch.Spec.Filter);
    }

    // 570: in the app the events come from the real FileSystemWatcher.
    [Fact]
    public void Watches_DefaultsToTheRealWatcher()
    {
        using DataWatcher watcher = new DataWatcher(data.Root, data.CreateState());

        Assert.Equal(FolderWatch.Real, watcher.Watches);
    }

    // AC-9: a subpage renamed into place (a temp file moved onto it) refreshes once.
    [Fact]
    public async Task Watcher_RenamedSubpage_Refreshes()
    {
        DesktopState state = data.CreateState();
        Directory.CreateDirectory(data.Root);
        await state.Refresh();
        using DataWatcher watcher = new DataWatcher(data.Root, state) { Watches = watches.Create };
        watcher.Start();

        data.WriteFile(Path.Combine("Meetings", "Plan.md"), "p");
        watches.Last.RaiseRenamed(Path.Combine("Meetings", "Plan.md"), Path.Combine("Meetings", ".Plan.md.tmp"));

        Assert.True(SpinWait.SpinUntil(() => state.Builds >= 2, Wait), $"waited {Wait} for the refresh (Builds >= 2)");
        WaitQuiet(watcher);
        Assert.Equal(2, state.Builds);
    }

    // The watcher broke (an Error event): it drops that watch and refreshes once, since it may have missed changes.
    [Fact]
    public async Task Watcher_Error_DropsTheWatchAndRefreshes()
    {
        DesktopState state = data.CreateState();
        Directory.CreateDirectory(data.Root);
        await state.Refresh();
        using DataWatcher watcher = new DataWatcher(data.Root, state) { Watches = watches.Create };
        watcher.Start();

        watches.Last.RaiseError();

        Assert.True(watches.Last.Disposed);
        Assert.True(SpinWait.SpinUntil(() => state.Builds >= 2, Wait), $"waited {Wait} for the refresh (Builds >= 2)");
        WaitQuiet(watcher);
        Assert.Equal(2, state.Builds);
    }

    // One try of the burst test on its own fixture. Null when it ran (its asserts passed); else why it doesn't count.
    private static async Task<string?> Burst(DesktopFixture fixture)
    {
        fixture.AddTodo("First", DesktopFixture.Today);
        IRenderedComponent<TodoPanel> cut = await fixture.RenderAsync<TodoPanel>();
        DesktopState state = fixture.State!;
        Assert.Equal(1, state.Builds);
        FakeFolderWatches source = new();
        using DataWatcher watcher = new DataWatcher(fixture.Root, state) { Watches = source.Create };
        watcher.Start();

        for (int i = 0; i < 5; i++)
        {
            fixture.AddTodo($"New {i}", DesktopFixture.Today);
        }

        Stopwatch clock = Stopwatch.StartNew();
        for (int i = 0; i < 5; i++)
        {
            source.Last.RaiseChanged(TodoStore.FileName);
        }

        TimeSpan events = clock.Elapsed;
        Assert.True(SpinWait.SpinUntil(() => state.Builds >= 2, Wait), $"waited {Wait} for the refresh (Builds >= 2)");
        cut.WaitForAssertion(() => Assert.Contains("New 4", cut.Markup), Wait);
        WaitQuiet(watcher);
        if (events >= DataWatcher.Debounce)
        {
            return $"the events took {events.TotalMilliseconds:0} ms";
        }

        Assert.Equal(2, state.Builds);
        Assert.Equal(6, cut.FindAll("li.todo").Count);
        return null;
    }

    private static void WaitQuiet(DataWatcher watcher) =>
        Assert.True(
            SpinWait.SpinUntil(() => watcher.Quiet, Wait),
            $"waited {Wait} for the watcher to be quiet (no debounce pending, no refresh running)");

    // 978 AC-2, AC-9: a refresh that throws is caught and keeps no task, so Quiet no longer waits on the earlier
    // refresh that never completes, and the next relevant event refreshes again.
    [Fact]
    public void Fire_RefreshThrows_KeepsNoOldTask()
    {
        Directory.CreateDirectory(data.Root);
        TaskCompletionSource never = new TaskCompletionSource();
        int calls = 0;
        using DataWatcher watcher = new DataWatcher(data.Root, data.CreateState())
        {
            Watches = watches.Create,
            Refreshes = () =>
            {
                int call = Interlocked.Increment(ref calls);
                if (call == 2)
                {
                    throw new InvalidOperationException("the refresh failed");
                }

                return call == 1 ? never.Task : Task.CompletedTask;
            },
        };
        watcher.Start();

        watches.Last.RaiseChanged(TodoStore.FileName);
        WaitFired(watcher, 1);
        Assert.Same(never.Task, watcher.LastRefresh);
        Assert.False(watcher.Quiet);

        watches.Last.RaiseChanged(TodoStore.FileName);
        WaitFired(watcher, 2);
        Assert.Null(watcher.LastRefresh);
        Assert.True(watcher.Quiet);

        watches.Last.RaiseChanged(TodoStore.FileName);
        WaitFired(watcher, 3);
        Assert.Equal(3, Volatile.Read(ref calls));
        Assert.NotNull(watcher.LastRefresh);
        Assert.True(watcher.LastRefresh!.IsCompleted);
        WaitQuiet(watcher);
    }

    // 978 AC-10: a watch whose Start throws is disposed and not kept; Start does not throw and the next try makes a
    // new one.
    [Fact]
    public void WatchStartThrows_DisposedNotKept()
    {
        Directory.CreateDirectory(data.Root);
        watches.ThrowOnStart = new IOException("no watch");
        using DataWatcher watcher = new DataWatcher(data.Root, data.CreateState()) { Watches = watches.Create };

        watcher.Start();

        FakeFolderWatch failed = Assert.Single(watches.Made);
        Assert.True(failed.Disposed);
        watches.ThrowOnStart = null;
        watcher.Start();
        Assert.Equal(2, watches.Made.Length);
        Assert.True(watches.Last.Started);
        Assert.False(watches.Last.Disposed);
    }

    private static void WaitFired(DataWatcher watcher, int count) =>
        Assert.True(
            SpinWait.SpinUntil(() => watcher.Fired >= count, Wait),
            $"waited {Wait} for {count} finished refresh start(s), got {watcher.Fired}");

    // A missing folder is not created by the watcher.
    [Fact]
    public void Start_MissingFolder_NotCreated()
    {
        DesktopState state = data.CreateState();
        using DataWatcher watcher = new DataWatcher(data.Root, state) { Watches = watches.Create };

        watcher.Start();

        Assert.False(Directory.Exists(data.Root));
        Assert.Empty(watches.Made);
    }
}
