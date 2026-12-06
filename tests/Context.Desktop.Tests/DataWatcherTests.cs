using System.Collections.Concurrent;
using System.Diagnostics;
using Bunit;

namespace Context.Tests;

[Collection(WatcherCollection.Name)]
public sealed class DataWatcherTests : IDisposable
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);

    // The burst test's whole time; below the 60 s hang blame, so a slow run fails with a message instead.
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(50);

    private static readonly string Root = Path.Combine(Path.GetTempPath(), "watch-root", "Context");

    private readonly DesktopFixture data = new();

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
    // 570: a burst only proves that when its writes, and the events they gave, all came within the debounce; on a
    // busy machine fseventsd may hand them over seconds apart, so such a try starts again with fresh state, at most
    // ScaledTiming.Runs times and while the test's budget lasts (every wait of a try is bounded by what is left).
    [Fact]
    public async Task Watcher_BurstOfWrites_OneRefresh()
    {
        Stopwatch total = Stopwatch.StartNew();
        List<string> overLong = [];
        for (int run = 0; run < ScaledTiming.Runs && total.Elapsed < ScaledTiming.GiveUpAfter; run++)
        {
            using DesktopFixture fresh = new();
            string? tooLong = await Burst(fresh, () => Left(total));
            if (tooLong is null)
            {
                return;
            }

            overLong.Add(tooLong);
        }

        Assert.Fail($"no burst fit the {DataWatcher.Debounce.TotalMilliseconds} ms debounce in {overLong.Count} "
            + $"tries: {string.Join("; ", overLong)}");
    }

    // AC-9: a write to a file the window doesn't show triggers no refresh.
    [Fact]
    public async Task Watcher_IrrelevantWrite_NoRefresh()
    {
        DesktopState state = data.CreateState();
        Directory.CreateDirectory(data.Root);
        await state.Refresh();
        WatcherReady ready = new();
        using DataWatcher watcher = new DataWatcher(data.Root, state) { EventSeen = ready.Saw };
        watcher.Start();
        ready.WaitLive(data.Root, Wait, nameof(DataWatcher));

        data.WriteFile("calendar-link.txt", "x");
        data.WriteFile("context.db-journal", "x");
        ready.WaitSentinel(data.Root, Wait, nameof(DataWatcher));
        WaitQuiet(watcher, Wait);

        Assert.Equal(1, state.Builds);
    }

    // One try of the burst test on its own fixture. Null when it ran (its asserts passed); else why it doesn't count.
    private static async Task<string?> Burst(DesktopFixture fixture, Func<TimeSpan> bound)
    {
        fixture.AddTodo("First", DesktopFixture.Today);
        IRenderedComponent<TodoPanel> cut = await fixture.RenderAsync<TodoPanel>();
        DesktopState state = fixture.State!;
        Assert.Equal(1, state.Builds);

        // A busy fseventsd can hand over the fixture's own earlier writes after the start: let it catch up first.
        WatcherReady.Settle(fixture.Root, bound());
        WatcherReady ready = new();
        Stopwatch clock = Stopwatch.StartNew();
        ConcurrentQueue<TimeSpan> arrivals = new();
        using DataWatcher watcher = new DataWatcher(fixture.Root, state)
        {
            EventSeen = path =>
            {
                ready.Saw(path);
                if (DataWatcher.IsRelevant(fixture.Root, path))
                {
                    arrivals.Enqueue(clock.Elapsed);
                }
            },
        };
        watcher.Start();
        ready.WaitLive(fixture.Root, bound(), nameof(DataWatcher));

        // Should an earlier write still come, it comes before the probe; the try then doesn't count.
        WaitQuiet(watcher, bound());
        if (state.Builds != 1)
        {
            return "an earlier write was reported after the start and refreshed before the burst";
        }

        arrivals.Clear();
        TimeSpan first = clock.Elapsed;
        for (int i = 0; i < 5; i++)
        {
            fixture.AddTodo($"New {i}", DesktopFixture.Today);
        }

        TimeSpan writes = clock.Elapsed - first;
        TimeSpan wait = bound();
        Assert.True(SpinWait.SpinUntil(() => state.Builds >= 2, wait), $"waited {wait} for the refresh (Builds >= 2)");
        cut.WaitForAssertion(() => Assert.Contains("New 4", cut.Markup), Wait);
        ready.WaitSentinel(fixture.Root, bound(), nameof(DataWatcher));
        WaitQuiet(watcher, bound());

        TimeSpan gap = LongestGap(arrivals.ToArray());
        if (writes >= DataWatcher.Debounce || gap >= DataWatcher.Debounce)
        {
            return $"writes took {writes.TotalMilliseconds:0} ms, events {gap.TotalMilliseconds:0} ms apart";
        }

        Assert.Equal(2, state.Builds);
        Assert.Equal(6, cut.FindAll("li.todo").Count);
        return null;
    }

    // What a wait of the burst test may take: Wait, or less once the test's budget runs low (the hang blame is 60 s).
    private static TimeSpan Left(Stopwatch total)
    {
        TimeSpan left = Budget - total.Elapsed;
        return left < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : left < Wait ? left : Wait;
    }

    // The longest time between two events in a row that the watcher acted on.
    private static TimeSpan LongestGap(TimeSpan[] times)
    {
        TimeSpan longest = TimeSpan.Zero;
        for (int i = 1; i < times.Length; i++)
        {
            TimeSpan gap = times[i] - times[i - 1];
            longest = gap > longest ? gap : longest;
        }

        return longest;
    }

    private static void WaitQuiet(DataWatcher watcher, TimeSpan bound) =>
        Assert.True(
            SpinWait.SpinUntil(() => watcher.Quiet, bound),
            $"waited {bound} for the watcher to be quiet (no debounce pending, no refresh running)");

    // A missing folder is not created by the watcher.
    [Fact]
    public void Start_MissingFolder_NotCreated()
    {
        DesktopState state = data.CreateState();
        using DataWatcher watcher = new DataWatcher(data.Root, state);

        watcher.Start();

        Assert.False(Directory.Exists(data.Root));
    }
}
