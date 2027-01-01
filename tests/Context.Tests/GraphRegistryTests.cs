using System.Text.Json;

namespace Context.Tests;

// Job 666: the graph registry in <app folder>/graphs.json, its precedence, checks and writes.
public sealed class GraphRegistryTests : IDisposable
{
    private readonly string parent;
    private readonly string app;
    private readonly string graphs;

    public GraphRegistryTests()
    {
        parent = Path.Combine(Path.GetTempPath(), "context-graphs-" + Guid.NewGuid().ToString("N"));
        app = Path.Combine(parent, "Context");
        graphs = Path.Combine(parent, "graphs");
        PrivateFile.CreateFolder(graphs);
    }

    public void Dispose()
    {
        if (Directory.Exists(parent))
        {
            Directory.Delete(parent, recursive: true);
        }
    }

    private string FilePath => Path.Combine(app, GraphRegistry.FileName);

    private GraphRegistry Registry() => new GraphRegistry(app);

    private string Folder(string name)
    {
        string folder = Path.Combine(graphs, name);
        PrivateFile.CreateFolder(folder);
        return folder;
    }

    private void WriteFile(string json)
    {
        PrivateFile.CreateFolder(app);
        File.WriteAllText(FilePath, json);
    }

    private static string Json(string saved, params (string Name, string Path)[] entries) =>
        JsonSerializer.Serialize(new
        {
            version = 1,
            graphs = entries.Select(e => new { name = e.Name, path = e.Path }).ToArray(),
            saved,
        });

    private Dictionary<string, string> Snapshot() =>
        Directory.GetFiles(parent, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(parent, f), f => Convert.ToBase64String(File.ReadAllBytes(f)));

    private string[] Folders() =>
        [.. Directory.GetDirectories(parent, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(parent, f)).Order(StringComparer.Ordinal)];

    // AC-1: without graphs.json the default graph (the app folder) opens and nothing is created.
    [Fact]
    public void NoFile_OpensDefault_CreatesNothing()
    {
        GraphResolution resolved = Registry().Resolve(null, null);

        Assert.Equal((GraphResolveKind.Opened, "default", app, "default"), (resolved.Kind, resolved.Name, resolved.Root, resolved.Saved));
        Assert.Equal(GraphFileKind.Missing, Registry().Read().Kind);
        Assert.False(Directory.Exists(app));

        // Saving default while there is no file writes nothing either.
        Assert.Equal(GraphChangeKind.Done, Registry().SaveChoice("default").Kind);
        Assert.False(Directory.Exists(app));
    }

    // 1173 AC-9: a test start's registry opens only default, lists no other graph, refuses every new one with one text
    // and leaves graphs.json and every folder alone. The same calls work on a normal registry.
    [Fact]
    public void OnlyDefault_OpensAndAddsNoOtherGraph()
    {
        string a = Folder("a");
        string b = Folder("b");
        WriteFile(Json("a", ("a", a)));
        Dictionary<string, string> files = Snapshot();
        string[] folders = Folders();
        GraphRegistry registry = new GraphRegistry(app) { OnlyDefault = true };

        GraphResolution opened = registry.Resolve(null, null);
        Assert.Equal((GraphResolveKind.Opened, "default", app), (opened.Kind, opened.Name, opened.Root));
        Assert.Empty(registry.Read().Graphs);
        Assert.NotEqual(GraphResolveKind.Opened, registry.Resolve("a", null).Kind);

        foreach (GraphChange change in new[] { registry.Register("b", b), registry.CheckNewName("b"), registry.CheckNewFolder(b) })
        {
            Assert.NotEqual(GraphChangeKind.Done, change.Kind);
            Assert.Equal(GraphRegistry.OnlyDefaultText, change.Text);
        }

        Assert.NotEqual(GraphChangeKind.Done, registry.SaveChoice("a").Kind);
        Assert.NotEqual(GraphChangeKind.Done, registry.Unregister("a").Kind);
        Assert.Equal(files, Snapshot());
        Assert.Equal(folders, Folders());

        Assert.Equal(a, Registry().Resolve(null, null).Root);
        Assert.Equal(GraphChangeKind.Done, Registry().Register("b", b).Kind);
    }

