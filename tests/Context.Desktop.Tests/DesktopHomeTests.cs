using System.Net;

namespace Context.Tests;

// Job 1173: the start on the folder of CONTEXT_DESKTOP_HOME. Every test has its own temp folders, one of them playing
// the normal app folder; the real one is never passed in, and no test starts the app.
public sealed class DesktopHomeTests : IDisposable
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);
    private static readonly DateTime Now = new(2026, 12, 30, 9, 0, 0, DateTimeKind.Utc);

    private readonly string parent;
    private readonly string normal;
    private readonly string test;

    public DesktopHomeTests()
    {
        // The real path, because macOS' temp folder lies below a link.
        parent = GraphRegistry.RealPath(
            Path.Combine(Path.GetTempPath(), "context-home-" + Guid.NewGuid().ToString("N")));
        normal = Path.Combine(parent, "user", "Context");
        test = Path.Combine(parent, "test");
        PrivateFile.CreateFolder(Path.Combine(normal, "notes"));
        File.WriteAllText(Path.Combine(normal, "Mine.md"), "mine");
        File.WriteAllText(Path.Combine(normal, "settings.json"), "{}");
    }

    public void Dispose()
    {
        if (Directory.Exists(parent))
        {
            Directory.Delete(parent, recursive: true);
        }
    }

    private string[] Listing() =>
        [.. Directory.EnumerateFileSystemEntries(parent, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)];

    // Refused with the reason, which never repeats the value; no file or folder is created, changed or removed.
    private void AssertRefused(string value, string reason)
    {
        string[] before = Listing();
        SortedDictionary<string, string> files = FileSnapshot.Take(parent);

        DesktopHome home = DesktopHome.Resolve(value, normal);

        Assert.Equal((reason, false, string.Empty), (home.Refusal, home.IsTest, home.Folder));
        Assert.Equal(before, Listing());
        Assert.Equal(files, FileSnapshot.Take(parent));
    }

    // AC-4: without the variable it is the normal folder as it was passed in, and nothing is created.
    [Fact]
    public void NoVariable_IsTheNormalFolder_CreatesNothing()
    {
        string missing = Path.Combine(parent, "none", "Context");

        DesktopHome home = DesktopHome.Resolve(null, missing);

        Assert.Equal((missing, false, null), (home.Folder, home.IsTest, home.Refusal));
        Assert.False(Directory.Exists(Path.Combine(parent, "none")));
        Assert.Equal("CONTEXT_DESKTOP_HOME", DesktopHome.VariableName);
    }

    // AC-1, AC-7: the whole start on a missing folder writes only there (0700 and 0600 off Windows) and reads it back.
    [Fact]
    public void MissingFolder_TakesEverythingTheStartWrites()
    {
        SortedDictionary<string, string> before = FileSnapshot.Take(normal);
        string[] names = Directory.GetFileSystemEntries(normal, "*", SearchOption.AllDirectories);

        DesktopHome home = DesktopHome.Resolve(Path.Combine(test, "deep"), normal);

        Assert.Equal((Path.Combine(test, "deep"), true, null), (home.Folder, home.IsTest, home.Refusal));
        Assert.Empty(Directory.GetFileSystemEntries(home.Folder));

        CrashLog crashLog = new CrashLog(home.Folder, () => Now, "1.0.0", "test", null);
        DesktopStart start = DesktopStartup.Begin(home.Folder, crashLog, isWindows: false, _ => { });
        using (start.Lock)
        {
            Assert.NotNull(start.Lock);
            Assert.False(start.HandOver);
            _ = crashLog.Write("test", new InvalidOperationException("made up"));
            new NotifyLog(home.Folder, () => Now).Write("made up");
            new UpdateLog(home.Folder, () => Now, null).Write(
                new UpdateOutcome(Now, "1.0.0", UpdateResultKind.NotInstalled, null, null));

            GraphResolution graph = new GraphRegistry(home.Folder) { OnlyDefault = true }.Resolve(null, null);
            Assert.Equal(home.Folder, graph.Root);
            CustomTheme theme = new ThemeStore(graph.Root!).Create("Violet", AppTheme.Light, null, null);
            new SettingsStore(graph.Root!).SaveThemeChoice(ThemeChoice.Custom(theme.Slug));
            _ = new NoteStore(graph.Root!).Save("Plan", "# Plan\n"u8.ToArray());
            crashLog.End();
        }

        // A second start on the same folder reads what the first one wrote.
        DesktopHome again = DesktopHome.Resolve(home.Folder, normal);
        NoteStore notes = new NoteStore(again.Folder);
        NoteInfo note = Assert.Single(notes.List());
        Assert.Equal(("Plan", "# Plan\n"), (note.Title, notes.Read(note)));
        ThemeChoice choice = new SettingsStore(again.Folder).ReadThemeChoice();
        Assert.Equal("Violet", new ThemeStore(again.Folder).Resolve(choice).Theme?.Name);

        string[] written = [.. FileSnapshot.Take(home.Folder).Keys];
        Assert.Contains("Plan.md", written);
        Assert.Contains("settings.json", written);
        Assert.Contains("themes/violet.json", written);
        Assert.Contains(".desktop/running.lock", written);
        Assert.Contains(".logs/notify.log", written);
        Assert.Contains(".logs/update.log", written);
        Assert.Contains(written, f => f.StartsWith(".logs/crash-", StringComparison.Ordinal));
        if (!OperatingSystem.IsWindows())
        {
            foreach (string folder in Directory.GetDirectories(test, "*", SearchOption.AllDirectories).Append(test))
            {
                Assert.Equal((folder, PrivateFolder), (folder, File.GetUnixFileMode(folder)));
            }

            foreach (string file in written)
            {
                UnixFileMode mode = File.GetUnixFileMode(Path.Combine(home.Folder, file));
                Assert.Equal((file, UnixFileMode.UserRead | UnixFileMode.UserWrite), (file, mode));
            }
        }

        Assert.Equal(before, FileSnapshot.Take(normal));
        Assert.Equal(names, Directory.GetFileSystemEntries(normal, "*", SearchOption.AllDirectories));
    }

    private const UnixFileMode PrivateFolder = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    // A link to a fresh folder is fine: the start gets the folder itself, so what it opens is what was checked.
    [Fact]
    public void LinkToAnotherFolder_GivesTheRealFolder()
    {
        PrivateFile.CreateFolder(test);
        string link = Path.Combine(parent, "link");
        Directory.CreateSymbolicLink(link, test);

        DesktopHome home = DesktopHome.Resolve(link, normal);

        Assert.Equal((test, true), (home.Folder, home.IsTest));
        Assert.Empty(Directory.GetFileSystemEntries(test));
    }

    // AC-3: a value that isn't a full path.
    [Theory]
    [InlineData("", DesktopHome.EmptyText)]
    [InlineData("  \t", DesktopHome.EmptyText)]
    [InlineData("relative/folder", DesktopHome.RelativeText)]
    [InlineData(".", DesktopHome.RelativeText)]
    [InlineData("~/folder", DesktopHome.RelativeText)]
    public void NoFullPath_IsRefused(string value, string reason) => AssertRefused(value, reason);

    // AC-3: a file, a path below a file, and a loop of links.
    [Fact]
    public void FileOrLoop_IsRefused()
    {
        string file = Path.Combine(parent, "file");
        File.WriteAllText(file, "x");
        string first = Path.Combine(parent, "first");
        string second = Path.Combine(parent, "second");
        Directory.CreateSymbolicLink(first, second);
        Directory.CreateSymbolicLink(second, first);

        AssertRefused(file, DesktopHome.NotFolderText);
        AssertRefused(Path.Combine(file, "below"), DesktopHome.NotWritableText);
        AssertRefused(first, DesktopHome.UnresolvableText);
    }

    // AC-3: a folder without write access, and a missing one in it.
    [Fact]
    public void NoWriteAccess_IsRefused()
    {
        if (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess)
        {
            return;
        }

        PrivateFile.CreateFolder(test);
        File.SetUnixFileMode(test, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            AssertRefused(test, DesktopHome.NotWritableText);
            AssertRefused(Path.Combine(test, "new"), DesktopHome.NotWritableText);
        }
        finally
        {
            File.SetUnixFileMode(test, PrivateFolder);
        }
    }

    // AC-6: the user's own folder, one inside it (missing or not) and one above it.
    [Theory]
    [InlineData("user/Context")]
    [InlineData("user/Context/")]
    [InlineData("user/../user/Context")]
    [InlineData("user/Context/notes")]
    [InlineData("user/Context/new")]
    [InlineData("user/Context/Mine.md")]
    [InlineData("user")]
    [InlineData("")]
    public void OwnFolder_InsideOrAbove_IsRefused(string relative) =>
        AssertRefused(Path.Combine(parent, relative.Replace('/', Path.DirectorySeparatorChar)), DesktopHome.OwnFolderText);

    // AC-6: a link to any of these, a link in a parent part, a missing folder below a link, and a link to a link.
    [Theory]
    [InlineData("user/Context", "")]
    [InlineData("user/Context", "notes")]
    [InlineData("user/Context", "new/deeper")]
    [InlineData("user/Context/notes", "")]
    [InlineData("user/Context/notes", "new")]
    [InlineData("user", "")]
    [InlineData("user", "Context")]
    [InlineData("user", "Context/new")]
    public void LinkToOwnFolder_IsRefused(string target, string below)
    {
        string link = Path.Combine(parent, "link");
        string second = Path.Combine(parent, "second");
        Directory.CreateSymbolicLink(link, Path.Combine(parent, target.Replace('/', Path.DirectorySeparatorChar)));
        Directory.CreateSymbolicLink(second, link);

        AssertRefused(Path.Combine(link, below), DesktopHome.OwnFolderText);
        AssertRefused(Path.Combine(second, below), DesktopHome.OwnFolderText);
    }

    // AC-6: the same when the user's folder is itself reached through a link, or doesn't exist yet.
    [Fact]
    public void OwnFolderBehindALink_OrMissing_IsRefused()
    {
        string link = Path.Combine(parent, "elsewhere");
        Directory.CreateSymbolicLink(link, Path.Combine(parent, "user"));
        string[] before = Listing();

        Assert.Equal(DesktopHome.OwnFolderText, DesktopHome.Resolve(normal, Path.Combine(link, "Context")).Refusal);

        string missing = Path.Combine(parent, "user", "Later");
        Assert.Equal(DesktopHome.OwnFolderText, DesktopHome.Resolve(missing, missing).Refusal);
        Assert.Equal(DesktopHome.OwnFolderText, DesktopHome.Resolve(Path.Combine(missing, "x"), missing).Refusal);
        Assert.Equal(before, Listing());
    }

    // AC-6: where the file system ignores case, another spelling is the same folder; on macOS also the other Unicode form.
    [Fact]
    public void OwnFolder_InAnotherSpelling_IsRefused()
    {
        if (NoteStore.FolderIgnoresCase(parent))
        {
            AssertRefused(Path.Combine(parent, "USER", "context", "new"), DesktopHome.OwnFolderText);
        }

        if (OperatingSystem.IsMacOS())
        {
            string own = Path.Combine(parent, "Gr\u00FC\u00DFe");
            Assert.Equal(DesktopHome.OwnFolderText, DesktopHome.Resolve(Path.Combine(parent, "Gru\u0308\u00DFe"), own).Refusal);
        }
    }

    // AC-6: macOS shows every folder a second time below the data volume, without a link to resolve.
    [Theory]
    [InlineData("/System/Volumes/Data")]
    [InlineData("/system/volumes/data")]
    [InlineData("/.vol/1/2")]
    public void MacSecondNames_AreRefused(string prefix)
    {
        if (OperatingSystem.IsMacOS())
        {
            AssertRefused(prefix + normal, DesktopHome.UnresolvableText);
        }
    }

    // AC-6: Windows' network and device paths name a folder a second time without a link, the NT form too.
    [Theory]
    [InlineData(@"\\?\")]
    [InlineData(@"\??\")]
    public void WindowsSecondNames_AreRefused(string prefix)
    {
        if (OperatingSystem.IsWindows())
        {
            AssertRefused(prefix + normal, DesktopHome.UnresolvableText);
        }
    }

    // Feedback 4: a new, empty test folder makes no request by itself: the start's own steps, the first refresh and the
    // updater, with every network part counting.
    [Fact]
    public async Task EmptyTestFolder_MakesNoRequest()
    {
        using DesktopFixture data = new DesktopFixture();
        DesktopHome home = DesktopHome.Resolve(data.Root, normal);
        Assert.Equal((true, null), (home.IsTest, home.Refusal));
        OutsideParts outside = new OutsideParts(home.IsTest);
        FakeHttpHandler feed = FakeHttpHandler.Status(HttpStatusCode.OK);
        FakeHttpHandler devOps = FakeHttpHandler.Status(HttpStatusCode.OK);
        FakeHttpHandler ai = FakeHttpHandler.Status(HttpStatusCode.OK);
        data.Http = feed;
        data.DevOpsHttp = devOps;
        data.AiHttp = ai;
        data.VerdictFolder = outside.OtherAppFolder(() => throw new InvalidOperationException());
        data.Graphs = new GraphRegistry(data.Root) { OnlyDefault = true };
        DesktopState state = data.CreateState();
        DesktopActions actions = data.Actions!;

        foreach (Func<Task> step in new Func<Task>[]
        {
            actions.MovePro, actions.ConvertTodoMarkers, actions.MigrateDecisions, actions.AutoReminders,
            actions.AutoOpenToday, actions.AutoOnThisDay, actions.AutoBriefing, actions.AutoFlaggedMail, state.Refresh,
        })
        {
            await step().WaitAsync(Wait);
        }

        FakeUpdateSource real = new FakeUpdateSource { Installed = true, Newer = true };
        List<UpdateOutcome> outcomes = [];
        StartupUpdate update = new StartupUpdate(
            outside.UpdateSource(() => real), new UpdateStatus(), outcomes.Add, () => Now, () => true);
        await update.Start().WaitAsync(Wait);
        update.Closing();
        await state.ReloadsSettled().WaitAsync(Wait);

        Assert.Equal((0, 0, 0, 0), (feed.Requests, devOps.Requests, ai.Requests, data.PageTitles.Calls));
        Assert.Equal((0, 0), (real.InstalledReads, real.Calls.Count));
        Assert.Equal(UpdateResultKind.NotInstalled, Assert.Single(outcomes).Kind);
    }
}
