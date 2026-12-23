using System.Diagnostics;

namespace Context.Tests;

// Job 834: CONTEXT_HOME sets the command line's app folder. Cli runs in-process with HomeVariable and WorkingFolder
// passed in (never set on this process), one test starts the real tool with the variable set, and each test has its
// own temp folder. Mode tests return early on Windows, where modes don't apply.
public sealed class ContextHomeTests : IDisposable
{
    // The longest the real tool may take for one command before the test fails.
    private const int ProcessWaitMs = 30_000;

    // The longest a task of the parallel mode test waits for the other one.
    private static readonly TimeSpan TaskWait = TimeSpan.FromSeconds(30);

    private const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private const UnixFileMode PrivateFolder = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private const UnixFileMode Readable =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
    private const UnixFileMode OpenFolder = PrivateFolder
        | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

    private const string HomeFailed = "Can't use the CONTEXT_HOME folder.";

    private static readonly DateOnly Today = new(2026, 10, 29);
    private static readonly DateTime Now = new(2026, 10, 29, 9, 0, 0, DateTimeKind.Utc);

    private readonly string parent;
    private readonly string appData;
    private readonly string home;
    private readonly FakeDesktopLauncher launcher = new FakeDesktopLauncher();

    public ContextHomeTests()
    {
        parent = Path.Combine(Path.GetTempPath(), "context-home-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(parent);
        appData = Path.Combine(parent, "appdata", "Context");
        home = Path.Combine(parent, "home");
    }

    public void Dispose()
    {
        if (Directory.Exists(parent))
        {
            Directory.Delete(parent, recursive: true);
        }
    }

    private sealed record Result(int Code, string Out, string Err)
    {
        public string[] ErrLines => Err.Split('\n', StringSplitOptions.RemoveEmptyEntries);
    }

    // A run with the default folder appData and CONTEXT_HOME's value (null: unset) and the current directory passed in.
    private Result Run(string? homeVariable, string? workingFolder, params string[] args) =>
        RunIn(appData, homeVariable, workingFolder, args);

    private Result RunIn(string folder, string? homeVariable, string? workingFolder, params string[] args)
    {
        StringWriter stdout = new StringWriter();
        StringWriter stderr = new StringWriter();
        Cli cli = new Cli(
            stdout, stderr, folder, () => Today, () => Now, FakeHttpHandler.Ok(CalendarFeedTests.Ics), TimeZoneInfo.Utc,
            launcher, new FakeCommitLog())
        {
            HomeVariable = homeVariable,
            WorkingFolder = workingFolder,
        };
        int code = cli.Run(args);
        return new Result(code, stdout.ToString(), stderr.ToString());
    }

    private static UnixFileMode Mode(string path) =>
        OperatingSystem.IsWindows() ? throw new PlatformNotSupportedException() : File.GetUnixFileMode(path);

    private static void Chmod(string path, UnixFileMode mode)
    {
        if (OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException();
        }

        File.SetUnixFileMode(path, mode);
    }

    private static string RepoRoot()
    {
        DirectoryInfo? dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Context.slnx")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        return dir.FullName;
    }

    // A registered graph folder g, closed to others when registered, saved as the choice in home's graphs.json.
    private string SaveGraph(string appFolder)
    {
        string graph = Path.Combine(parent, "g");
        PrivateFile.CreateFolder(graph);
        File.WriteAllText(Path.Combine(graph, "InG.md"), "# InG\n");
        GraphRegistry registry = new GraphRegistry(appFolder);
        Assert.Equal(GraphChangeKind.Done, registry.Register("g", graph).Kind);
        Assert.Equal(GraphChangeKind.Done, registry.SaveChoice("g").Kind);
        return graph;
    }

    // AC-1 (a): graphs.json, notes and context.db are those of CONTEXT_HOME, never of the default folder.
    [Fact]
    public void Home_HoldsGraphsNotesAndIndex_NotTheDefaultFolder()
    {
        Directory.CreateDirectory(home);
        string graph = SaveGraph(home);

        Result graphs = Run(home, parent, "graphs");
        Result created = Run(home, parent, "--graph", "default", "new", "Alpha");
        Result search = Run(home, parent, "--graph", "default", "search", "Alpha");

        Assert.Equal(0, graphs.Code);
        Assert.Equal($"default\t{home}\ng\t{graph}\tsaved\n", graphs.Out);
        Assert.Equal(0, created.Code);
        Assert.Equal(0, search.Code);
        Assert.Equal(string.Empty, search.Err);
        Assert.True(File.Exists(Path.Combine(home, "Alpha.md")));
        Assert.True(File.Exists(Path.Combine(home, "context.db")));
        Assert.False(Directory.Exists(appData));
        Assert.False(Directory.Exists(Path.GetDirectoryName(appData)));
    }

    // AC-1 (b): the real tool, started with CONTEXT_HOME set and its user folders moved into the temp folder.
    [Fact]
    public void Process_WithContextHome_WritesThere()
    {
        string user = Path.Combine(parent, "user");
        string config = Path.Combine(parent, "xdg");
        Directory.CreateDirectory(user);
        Directory.CreateDirectory(config);

        (int newCode, string newErr) = RunProcess(user, config, "new", "Beta");
        (int searchCode, string searchErr) = RunProcess(user, config, "search", "Beta");

        Assert.True(newCode == 0, newErr);
        Assert.True(searchCode == 0, searchErr);
        Assert.True(File.Exists(Path.Combine(home, "Beta.md")));
        Assert.True(File.Exists(Path.Combine(home, "context.db")));
        Assert.False(Directory.Exists(Path.Combine(config, "Context")));
        Assert.False(Directory.Exists(Path.Combine(user, ".config", "Context")));
        Assert.False(Directory.Exists(Path.Combine(user, "AppData", "Roaming", "Context")));
        Assert.False(Directory.Exists(Path.Combine(user, "Library", "Application Support", "Context")));
    }

    private (int Code, string Err) RunProcess(string user, string config, params string[] args)
    {
        string tool = Path.Combine(AppContext.BaseDirectory, "Context.dll");
        Assert.True(File.Exists(tool), tool);
        string host = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } path ? path : "dotnet";
        ProcessStartInfo start = new ProcessStartInfo(host)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = parent,
        };
        start.ArgumentList.Add(tool);
        foreach (string arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        start.Environment["HOME"] = user;
        start.Environment["USERPROFILE"] = user;
        start.Environment["XDG_CONFIG_HOME"] = config;
        start.Environment["APPDATA"] = Path.Combine(user, "AppData", "Roaming");
        start.Environment["CONTEXT_HOME"] = home;
        start.Environment.Remove("CONTEXT_GRAPH");
        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        start.Environment["DOTNET_NOLOGO"] = "1";

        using Process process = Process.Start(start)!;
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(ProcessWaitMs))
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail($"context {string.Join(' ', args)} did not exit within {ProcessWaitMs} ms.");
        }

        process.WaitForExit();
        _ = stdout.GetAwaiter().GetResult();
        return (process.ExitCode, stderr.GetAwaiter().GetResult());
    }

    // AC-2: a missing folder (and its missing parent) is created; a relative path is resolved from the current directory.
    [Fact]
    public void MissingAndRelativeHome_AreCreatedFromTheWorkingFolder()
    {
        string cwd = Path.Combine(parent, "cwd");
        Directory.CreateDirectory(cwd);

        Result notes = Run(Path.Combine("missing", "deeper"), parent, "notes");
        Result created = Run("data", cwd, "new", "N");

        Assert.Equal(0, notes.Code);
        Assert.True(Directory.Exists(Path.Combine(parent, "missing", "deeper")));
        Assert.Equal(0, created.Code);
        Assert.True(File.Exists(Path.Combine(cwd, "data", "N.md")));
        Assert.False(Directory.Exists(appData));
    }

    // AC-3: a group-readable home and a 0755 saved graph open, and no file or folder mode is set or tightened.
    [Fact]
    public void OpenHome_RunsWithoutRefusal_AndKeepsModes()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        Directory.CreateDirectory(home);
        Chmod(home, OpenFolder);
        string existing = Path.Combine(home, "existing.md");
        File.WriteAllText(existing, "# existing\n");
        Chmod(existing, Readable);
        // An earlier run without CONTEXT_HOME on the same folder builds context.db (0600), then it is opened up.
        Assert.Equal(0, RunIn(home, null, null, "search", "existing").Code);
        string index = Path.Combine(home, "context.db");
        Assert.Equal(Private, Mode(index));
        Chmod(index, Readable);
        string graph = SaveGraph(home);
        Chmod(graph, OpenFolder);
        UnixFileMode registryMode = Mode(Path.Combine(home, GraphRegistry.FileName));

        Result notes = Run(home, parent, "notes");
        Result search = Run(home, parent, "--graph", "default", "search", "existing");
        Result created = Run(home, parent, "--graph", "default", "new", "Fresh");
        Result deeper = Run(Path.Combine(home, "sub", "deeper"), parent, "notes");

        Assert.Equal(0, notes.Code);
        Assert.DoesNotContain("Can't open graph", notes.Err, StringComparison.Ordinal);
        Assert.Contains("InG", notes.Out, StringComparison.Ordinal);
        Assert.Equal(0, search.Code);
        Assert.Equal(Readable, Mode(index));
        Assert.Equal(Readable, Mode(existing));
        Assert.Equal(OpenFolder, Mode(home));
        Assert.Equal(OpenFolder, Mode(graph));
        Assert.Equal(registryMode, Mode(Path.Combine(home, GraphRegistry.FileName)));
        Assert.Equal(0, created.Code);
        string control = Path.Combine(parent, "control.md");
        using (File.Create(control))
        {
        }

        Assert.Equal(Mode(control), Mode(Path.Combine(home, "Fresh.md")));
        Assert.Equal(0, deeper.Code);
        string controlFolder = Path.Combine(parent, "control");
        Directory.CreateDirectory(controlFolder);
        Assert.Equal(Mode(controlFolder), Mode(Path.Combine(home, "sub")));
        Assert.Equal(Mode(controlFolder), Mode(Path.Combine(home, "sub", "deeper")));
    }

    // AC-3: without CONTEXT_HOME the default folder still gets 0600/0700 and a 0755 saved graph is still refused.
    [Fact]
    public void WithoutHome_ModesAndRefusalStay()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        Result created = Run(null, parent, "new", "N");

        Assert.Equal(0, created.Code);
        Assert.Equal(Private, Mode(Path.Combine(appData, "N.md")));
        Assert.Equal(PrivateFolder, Mode(appData));
        Assert.Equal(PrivateFolder, Mode(Path.GetDirectoryName(appData)!));

        string graph = SaveGraph(appData);
        Chmod(graph, OpenFolder);
        Result notes = Run(null, parent, "notes");

        Assert.Equal(1, notes.Code);
        Assert.Equal([$"Can't open graph g: {GraphRegistry.OpenToOthersReason}."], notes.ErrLines);
    }

    // AC-4: docs/cli.md's paragraph that names CONTEXT_GRAPH describes CONTEXT_HOME and that modes are off under it.
    [Fact]
    public void CliDocs_DescribeContextHomeNextToContextGraph()
    {
        string[] lines = File.ReadAllLines(Path.Combine(RepoRoot(), "docs", "cli.md"));
        List<string> paragraphs = [];
        System.Text.StringBuilder current = new System.Text.StringBuilder();
        foreach (string line in lines)
        {
            string trimmed = line.TrimStart();
            if (trimmed.Length == 0 || trimmed.StartsWith("- ", StringComparison.Ordinal) || trimmed.StartsWith('#'))
            {
                paragraphs.Add(current.ToString());
                current.Clear();
            }

            current.Append(line).Append('\n');
        }

        paragraphs.Add(current.ToString());

        Assert.Contains(paragraphs, p =>
            p.Contains("CONTEXT_GRAPH", StringComparison.Ordinal)
            && p.Contains("CONTEXT_HOME", StringComparison.Ordinal)
            && p.Contains("relative", StringComparison.Ordinal)
            && p.Contains("created", StringComparison.Ordinal)
            && (p.Contains("no owner-only modes", StringComparison.Ordinal)
                || p.Contains("mode handling is off", StringComparison.Ordinal)));
    }

    // AC-5: a CONTEXT_HOME run doesn't move the desktop app's folder.
    [Fact]
    public void DefaultFolder_IsTheSameAfterAHomeRun()
    {
        string before = NoteStore.DefaultFolder();

        Result created = Run(home, parent, "new", "A");

        Assert.Equal(0, created.Code);
        Assert.Equal(before, NoteStore.DefaultFolder());
        Assert.False(PrivateFile.ModesSkipped);
    }

    // AC-6: an empty CONTEXT_HOME counts as unset.
    [Fact]
    public void EmptyHome_IsUnset()
    {
        Result created = Run(string.Empty, parent, "new", "A");

        Assert.Equal(0, created.Code);
        Assert.True(File.Exists(Path.Combine(appData, "A.md")));
    }

    // AC-6: help, version and usage errors never create the folder.
    [Theory]
    [InlineData("help")]
    [InlineData("version")]
    [InlineData("frobnicate")]
    [InlineData("new")]
    [InlineData("graphs", "extra")]
    public void HelpVersionAndUsage_DoNotCreateHome(params string[] args)
    {
        Result result = Run(home, parent, args);

        Assert.NotEqual(1, result.Code);
        Assert.False(Directory.Exists(home));
        Assert.False(Directory.Exists(appData));
    }

    // AC-6: a file in the way or a NUL is one fixed line, exit 1, and nothing is written.
    [Fact]
    public void UnusableHome_IsOneLineAndWritesNothing()
    {
        string file = Path.Combine(parent, "file");
        File.WriteAllText(file, "x");

        Result onFile = Run(file, parent, "new", "A");
        Result below = Run(Path.Combine(file, "below"), parent, "notes");
        Result nul = Run("a\0b", parent, "graphs");

        foreach (Result result in new[] { onFile, below, nul })
        {
            Assert.Equal(1, result.Code);
            Assert.Equal(string.Empty, result.Out);
            Assert.Equal([HomeFailed], result.ErrLines);
        }

        Assert.Equal("x", File.ReadAllText(file));
        Assert.Equal([file], Directory.GetFileSystemEntries(parent));
    }

    // AC-6: context graphs under CONTEXT_HOME lists default with the full path (created when missing).
    [Fact]
    public void Graphs_ListsTheFullHomePath()
    {
        Result graphs = Run("rel", parent, "graphs");

        Assert.Equal(0, graphs.Code);
        Assert.Equal($"default\t{Path.Combine(parent, "rel")}\tsaved\n", graphs.Out);
        Assert.True(Directory.Exists(Path.Combine(parent, "rel")));
    }

    // AC-8: a default-folder run after a CONTEXT_HOME run on the same thread gets the owner-only modes again.
    [Fact]
    public void DefaultRunAfterHomeRun_IsOwnerOnly()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        Assert.Equal(0, Run(home, parent, "new", "First").Code);
        Assert.False(PrivateFile.ModesSkipped);

        Result created = Run(null, parent, "new", "N");

        Assert.Equal(0, created.Code);
        Assert.Equal(Private, Mode(Path.Combine(appData, "N.md")));
        Assert.Equal(PrivateFolder, Mode(appData));
    }

    // AC-8: an open SkipModes scope on one task leaves another task's writes owner-only.
    [Fact]
    public async Task OpenScopeOnOneTask_LeavesAnotherTaskOwnerOnly()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        TaskCompletionSource entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource written = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string file = Path.Combine(parent, "other.txt");
        string folder = Path.Combine(parent, "other", "deeper");

        Task<bool> holder = Task.Run(async () =>
        {
            using (PrivateFile.SkipModes())
            {
                entered.SetResult();
                await written.Task.WaitAsync(TaskWait);
                return PrivateFile.ModesSkipped;
            }
        });
        Task writer = Task.Run(async () =>
        {
            await entered.Task.WaitAsync(TaskWait);
            Assert.False(PrivateFile.ModesSkipped);
            PrivateFile.Write(file, [1, 2, 3]);
            PrivateFile.CreateFolder(folder);
            written.SetResult();
        });

        await writer.WaitAsync(TaskWait);
        Assert.True(await holder.WaitAsync(TaskWait));
        Assert.Equal(Private, Mode(file));
        Assert.Equal(PrivateFolder, Mode(Path.Combine(parent, "other")));
        Assert.Equal(PrivateFolder, Mode(folder));
        Assert.False(PrivateFile.ModesSkipped);
    }

    // AC-9: item <n> --open under CONTEXT_HOME is refused: no page, no request, no launch.
    [Fact]
    public void OpenItem_UnderHome_IsRefused()
    {
        Result result = Run(home, parent, "item", "77", "--open");

        Assert.Equal(1, result.Code);
        Assert.Equal(string.Empty, result.Out);
        Assert.Equal(["The desktop app doesn't use CONTEXT_HOME. Unset it to open the page."], result.ErrLines);
        Assert.Equal(0, launcher.Calls);
        Assert.False(Directory.Exists(Path.Combine(home, DesktopRequest.FolderName)));
        Assert.False(Directory.Exists(Path.Combine(appData, DesktopRequest.FolderName)));
        Assert.Empty(Directory.GetFiles(home, "*.md"));
    }
}