    // AC-2: --graph beats CONTEXT_GRAPH, which beats the saved choice, which beats default; an empty variable is unset.
    [Fact]
    public void Resolve_Precedence()
    {
        string a = Folder("a");
        string b = Folder("b");
        string c = Folder("c");
        WriteFile(Json("c", ("a", a), ("b", b), ("c", c)));
        GraphRegistry registry = Registry();

        Assert.Equal(a, registry.Resolve("a", "b").Root);
        Assert.Equal(b, registry.Resolve(null, "b").Root);
        Assert.Equal(c, registry.Resolve(null, string.Empty).Root);
        Assert.Equal(c, registry.Resolve(null, null).Root);
        Assert.Equal(app, registry.Resolve("default", "b").Root);
        Assert.Equal(app, registry.Resolve(null, "DEFAULT").Root);

        // Names match ignoring case; the registered spelling is kept.
        GraphResolution upper = registry.Resolve("A", null);
        Assert.Equal(("a", a, "c"), (upper.Name, upper.Root, upper.Saved));

        File.Delete(FilePath);
        Assert.Equal(app, registry.Resolve(null, null).Root);
    }

    // AC-3: an unknown name, a missing folder and an unreadable file are each one fixed error; nothing is created and
    // no other graph opens. Asking for default still opens it when the file is unreadable.
    [Fact]
    public void Resolve_Failures_FixedTexts_NothingCreated()
    {
        string a = Path.Combine(graphs, "a");
        WriteFile(Json("default", ("a", a)));
        string[] folders = Folders();
        GraphRegistry registry = Registry();

        GraphResolution unknown = registry.Resolve("nope", null);
        Assert.Equal((GraphResolveKind.Unknown, null, "Unknown graph. Run 'context graphs'."), (unknown.Kind, unknown.Root, unknown.ErrorText));

        GraphResolution missing = registry.Resolve(null, "a");
        Assert.Equal((GraphResolveKind.Failed, null, "Can't open graph a: the folder is missing."), (missing.Kind, missing.Root, missing.ErrorText));

        File.WriteAllText(FilePath, "{broken");
        Dictionary<string, string> before = Snapshot();
        GraphResolution unreadable = registry.Resolve(null, null);
        Assert.Equal((GraphResolveKind.Unreadable, null, "Can't read graphs.json."), (unreadable.Kind, unreadable.Root, unreadable.ErrorText));
        Assert.Equal(GraphResolveKind.Unreadable, registry.Resolve("a", null).Kind);

        GraphResolution asked = registry.Resolve("default", null);
        Assert.Equal((GraphResolveKind.Opened, app, null), (asked.Kind, asked.Root, asked.Saved));
        Assert.Equal(GraphResolveKind.Opened, registry.Resolve(null, "default").Kind);

        Assert.Equal(before, Snapshot());
        Assert.Equal(folders, Folders());
    }

    // AC-4: a bad name from the flag or the variable is unknown without reading graphs.json (here unreadable).
    [Theory]
    [InlineData("../a")]
    [InlineData("a b")]
    [InlineData("a/b")]
    [InlineData("ä")]
    [InlineData("a.b")]
    [InlineData("abcdefghijabcdefghijabcdefghijabc")]
    public void Resolve_BadName_UnknownWithoutReading(string name)
    {
        WriteFile("{broken");

        Assert.Equal(GraphResolveKind.Unknown, Registry().Resolve(name, null).Kind);
        Assert.Equal(GraphResolveKind.Unknown, Registry().Resolve(null, name).Kind);
        Assert.Equal(GraphResolveKind.Unreadable, Registry().Resolve(null, null).Kind);
    }

    // AC-4: one invalid entry, a relative path, a duplicate, a reserved name, a bad saved choice or too many graphs make
    // the whole file unreadable.
    [Theory]
    [InlineData("{\"version\":1,\"graphs\":[{\"name\":\"a b\",\"path\":\"/x\"}]}")]
    [InlineData("{\"version\":1,\"graphs\":[{\"name\":\"a\",\"path\":\"relative/x\"}]}")]
    [InlineData("{\"version\":1,\"graphs\":[{\"name\":\"a\",\"path\":\"\"}]}")]
    [InlineData("{\"version\":1,\"graphs\":[{\"name\":\"a\",\"path\":\"/x\"},{\"name\":\"A\",\"path\":\"/y\"}]}")]
    [InlineData("{\"version\":1,\"graphs\":[{\"name\":\"default\",\"path\":\"/x\"}]}")]
    [InlineData("{\"version\":1,\"graphs\":[{\"name\":\"a\",\"path\":\"/x\"}],\"saved\":\"b\"}")]
    [InlineData("{\"version\":1,\"graphs\":[{\"name\":\"a\",\"path\":\"/x\"}],\"saved\":3}")]
    [InlineData("{\"version\":2,\"graphs\":[]}")]
    [InlineData("{\"version\":1,\"graphs\":[],\"graphs\":[]}")]
    [InlineData("[]")]
    public void Read_InvalidEntry_WholeFileUnreadable(string json)
    {
        WriteFile(OperatingSystem.IsWindows() ? json.Replace("\"/", "\"C:/", StringComparison.Ordinal) : json);

        Assert.Equal(GraphFileKind.Unreadable, Registry().Read().Kind);
    }

