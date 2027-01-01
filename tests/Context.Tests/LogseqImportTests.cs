using System.Security.Cryptography;
using System.Text;

namespace Context.Tests;

// 662: importing a LogSeq graph folder (Core): the scan only reads, the import creates notes create-only.
public sealed class LogseqImportTests : IDisposable
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4];
    private static readonly byte[] Pdf = Encoding.ASCII.GetBytes("%PDF-1.4\nx\n");

    private readonly string parent;
    private readonly string root;
    private readonly string graph;

    public LogseqImportTests()
    {
        parent = Path.Combine(Path.GetTempPath(), "context-logseq-" + Guid.NewGuid().ToString("N"));
        root = Path.Combine(parent, "Context");
        graph = Path.Combine(parent, "graph");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(graph);
    }

    public void Dispose()
    {
        if (Directory.Exists(parent))
        {
            Directory.Delete(parent, recursive: true);
        }
    }

    private NoteStore Notes() => new(root);

    private void Write(string relative, string text) => WriteBytes(relative, Encoding.UTF8.GetBytes(text));

    private void WriteBytes(string relative, byte[] bytes)
    {
        string path = Path.Combine(graph, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
    }

    private void WriteContext(string relative, string text)
    {
        string path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private (LogseqImportPlan Plan, LogseqImportResult Result) Run()
    {
        NoteStore notes = Notes();
        LogseqImportPlan plan = LogseqImport.Scan(graph, notes);
        LogseqImportResult result = LogseqImport.ImportGraph(plan, notes, new NoteAttachments(notes));
        return (plan, result);
    }

    private string Text(string name)
    {
        NoteStore notes = Notes();
        Assert.True(notes.TryFind(name, out NoteInfo? note), "missing note " + name);
        return File.ReadAllText(note!.Path);
    }

    // Every file and folder below the folder: path, then SHA-256 (files) and the last write time.
    private static SortedDictionary<string, string> Snapshot(string folder)
    {
        SortedDictionary<string, string> found = new(StringComparer.Ordinal);
        foreach (string path in Directory.EnumerateFileSystemEntries(folder, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(folder, path).Replace('\\', '/');
            FileSystemInfo info = Directory.Exists(path) && new FileInfo(path).LinkTarget is null
                ? new DirectoryInfo(path)
                : new FileInfo(path);
            string hash = info is FileInfo file && file.LinkTarget is null && file.Exists
                ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))
                : "-";
            found[relative] = hash + " " + info.LastWriteTimeUtc.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        return found;
    }

    // AC-1: page names from the file name (___ and %2F as namespaces), from a leading title::, any case of .md;
    // namespaces become subpages; a missing parent is created as its heading, from its own page when the graph has
    // one, and an existing plain note is reused as the parent.
    [Fact]
    public void Pages_NamesNamespacesAndParents()
    {
        Write("pages/a.md", "own a\n");
        Write("pages/a___b___c.md", "body c\n");
        Write("pages/x%2Fy.md", "y text\n");
        Write("pages/t.md", "title:: Real/Name\nfoo\n");
        Write("pages/Upper.MD", "upper\n");
        Write("pages/.hidden.md", "hidden\n");
        Write("pages/sub/inner.md", "inner\n");
        Write("pages/caf%C3%A9.md", "coffee\n");
        WriteContext("x.md", "# x\nkeep\n");

        (LogseqImportPlan plan, LogseqImportResult result) = Run();

        Assert.Equal(LogseqRefusal.None, plan.Refusal);
        Assert.Equal("# a\nown a\n", Text("a"));
        Assert.Equal("# b\n", Text("a/b"));
        Assert.Equal("# c\nbody c\n", Text("a/b/c"));
        Assert.Equal("# y\ny text\n", Text("x/y"));
        Assert.Equal("# x\nkeep\n", Text("x"));
        Assert.Equal("# Real\n", Text("Real"));
        Assert.Equal("# Name\ntitle:: Real/Name\nfoo\n", Text("Real/Name"));
        Assert.Equal("# Upper\nupper\n", Text("Upper"));
        Assert.Equal("# café\ncoffee\n", Text("café"));
        Assert.False(Notes().TryFind("inner", out _));
        Assert.False(Notes().TryFind(".hidden", out _));
        Assert.Equal(
            ["Real", "Real/Name", "Upper", "a", "a/b", "a/b/c", "café", "x", "x/y"],
            Notes().List().Select(n => n.Name).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(8, result.Pages);
        Assert.Empty(result.Failures);
        Assert.Equal(LogseqNoteKind.Parent, Assert.Single(plan.Notes, n => n.Name == "a/b").Kind);
    }

    // AC-1: the file-name rules on their own.
    [Theory]
    [InlineData("a___b", "a/b")]
    [InlineData("a%2Fb", "a/b")]
    [InlineData("a%2fb", "a/b")]
    [InlineData("100%", "100%")]
    [InlineData("bad%FFx", "bad%FFx")]
    [InlineData("plain", "plain")]
    public void PageName_DecodesNamespaces(string stem, string expected)
    {
        Assert.Equal(expected, LogseqImport.PageName(stem));
    }

    // AC-2: yyyy_MM_dd.md with ASCII digits and a real date becomes the top-level daily note; anything else is listed.
    [Fact]
    public void Journals_DailyNotes_OtherNamesSkipped()
    {
        Write("journals/2024_01_31.md", "- day\n");
        Write("journals/2024_02_30.md", "bad date\n");
        Write("journals/2024_1_1.md", "short\n");
        Write("journals/٢٠٢٤_01_01.md", "arabic digits\n");
        Write("journals/notes.md", "other\n");

        (LogseqImportPlan plan, LogseqImportResult result) = Run();

        Assert.Equal("# 2024-01-31\n- day\n", Text("2024-01-31"));
        Assert.Equal(1, result.Journals);
        Assert.Equal(0, result.Pages);
        Assert.Equal(1, plan.JournalCount);
        Assert.All(plan.Skipped, s => Assert.Equal(LogseqSkipKind.NotJournalDate, s.Kind));
        Assert.Equal(
            new[] { "journals/2024_02_30.md", "journals/2024_1_1.md", "journals/notes.md", "journals/٢٠٢٤_01_01.md" }
                .Order(StringComparer.Ordinal),
            plan.Skipped.Select(s => s.File).ToArray());
        Assert.Single(Notes().List());
    }

    // AC-3: links, tags, block refs, queries and CRLF stay as written; leading key:: lines are the note's attributes.
    [Fact]
    public void Text_KeptAsWritten_PropertiesAreAttributes()
    {
        string body = "role:: Boss\r\nteam:: [[Core]]\r\n- see [[Other page]] #tag #[[long tag]] ((6512-ab))\r\n"
            + "- {{query (and [[x]] (task TODO))}}\r\n  - nested:: stays\r\n";
        Write("pages/Person.md", body);

        Run();

        string text = Text("Person");
        Assert.Equal("# Person\n" + body, text);
        IReadOnlyList<PageAttribute> attributes = AttributeParser.Parse(text);
        Assert.Equal(["role", "team"], attributes.Select(a => a.Key).ToArray());
        Assert.Equal(["Boss", "[[Core]]"], attributes.Select(a => a.Value).ToArray());
    }

    // AC-4: TODO/LATER, DOING/NOW and DONE become global todos (nested blocks too), never inside fences.
    [Fact]
    public void Todos_BecomeGlobal_NotInFences()
    {
        Write("pages/Work.md", "- TODO a\n  - LATER b\n\t- DOING c\n- NOW d\n- DONE e\n```\n- TODO f\n```\n");

        Run();

        string text = Text("Work");
        Assert.Equal("# Work\n- GLATER a\n  - GLATER b\n\t- GNOW c\n- GNOW d\n- GDONE e\n```\n- TODO f\n```\n", text);
        Assert.Equal(["a", "b", "c", "d"], NoteTodoParser.Parse(text).Select(t => t.Text).ToArray());
        Assert.Equal("e", Assert.Single(NoteTodoParser.ParseDone(text)).Text);
    }

    // AC-4: a page that is not strict UTF-8, one over 5 MB and one that grows past 5 MB with its heading are skipped
    // with their reasons; an empty page is an empty note.
    [Fact]
    public void Pages_NotUtf8OrTooLarge_Skipped()
    {
        WriteBytes("pages/latin.md", [0x63, 0x61, 0x66, 0xE9, 0x0A]);
        WriteBytes("pages/huge.md", Enumerable.Repeat((byte)'a', (int)NoteStore.MaxImportBytes + 1).ToArray());
        WriteBytes("pages/grows.md", Enumerable.Repeat((byte)'a', (int)NoteStore.MaxImportBytes - 3).ToArray());
        WriteBytes("pages/empty.md", []);

        (LogseqImportPlan plan, LogseqImportResult result) = Run();

        Assert.Equal(
            [("pages/grows.md", LogseqSkipKind.TooLarge), ("pages/huge.md", LogseqSkipKind.TooLarge), ("pages/latin.md", LogseqSkipKind.NotUtf8)],
            plan.Skipped.Select(s => (s.File, s.Kind)).ToArray());
        Assert.Equal("# empty\n", Text("empty"));
        Assert.Equal(1, result.Pages);
    }

    // AC-5: images and links into assets/ are copied as attachments and their destinations rewritten; anything else
    // (outside assets, absolute, a directory, over 10 MB, the wrong bytes, in a code span) stays as written. A file with
    // the wrong bytes is planned (its extension is known) but not copied.
    [Fact]
    public void Assets_InsideAssets_Copied_OthersStay()
    {
        WriteBytes("assets/pic.png", Png);
        WriteBytes("assets/doc.pdf", Pdf);
        WriteBytes("assets/sub/my pic.png", Png);
        WriteBytes("assets/fake.png", Encoding.UTF8.GetBytes("not a png"));
        WriteBytes("assets/big.png", [.. Png, .. new byte[(int)NoteAttachments.MaxBytes]]);
        WriteBytes("assets/notes.txt", Encoding.UTF8.GetBytes("text"));
        Directory.CreateDirectory(Path.Combine(graph, "assets", "folder.png"));
        File.WriteAllBytes(Path.Combine(parent, "outside.png"), Png);
        string body = "![p](../assets/pic.png)\n[d](../assets/doc.pdf)\n![again](../assets/pic.png)\n"
            + "![s](../assets/sub/my%20pic.png)\n![o](../../outside.png)\n![abs](" + Path.Combine(graph, "assets", "pic.png").Replace('\\', '/') + ")\n"
            + "![f](../assets/fake.png)\n![b](../assets/big.png)\n![dir](../assets/folder.png)\n[t](../assets/notes.txt)\n"
            + "`![c](../assets/pic.png)`\n![w](https://example.com/x.png)\n";
        Write("pages/Gallery.md", body);

        (LogseqImportPlan plan, LogseqImportResult result) = Run();

        Assert.Equal(4, plan.AssetCount);
        Assert.Equal(3, result.Copied);
        Assert.Equal(4, result.Assets);
        string expected = "# Gallery\n![p](.attachments/pic.png)\n[d](.attachments/doc.pdf)\n![again](.attachments/pic.png)\n"
            + "![s](.attachments/my-pic.png)\n![o](../../outside.png)\n![abs](" + Path.Combine(graph, "assets", "pic.png").Replace('\\', '/') + ")\n"
            + "![f](../assets/fake.png)\n![b](../assets/big.png)\n![dir](../assets/folder.png)\n[t](../assets/notes.txt)\n"
            + "`![c](../assets/pic.png)`\n![w](https://example.com/x.png)\n";
        Assert.Equal(expected, Text("Gallery"));
        string attachments = Path.Combine(root, NoteAttachments.FolderName);
        Assert.Equal(
            ["doc.pdf", "my-pic.png", "pic.png"],
            Directory.GetFiles(attachments).Select(p => Path.GetFileName(p)).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(Png, File.ReadAllBytes(Path.Combine(attachments, "pic.png")));
        Assert.Empty(result.Failures);
    }

    // AC-5: an asset reached through a symbolic link below the graph stays as text and is not copied.
    [Fact]
    public void Assets_ThroughALink_Stay()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string real = Path.Combine(parent, "real");
        Directory.CreateDirectory(real);
        File.WriteAllBytes(Path.Combine(real, "pic.png"), Png);
        Directory.CreateDirectory(Path.Combine(graph, "assets"));
        Directory.CreateSymbolicLink(Path.Combine(graph, "assets", "linked"), real);
        File.CreateSymbolicLink(Path.Combine(graph, "assets", "file.png"), Path.Combine(real, "pic.png"));
        Write("pages/L.md", "![a](../assets/linked/pic.png)\n![b](../assets/file.png)\n");

        (LogseqImportPlan plan, LogseqImportResult result) = Run();

        Assert.Equal(0, plan.AssetCount);
        Assert.Equal(0, result.Copied);
        Assert.Equal("# L\n![a](../assets/linked/pic.png)\n![b](../assets/file.png)\n", Text("L"));
        Assert.False(Directory.Exists(Path.Combine(root, NoteAttachments.FolderName)));
    }

    // AC-5: the destination rules on their own (string work, then the checks on disk).
    [Theory]
    [InlineData("../assets/pic.png", true)]
    [InlineData("../assets/../assets/pic.png", true)]
    [InlineData("../../outside.png", false)]
    [InlineData("../assets", false)]
    [InlineData("pic.png", false)]
    [InlineData("../assets/missing.png", false)]
    [InlineData("", false)]
    [InlineData("file:../assets/pic.png", false)]
    public void AssetPath_OnlyInsideAssets(string destination, bool taken)
    {
        WriteBytes("assets/pic.png", Png);
        File.WriteAllBytes(Path.Combine(parent, "outside.png"), Png);

        string? path = LogseqImport.AssetPath(graph, Path.Combine(graph, "pages"), destination);

        Assert.Equal(taken, path is not null);
    }

    // AC-6: the scan writes nothing; clashes with Context notes (sensitive too, ignoring case) and between graph pages
    // (the first in ordinal file order is planned) are listed with every skipped file.
    [Fact]
    public void Scan_WritesNothing_ListsClashesAndSkipped()
    {
        WriteContext("Plan.md", "# Plan\n");
        WriteContext("Secret" + NoteStore.SensitiveExtension, "sealed");
        Write("pages/plan.md", "graph plan\n");
        Write("pages/secret.md", "graph secret\n");
        Write("pages/dup.md", "first\n");
        Write("pages/x.md", "title:: DUP\nsecond\n");
        Write("pages/new.md", "new\n");
        Write("pages/other.org", "org\n");
        Write("journals/bad.md", "bad\n");
        SortedDictionary<string, string> before = Snapshot(parent);

        LogseqImportPlan plan = LogseqImport.Scan(graph, Notes());

        Assert.Equal(before, Snapshot(parent));
        Assert.Equal(["dup", "new"], plan.Notes.Select(n => n.Name).ToArray());
        Assert.Equal(
            [
                (LogseqSkipKind.AlreadyInContext, "pages/plan.md", "plan", (string?)null),
                (LogseqSkipKind.AlreadyInContext, "pages/secret.md", "secret", null),
                (LogseqSkipKind.SameName, "pages/x.md", "DUP", "pages/dup.md"),
            ],
            plan.Clashes.Select(c => (c.Kind, c.File, c.Name!, c.Detail)).ToArray());
        Assert.Equal(
            [(LogseqSkipKind.NotJournalDate, "journals/bad.md"), (LogseqSkipKind.NotMarkdown, "pages/other.org")],
            plan.Skipped.Select(s => (s.Kind, s.File)).ToArray());
        Assert.Equal((2, 0, 0), (plan.PageCount, plan.JournalCount, plan.AssetCount));
        Assert.Equal("LogseqImportPlan", plan.ToString());
    }

    // AC-7: a note that appears between the scan and the import is not touched; existing notes, attachments and
    // todos.json keep their bytes.
    [Fact]
    public void Import_NoteAppearedAfterScan_NotTouched()
    {
        WriteContext("Old.md", "# Old\nold\n");
        WriteContext(Path.Combine(NoteAttachments.FolderName, "pic.png"), "existing attachment");
        WriteContext("todos.json", "[]");
        WriteBytes("assets/pic.png", Png);
        Write("pages/Fresh.md", "graph fresh\n");
        Write("pages/Other.md", "![p](../assets/pic.png)\n");
        NoteStore notes = Notes();
        LogseqImportPlan plan = LogseqImport.Scan(graph, notes);
        WriteContext("fresh.md", "# fresh\nmine\n");
        SortedDictionary<string, string> before = Snapshot(root);

        LogseqImportResult result = LogseqImport.ImportGraph(plan, notes, new NoteAttachments(notes));

        LogseqFailure failure = Assert.Single(result.Failures);
        Assert.Equal((LogseqFailureKind.Exists, "Fresh"), (failure.Kind, failure.Name));
        SortedDictionary<string, string> after = Snapshot(root);
        foreach (KeyValuePair<string, string> entry in before.Where(e => !Directory.Exists(Path.Combine(root, e.Key))))
        {
            Assert.Equal(entry.Value, after[entry.Key]);
        }

        Assert.Equal("# Other\n![p](.attachments/pic-2.png)\n", Text("Other"));
        Assert.Equal(1, result.Pages);
    }

    // AC-8: after the scan and the import every file and folder of the graph has the same name, bytes and time.
    [Fact]
    public void Import_GraphUnchanged()
    {
        WriteBytes("assets/pic.png", Png);
        Write("pages/a___b.md", "- TODO x\n![p](../assets/pic.png)\n");
        Write("journals/2024_03_01.md", "- DONE y\n");
        Write("logseq/config.edn", "{}");
        SortedDictionary<string, string> before = Snapshot(graph);

        (LogseqImportPlan _, LogseqImportResult result) = Run();

        Assert.Equal(before, Snapshot(graph));
        Assert.Equal((2, 1, 1), (result.Pages, result.Journals, result.Copied));
    }

    // AC-9: no pages or journals folder, a relative path, a folder inside the Context folder or holding it, and more
    // than 5000 files are refused before anything is planned.
    [Fact]
    public void Scan_Refusals()
    {
        Assert.Equal(LogseqRefusal.NotGraph, LogseqImport.Scan(graph, Notes()).Refusal);
        Assert.Equal(LogseqRefusal.NotGraph, LogseqImport.Scan("graph", Notes()).Refusal);
        Write("pages/a.md", "a\n");
        Directory.CreateDirectory(Path.Combine(root, "inner", "pages"));
        Assert.Equal(LogseqRefusal.InsideContext, LogseqImport.Scan(Path.Combine(root, "inner"), Notes()).Refusal);
        Assert.Equal(LogseqRefusal.InsideContext, LogseqImport.Scan(root, Notes()).Refusal);
        Directory.CreateDirectory(Path.Combine(parent, "pages"));
        Assert.Equal(LogseqRefusal.InsideContext, LogseqImport.Scan(parent, Notes()).Refusal);
        Assert.Equal(LogseqRefusal.None, LogseqImport.Scan(graph, Notes()).Refusal);
    }

    // AC-9: 5000 files are planned, 5001 refused.
    [Fact]
    public void Scan_MoreThan5000Files_Refused()
    {
        string pages = Path.Combine(graph, "pages");
        string journals = Path.Combine(graph, "journals");
        Directory.CreateDirectory(pages);
        Directory.CreateDirectory(journals);
        for (int i = 0; i < 4999; i++)
        {
            File.WriteAllBytes(Path.Combine(pages, $"p{i}.md"), []);
        }

        File.WriteAllBytes(Path.Combine(journals, "2024_01_01.md"), []);
        Assert.Equal(LogseqRefusal.None, LogseqImport.Scan(graph, Notes()).Refusal);

        File.WriteAllBytes(Path.Combine(pages, "extra.md"), []);
        LogseqImportPlan plan = LogseqImport.Scan(graph, Notes());

        Assert.Equal(LogseqRefusal.TooManyFiles, plan.Refusal);
        Assert.Empty(plan.Notes);
        Assert.Empty(Directory.EnumerateFileSystemEntries(root));
    }

    // AC-9: a pages folder that is a symbolic link is no graph folder.
    [Fact]
    public void Scan_LinkedPagesFolder_NotGraph()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string real = Path.Combine(parent, "real-pages");
        Directory.CreateDirectory(real);
        File.WriteAllText(Path.Combine(real, "a.md"), "a\n");
        Directory.CreateSymbolicLink(Path.Combine(graph, "pages"), real);

        Assert.Equal(LogseqRefusal.NotGraph, LogseqImport.Scan(graph, Notes()).Refusal);
    }

    // AC-1: a page under a sensitive note can't be placed and is skipped with its reason.
    [Fact]
    public void Pages_UnderSensitiveNote_Skipped()
    {
        WriteContext("Secret" + NoteStore.SensitiveExtension, "sealed");
        Write("pages/Secret___child.md", "c\n");

        LogseqImportPlan plan = LogseqImport.Scan(graph, Notes());

        Assert.Empty(plan.Notes);
        Assert.Equal(LogseqSkipKind.ParentSensitive, Assert.Single(plan.Skipped).Kind);
    }

    // The plain records print only their type names.
    [Fact]
    public void Records_ToString_TypeNames()
    {
        Assert.Equal("LogseqImportResult", new LogseqImportResult(0, 0, 0, 0, []).ToString());
        Assert.Equal("LogseqSkip", new LogseqSkip(LogseqSkipKind.NotUtf8, "f", "n", "d").ToString());
        Assert.Equal("LogseqFailure", new LogseqFailure(LogseqFailureKind.Exists, "n").ToString());
        Assert.Equal("LogseqPlannedNote", new LogseqPlannedNote(LogseqNoteKind.Page, "n", "n", null, null, "f", []).ToString());
    }

    // Job 895 AC-2, AC-6: a graph page with a Windows device name is skipped as not regular; the rest imports.
    [Fact]
    public void Import_DeviceNamedPage_SkippedAsNotRegular()
    {
        string device = Path.Combine(graph, "pages", "con.md");
        Write("pages/Fresh.md", "graph fresh\n");
        try
        {
            DeviceFile.Write(device, "device-named\n");

            (LogseqImportPlan plan, LogseqImportResult result) = Run();

            LogseqSkip skip = Assert.Single(plan.Skipped);
            Assert.Equal((LogseqSkipKind.NotRegular, "pages/con.md"), (skip.Kind, skip.File));
            Assert.Equal(1, result.Pages);
            Assert.Equal(["Fresh"], Notes().List().Select(n => n.Name));
        }
        finally
        {
            DeviceFile.Delete(device);
        }
    }

    // 927 AC-1, AC-5: an asset that was a regular file at the scan and is a link to a PNG outside the graph by the
    // import is refused: nothing is stored and the note keeps its link.
    [Fact]
    public void Assets_SwappedForALinkAfterTheScan_Refused()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        WriteBytes("assets/pic.png", Png);
        string outside = Path.Combine(parent, "outside.png");
        File.WriteAllBytes(outside, Png);
        Write("pages/L.md", "![a](../assets/pic.png)\n");
        NoteStore notes = Notes();
        LogseqImportPlan plan = LogseqImport.Scan(graph, notes);
        Assert.Equal(1, plan.AssetCount);

        string asset = Path.Combine(graph, "assets", "pic.png");
        File.Delete(asset);
        File.CreateSymbolicLink(asset, outside);
        LogseqImportResult result = LogseqImport.ImportGraph(plan, notes, new NoteAttachments(notes));

        Assert.Equal(0, result.Copied);
        Assert.Equal("# L\n![a](../assets/pic.png)\n", Text("L"));
        Assert.False(Directory.Exists(Path.Combine(root, NoteAttachments.FolderName)));
    }

    // 927 AC-1, AC-9, AC-11: one graph import reads at most 200 MiB of assets, in order, over its pages. The 10 MiB
    // asset that would go over is skipped unread with one OverTotal line, its link stays, and the asset after it that
    // fits is still stored; the asset step is no failure.
    [Fact]
    public void Assets_OverTheTotal_SkippedNamedLaterAssetsKept()
    {
        StringBuilder first = new StringBuilder();
        for (int k = 1; k <= 20; k++)
        {
            Padded($"assets/p{k}.png", NoteAttachments.MaxBytes - 1024);
            first.Append($"![](../assets/p{k}.png)\n");
        }

        Padded("assets/big.png", NoteAttachments.MaxBytes);
        Padded("assets/last.png", 20 * 1024);
        Write("pages/A.md", first.ToString());
        Write("pages/B.md", "![](../assets/big.png)\n![](../assets/last.png)\n");

        (LogseqImportPlan plan, LogseqImportResult result) = Run();

        Assert.Equal(22, plan.AssetCount);
        Assert.Equal(21, result.Copied);
        Assert.Equal(22, result.Assets);
        LogseqFailure failure = Assert.Single(result.Failures);
        Assert.Equal(LogseqFailureKind.OverTotal, failure.Kind);
        Assert.Equal("assets/big.png", failure.Name);
        Assert.Equal("# B\n![](../assets/big.png)\n![](.attachments/last.png)\n", Text("B"));
        string folder = Path.Combine(root, NoteAttachments.FolderName);
        Assert.Equal(21, Directory.GetFiles(folder).Length);
        Assert.False(File.Exists(Path.Combine(folder, "big.png")));
    }

    // 1181 AC-5, AC-9: of two pages that would be templates for daily notes, the second is skipped naming the first;
    // a declaring page outside templates is imported as it is.
    [Fact]
    public void Plan_SecondDailyTemplate_Skipped()
    {
        Write("pages/templates___A.md", "template-for:: daily notes\n- a\n");
        Write("pages/templates___B.md", "template-for:: daily notes\n- b\n");
        Write("pages/Notes.md", "template-for:: daily notes\n- n\n");

        (LogseqImportPlan plan, LogseqImportResult result) = Run();

        LogseqSkip skip = Assert.Single(plan.Skipped);
        Assert.Equal((LogseqSkipKind.SecondDailyTemplate, "pages/templates___B.md", "A"), (skip.Kind, skip.File, skip.Detail));
        Assert.Contains("- a", Text("templates/A"), StringComparison.Ordinal);
        Assert.Contains("- n", Text("Notes"), StringComparison.Ordinal);
        Assert.False(Notes().TryFind("templates/B", out _));
    }

    // 1181 AC-9: a template already in Context counts as the first.
    [Fact]
    public void Plan_TemplateAlreadyInContext_GraphOneSkipped()
    {
        WriteContext("templates/Day.md", "template-for:: daily notes\n");
        Write("pages/templates___B.md", "template-for:: daily notes\n- b\n");

        (LogseqImportPlan plan, _) = Run();

        LogseqSkip skip = Assert.Single(plan.Skipped);
        Assert.Equal((LogseqSkipKind.SecondDailyTemplate, "Day"), (skip.Kind, skip.Detail));
        Assert.Equal("template-for:: daily notes\n", File.ReadAllText(Path.Combine(root, "templates", "Day.md")));
    }

    // A PNG header padded with zeros to the given length (sparse where the file system allows it).
    private void Padded(string relative, long length)
    {
        WriteBytes(relative, Png);
        using FileStream stream = new FileStream(Path.Combine(graph, relative), FileMode.Open, FileAccess.Write);
        stream.SetLength(length);
    }
}