    // AC-4: more than 20 graphs or a file over 64 KiB is unreadable as a whole.
    [Fact]
    public void Read_TooManyOrTooLarge_Unreadable()
    {
        (string, string)[] many = [.. Enumerable.Range(0, 21).Select(i => ("g" + i, Path.Combine(graphs, "g" + i)))];
        WriteFile(Json("default", many));
        Assert.Equal(GraphFileKind.Unreadable, Registry().Read().Kind);

        WriteFile(Json("default", ("a", Path.Combine(graphs, "a"))) + new string(' ', GraphRegistry.MaxBytes));
        Assert.Equal(GraphFileKind.Unreadable, Registry().Read().Kind);
    }

    // AC-5/AC-9: registering writes graphs.json (0600) with the entry in order; saving and removing update it.
    [Fact]
    public void Register_SaveChoice_Unregister()
    {
        string a = Folder("a");
        string b = Folder("b");
        GraphRegistry registry = Registry();

        Assert.Equal(GraphChangeKind.Done, registry.Register("a", a).Kind);
        Assert.Equal(GraphChangeKind.Done, registry.Register("B", b + Path.DirectorySeparatorChar).Kind);
        GraphFile file = registry.Read();
        Assert.Equal([("a", a), ("B", b)], file.Graphs.Select(g => (g.Name, g.Path)).ToArray());
        Assert.Equal("default", file.Saved);
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(FilePath));
        }

        Assert.Equal(GraphChangeKind.Done, registry.SaveChoice("b").Kind);
        Assert.Equal("B", registry.Read().Saved);
        Assert.Equal((GraphChangeKind.Refused, GraphRegistry.SavedGraphText), Change(registry.Unregister("b")));
        Assert.Equal((GraphChangeKind.Refused, GraphRegistry.UnknownText), Change(registry.Unregister("default")));
        Assert.Equal((GraphChangeKind.Refused, GraphRegistry.UnknownText), Change(registry.Unregister("zz")));
        Assert.Equal((GraphChangeKind.Refused, GraphRegistry.UnknownText), Change(registry.SaveChoice("zz")));

        File.WriteAllText(Path.Combine(a, "Keep.md"), "keep");
        Assert.Equal(GraphChangeKind.Done, registry.Unregister("a").Kind);
        Assert.Equal(["B"], registry.Read().Graphs.Select(g => g.Name).ToArray());
        Assert.Equal("keep", File.ReadAllText(Path.Combine(a, "Keep.md")));

        Assert.Equal(GraphChangeKind.Done, registry.SaveChoice("default").Kind);
        Assert.Equal("default", registry.Read().Saved);
    }

    private static (GraphChangeKind, string) Change(GraphChange change) => (change.Kind, change.Text);

    // AC-5: every refusal of Register is its fixed text and leaves graphs.json as it was.
    [Fact]
    public void Register_Refusals_WriteNothing()
    {
        string a = Folder("a");
        PrivateFile.CreateFolder(app);
        GraphRegistry registry = Registry();
        Assert.Equal(GraphChangeKind.Done, registry.Register("a", a).Kind);
        string file = Path.Combine(graphs, "file.txt");
        File.WriteAllText(file, "x");
        string link = Path.Combine(graphs, "link");
        Directory.CreateSymbolicLink(link, Folder("target"));
        // A folder reached through a linked parent that lands inside graph a.
        string linkedParent = Path.Combine(graphs, "to-a");
        Directory.CreateSymbolicLink(linkedParent, a);
        PrivateFile.CreateFolder(Path.Combine(a, "sub"));
        byte[] before = File.ReadAllBytes(FilePath);

        (string Name, string Path, string Text)[] cases =
        [
            ("a b", Folder("x"), GraphRegistry.InvalidNameText),
            (string.Empty, Folder("x"), GraphRegistry.InvalidNameText),
            ("Default", Folder("x"), GraphRegistry.ReservedNameText),
            ("A", Folder("x"), GraphRegistry.DuplicateNameText),
            ("x", Path.Combine("relative", "x"), GraphRegistry.RelativeText),
            ("x", Path.Combine(link, ".."), GraphRegistry.RelativeText),
            ("x", Path.Combine(graphs, ".", "x"), GraphRegistry.RelativeText),
            ("x", Path.Combine(graphs, "missing"), GraphRegistry.MissingText),
            ("x", file, GraphRegistry.NotFolderText),
            ("x", link, GraphRegistry.LinkText),
            ("x", a, GraphRegistry.OverlapText),
            ("x", Path.Combine(a, "sub"), GraphRegistry.OverlapText),
            ("x", graphs, GraphRegistry.OverlapText),
            ("x", Path.Combine(linkedParent, "sub"), GraphRegistry.OverlapText),
            ("x", app, GraphRegistry.OverlapText),
            ("x", parent, GraphRegistry.OverlapText),
        ];
        foreach ((string name, string path, string text) in cases)
        {
            Assert.Equal((GraphChangeKind.Refused, text), Change(registry.Register(name, path)));
        }

        Assert.Equal(before, File.ReadAllBytes(FilePath));
    }

    // AC-5: a 21st graph is refused.
    [Fact]
    public void Register_TwentyFirst_Refused()
    {
        GraphRegistry registry = Registry();
        for (int i = 0; i < GraphRegistry.MaxGraphs; i++)
        {
            Assert.Equal(GraphChangeKind.Done, registry.Register("g" + i, Folder("g" + i)).Kind);
        }

        byte[] before = File.ReadAllBytes(FilePath);

        Assert.Equal((GraphChangeKind.Refused, GraphRegistry.FullText), Change(registry.Register("more", Folder("more"))));
        Assert.Equal(before, File.ReadAllBytes(FilePath));
    }

    // AC-5: folders that differ only in case overlap when the seam says the file system ignores case, else not.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Register_CaseOnlyDifference_FollowsTheSeam(bool ignoresCase)
    {
        string lower = Folder("work");
        string upper = Path.Combine(graphs, "WORK");
        PrivateFile.CreateFolder(upper);
        GraphRegistry registry = new GraphRegistry(app) { IgnoresCase = _ => ignoresCase };
        Assert.Equal(GraphChangeKind.Done, registry.Register("a", lower).Kind);

        GraphChange change = registry.Register("b", upper);

        Assert.Equal(ignoresCase ? GraphChangeKind.Refused : GraphChangeKind.Done, change.Kind);
    }

    // AC-6: the checks run again on every open: a folder replaced by a link, or moved inside another graph, fails.
    [Fact]
    public void Resolve_RechecksOnEveryOpen()
    {
        string a = Folder("a");
        string b = Folder("b");
        GraphRegistry registry = Registry();
        Assert.Equal(GraphChangeKind.Done, registry.Register("a", a).Kind);
        Assert.Equal(GraphChangeKind.Done, registry.Register("b", b).Kind);
        Assert.Equal(GraphResolveKind.Opened, registry.Resolve("a", null).Kind);

        Directory.Delete(a);
        Directory.CreateSymbolicLink(a, Folder("elsewhere"));
        GraphResolution linked = registry.Resolve("a", null);
        Assert.Equal((GraphResolveKind.Failed, "Can't open graph a: the folder is a link."), (linked.Kind, linked.ErrorText));

        Directory.Delete(a);
        Directory.CreateSymbolicLink(a, Path.Combine(b, "inner"));
        PrivateFile.CreateFolder(Path.Combine(b, "inner"));
        Assert.Equal(GraphResolveKind.Failed, registry.Resolve("a", null).Kind);

        Directory.Delete(a);
        File.WriteAllText(a, "x");
        GraphResolution notFolder = registry.Resolve("a", null);
        Assert.Equal((GraphResolveKind.Failed, GraphRegistry.NotFolderReason), (notFolder.Kind, notFolder.Reason));
    }

    // AC-6 (review nit): a stored path with a ".." part fails its open check, so the stores never open a path through a
    // link the checks didn't see.
    [Fact]
    public void Resolve_StoredDotDotPath_Fails()
    {
        string target = Folder("target");
        PrivateFile.CreateFolder(Path.Combine(target, "x"));
        string link = Path.Combine(graphs, "link");
        Directory.CreateSymbolicLink(link, Path.Combine(target, "x"));
        WriteFile(Json("a", ("a", Path.Combine(link, ".."))));

        GraphResolution opened = Registry().Resolve(null, null);

        Assert.Equal((GraphResolveKind.Failed, GraphRegistry.RelativeReason, null), (opened.Kind, opened.Reason, opened.Root));
    }

    // AC-6: the default graph's folder may be a link; overlap compares its real path.
    [Fact]
    public void DefaultFolderAsLink_ComparedByRealPath()
    {
        string real = Folder("real-app");
        Directory.CreateSymbolicLink(app, real);
        GraphRegistry registry = Registry();

        GraphResolution resolved = registry.Resolve(null, null);
        Assert.Equal((GraphResolveKind.Opened, app), (resolved.Kind, resolved.Root));
        string inside = Path.Combine(real, "inside");
        PrivateFile.CreateFolder(inside);
        Assert.Equal((GraphChangeKind.Refused, GraphRegistry.OverlapText), Change(registry.Register("x", inside)));
        Assert.Equal(GraphChangeKind.Done, registry.Register("y", Folder("apart")).Kind);
        Assert.Equal(GraphResolveKind.Opened, registry.Resolve("y", null).Kind);
    }

    // AC-9: a write is refused when graphs.json changed since it was read; the other writer's bytes stay.
    [Fact]
    public void Write_FileChangedMeanwhile_Refused()
    {
        string a = Folder("a");
        GraphRegistry registry = Registry();
        Assert.Equal(GraphChangeKind.Done, registry.Register("a", a).Kind);
        string other = Json("default");
        registry.BeforeWrite = () => File.WriteAllText(FilePath, other);

        Assert.Equal((GraphChangeKind.Refused, GraphRegistry.ChangedText), Change(registry.Register("b", Folder("b"))));
        Assert.Equal(other, File.ReadAllText(FilePath));
        Assert.Empty(Directory.GetFiles(app, "*.tmp"));
    }

    // AC-4: an unreadable file is never overwritten by a change.
    [Fact]
    public void Changes_UnreadableFile_Refused()
    {
        WriteFile("{broken");
        GraphRegistry registry = Registry();

        Assert.Equal((GraphChangeKind.Refused, GraphRegistry.UnreadableText), Change(registry.Register("a", Folder("a"))));
        Assert.Equal((GraphChangeKind.Refused, GraphRegistry.UnreadableText), Change(registry.SaveChoice("default")));
        Assert.Equal("{broken", File.ReadAllText(FilePath));
    }

    // Feedback (review-security 2): a folder the seam calls open to others or not the user's is refused when
    // registering, with its fixed text and graphs.json unchanged, and fails on every open with its reason.
    [Theory]
    [InlineData(false, GraphRegistry.OpenToOthersText, GraphRegistry.OpenToOthersReason)]
    [InlineData(true, GraphRegistry.NotOwnedText, GraphRegistry.NotOwnedReason)]
    public void Access_NotPrivate_RefusedAndFailsOnOpen(bool notOwned, string text, string reason)
    {
        GraphFolderAccess access = notOwned ? GraphFolderAccess.NotOwned : GraphFolderAccess.OpenToOthers;
        string a = Folder("a");
        string b = Folder("b");
        GraphRegistry registry = Registry();
        Assert.Equal(GraphChangeKind.Done, registry.Register("a", a).Kind);
        Assert.Equal(GraphChangeKind.Done, registry.SaveChoice("a").Kind);
        byte[] before = File.ReadAllBytes(FilePath);
        string realB = GraphRegistry.RealPath(b);
        GraphRegistry probed = new GraphRegistry(app) { Access = path => path == realB ? access : GraphFolderAccess.Private };

        Assert.Equal((GraphChangeKind.Refused, text), Change(probed.Register("b", b)));
        Assert.Equal(before, File.ReadAllBytes(FilePath));

        GraphRegistry closed = new GraphRegistry(app) { Access = _ => access };
        GraphResolution opened = closed.Resolve(null, null);
        Assert.Equal((GraphResolveKind.Failed, reason, null), (opened.Kind, opened.Reason, opened.Root));
        Assert.Equal($"Can't open graph a: {reason}.", opened.ErrorText);
        // default is the app folder, which the access check never looks at.
        Assert.Equal(GraphResolveKind.Opened, closed.Resolve("default", null).Kind);
        Assert.Equal(before, File.ReadAllBytes(FilePath));
    }

    // Feedback (review-security 2): the real probe reads the folder's mode: group or other bits are open to others, a
    // folder the user can't list is not theirs, and 0700 is private. Windows has no such bits: always private.
    [Fact]
    public void ProbeAccess_FollowsTheMode()
    {
        string folder = Folder("probe");
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal(GraphFolderAccess.Private, GraphRegistry.ProbeAccess(folder));
            return;
        }

        Assert.Equal(GraphFolderAccess.Private, GraphRegistry.ProbeAccess(folder));
        File.SetUnixFileMode(folder, PrivateFile.FolderBits | UnixFileMode.GroupRead | UnixFileMode.GroupExecute);
        Assert.Equal(GraphFolderAccess.OpenToOthers, GraphRegistry.ProbeAccess(folder));
        File.SetUnixFileMode(folder, PrivateFile.FolderBits | UnixFileMode.OtherExecute);
        Assert.Equal(GraphFolderAccess.OpenToOthers, GraphRegistry.ProbeAccess(folder));
        try
        {
            // Without even the owner's read bit the folder can't be listed, as another user's 0700 folder can't.
            File.SetUnixFileMode(folder, UnixFileMode.None);
            Assert.Equal(GraphFolderAccess.NotOwned, GraphRegistry.ProbeAccess(folder));
        }
        finally
        {
            File.SetUnixFileMode(folder, PrivateFile.FolderBits);
        }

        Assert.Equal(GraphFolderAccess.NotOwned, GraphRegistry.ProbeAccess(Path.Combine(graphs, "missing")));
    }

    // Feedback (review-security 2): off Windows, registering a real folder made with the usual 0755 is refused.
    [Fact]
    public void Register_FolderWithGroupBits_Refused()
    {
        string folder = Folder("shared");
        GraphRegistry registry = Registry();
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal(GraphChangeKind.Done, registry.Register("shared", folder).Kind);
            return;
        }

        File.SetUnixFileMode(folder, PrivateFile.FolderBits | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
            | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);

        Assert.Equal((GraphChangeKind.Refused, GraphRegistry.OpenToOthersText), Change(registry.Register("shared", folder)));
        Assert.False(File.Exists(FilePath));
    }

    // 1088 AC-12: the checks of Register on their own: the same texts, and nothing is written.
    [Fact]
    public void CheckNewNameAndFolder_LikeRegister_WriteNothing()
    {
        string used = Folder("used");
        string free = Folder("free");
        WriteFile(Json("default", ("Work", used)));
        Dictionary<string, string> before = Snapshot();
        GraphRegistry registry = Registry();

        foreach (string name in new[] { "", "a b", "default", "Default", "work", "Work", "new" })
        {
            GraphChange change = registry.CheckNewName(name);
            Assert.Equal(name == "new" ? (GraphChangeKind.Done, "") : Change(registry.Register(name, free)), Change(change));
        }

        foreach (string folder in new[] { used, app, graphs, Path.Combine(parent, "gone"), FilePath, "relative" })
        {
            Assert.Equal(Change(registry.Register("new", folder)), Change(registry.CheckNewFolder(folder)));
        }

        Assert.Equal((GraphChangeKind.Done, ""), Change(registry.CheckNewFolder(free)));
        Assert.Equal(before, Snapshot());
    }

    // 1088 AC-12: with a full or unreadable registry neither passes.
    [Fact]
    public void CheckNewNameAndFolder_FullOrUnreadable_Refused()
    {
        string free = Folder("free");
        WriteFile(Json("default", [.. Enumerable.Range(1, GraphRegistry.MaxGraphs).Select(i => ("g" + i, Folder("g" + i)))]));
        Assert.Equal((GraphChangeKind.Refused, GraphRegistry.FullText), Change(Registry().CheckNewName("new")));
        Assert.Equal((GraphChangeKind.Refused, GraphRegistry.FullText), Change(Registry().CheckNewFolder(free)));

        WriteFile("broken");
        Assert.Equal((GraphChangeKind.Refused, GraphRegistry.UnreadableText), Change(Registry().CheckNewName("new")));
        Assert.Equal((GraphChangeKind.Refused, GraphRegistry.UnreadableText), Change(Registry().CheckNewFolder(free)));
    }

    // 1088 AC-12: a folder others can open passes the check, since the restore closes it, but Register still refuses it.
    [Fact]
    public void CheckNewFolder_OpenToOthers_Passes()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string free = Folder("free");
        File.SetUnixFileMode(free, (UnixFileMode)0b111_101_101);

        Assert.Equal(GraphChangeKind.Done, Registry().CheckNewFolder(free).Kind);
        Assert.Equal((GraphChangeKind.Refused, GraphRegistry.OpenToOthersText), Change(Registry().Register("new", free)));
    }
}
