using System.Text;

namespace Context.Tests;

// 139 AC-1 to AC-5, AC-11: DesktopActions.ImportNote and ExportNote, against real files next to the data folder.
public sealed class NoteTransferActionsTests : IDisposable
{
    private const string Hint = " The source is unchanged; delete it if you don't need the plain copy: ";

    private static readonly byte[] Bom = [0xEF, 0xBB, 0xBF];

    // 597: the bound for an import that must not block on a FIFO image.
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private readonly DesktopFixture data = new();

    public NoteTransferActionsTests()
    {
        data.Keys = FakeKeyStore.Ready();
    }

    public void Dispose() => data.Dispose();

    // AC-1: a new title is stored with the file's exact bytes; the source keeps its bytes and its time.
    [Fact]
    public async Task ImportNote_NewTitle_StoresExactBytes_SourceUnchanged()
    {
        byte[] bytes = [.. Bom, .. Encoding.UTF8.GetBytes("# Plan\r\n\r\nText\r\n"), 0xFF];
        string source = Source("Plan.md", bytes);
        DateTime stamp = new(2026, 10, 1, 8, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(source, stamp);
        await data.RefreshAsync();
        int builds = data.State!.Builds;

        ActionResult result = await data.Actions!.ImportNote(source, null);

        Assert.Equal(ActionKind.Done, result.Kind);
        Assert.Equal("Imported Plan." + Hint + source, result.Text);
        Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(data.Root, "Plan.md")));
        Assert.Equal(bytes, File.ReadAllBytes(source));
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(source));
        Assert.Equal(builds + 1, data.State.Builds);
        Assert.Contains(data.State.Snapshot!.Notes, n => n.Name == "Plan");
    }

    // 602 AC-8: every todo line outside fences is saved as a global todo, a topic line as LATER/DONE; the BOM, CRLF,
    // other lines and the source file stay, and the imported todo shows in the snapshot.
    [Fact]
    public async Task ImportNote_TodoLines_SavedAsGlobal_SourceUnchanged()
    {
        byte[] bytes = [.. Bom, .. Encoding.UTF8.GetBytes(
            "# Tasks\r\n- TODO a\r\n* [ ] b\r\n- DOING c\r\n- NOW d\r\n- [x] e\r\n- DONE f\r\n- [>] g\r\n"
            + "- TODO next: @[Ann] h\r\n```\r\n- TODO fenced\r\n```\r\n")];
        byte[] expected = [.. Bom, .. Encoding.UTF8.GetBytes(
            "# Tasks\r\n- GLATER a\r\n* GLATER b\r\n- GNOW c\r\n- GNOW d\r\n- GDONE e\r\n- GDONE f\r\n- GLATER g\r\n"
            + "- LATER next: @[Ann] h\r\n```\r\n- TODO fenced\r\n```\r\n")];
        string source = Source("Tasks.md", bytes);
        await data.RefreshAsync();

        ActionResult result = await data.Actions!.ImportNote(source, null);

        Assert.Equal(ActionKind.Done, result.Kind);
        Assert.Equal(expected, File.ReadAllBytes(Path.Combine(data.Root, "Tasks.md")));
        Assert.Equal(bytes, File.ReadAllBytes(source));
        Assert.Equal(["a", "b", "c", "d", "g"], data.State!.Snapshot!.NoteTodos.Select(t => t.Text));
    }

    // AC-2: an existing plain note (ignoring case) is replaced only with a confirmation.
    [Fact]
    public async Task ImportNote_ExistingNote_NotConfirmedThenReplaced()
    {
        data.WriteNote("Plan", "old\n");
        string source = Source("PLAN.md", Encoding.UTF8.GetBytes("new\n"));
        await data.RefreshAsync();
        SortedDictionary<string, string> before = Files();

        ActionResult refused = await data.Actions!.ImportNote(source, null);

        Assert.Equal(ActionKind.Refused, refused.Kind);
        Assert.Equal(ActionReason.NotConfirmed, refused.Reason);
        Assert.Equal("Plan", refused.Text);
        Assert.Equal(before, Files());

        ActionResult replaced = await data.Actions.ImportNote(source, new Confirmation());

        Assert.Equal(ActionKind.Done, replaced.Kind);
        Assert.Equal("Replaced Plan." + Hint + source, replaced.Text);
        Assert.Equal("new\n", File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
        Assert.Equal(["Plan.md"], Files().Keys);
        Assert.Equal("new\n", File.ReadAllText(source));
    }

    // AC-3: a source inside the data folder.
    [Fact]
    public async Task ImportNote_InsideTheFolder_Refused()
    {
        data.WriteNote("Plan", "text\n");
        data.WriteFile(Path.Combine("sub", "Other.md"), "other\n");

        await ImportRefused(Path.Combine(data.Root, "sub", "Other.md"), "That file is already in the Context folder. Nothing changed.");
        // 298: another case is the same folder only on a file system that ignores case; fake that one.
        data.Notes!.IgnoresCase = _ => true;
        await ImportRefused(Path.Combine(data.Root.ToUpperInvariant(), "Plan.md"), "That file is already in the Context folder. Nothing changed.");
    }

    // AC-3: a source that reaches the data folder through a symbolic link.
    [Fact]
    public async Task ImportNote_InsideThroughASymlink_Refused()
    {
        data.WriteNote("Plan", "text\n");
        string link = data.Outside("link");
        if (!TryLink(link, data.Root))
        {
            return; // Symlinks can't be made here (Windows without the privilege).
        }

        await ImportRefused(Path.Combine(link, "Plan.md"), "That file is already in the Context folder. Nothing changed.");
    }

    // AC-3: a file name that is no valid title.
    [Fact]
    public async Task ImportNote_InvalidTitle_Refused()
    {
        data.WriteNote("Plan", "text\n");
        string source = Source(".hidden.md", Encoding.UTF8.GetBytes("x\n"));

        await ImportRefused(source, NoteStore.ValidateTitle(".hidden") + " Rename the file and import it again.");
    }

    // AC-3: a missing file and a directory are both "No such file".
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ImportNote_MissingOrDirectory_Refused(bool directory)
    {
        data.WriteNote("Plan", "text\n");
        string source = data.Outside("Gone.md");
        if (directory)
        {
            Directory.CreateDirectory(source);
        }

        await ImportRefused(source, "No such file: " + source);
    }

    // AC-3: a file over 5 MB.
    [Fact]
    public async Task ImportNote_Over5Mb_Refused()
    {
        data.WriteNote("Plan", "text\n");
        string source = Source("Big.md", new byte[NoteStore.MaxImportBytes + 1]);

        await ImportRefused(source, "Can't import a file over 5 MB: " + source);
    }

    // Round 2 (feedback 1): a file just under 5 MB whose todos grow past 5 MB as global todos is refused, nothing written.
    [Fact]
    public async Task ImportNote_GrowsOver5Mb_Refused()
    {
        data.WriteNote("Plan", "text\n");
        byte[] line = Encoding.UTF8.GetBytes("- TODO x\n");
        byte[] bytes = new byte[(NoteStore.MaxImportBytes / line.Length - 1) * line.Length];
        for (int at = 0; at < bytes.Length; at += line.Length)
        {
            line.CopyTo(bytes, at);
        }

        string source = Source("Many.md", bytes);

        ActionResult result = await ImportRefused(source, DesktopActions.ImportGrowsTooLargeText(source));

        Assert.Equal(ActionReason.Invalid, result.Reason);
        Assert.Equal(
            "Can't import a file over 5 MB with its todos as global todos: " + source,
            DesktopActions.ImportGrowsTooLargeText(source));
    }

    // AC-3: a file that exists but can't be read.
    [Fact]
    public async Task ImportNote_Unreadable_Failed()
    {
        if (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess)
        {
            return; // Unix permissions only, and root reads everything.
        }

        data.WriteNote("Plan", "text\n");
        string source = Source("Locked.md", Encoding.UTF8.GetBytes("x\n"));
        File.SetUnixFileMode(source, UnixFileMode.None);

        await ImportRefused(source, $"Can't read {source}.", ActionKind.Failed);
    }

    // AC-3: a title that names a sensitive note (ignoring case), with or without a confirmation.
    [Fact]
    public async Task ImportNote_SensitiveName_Refused()
    {
        data.WriteSensitive("Secret", "sealed\n");
        string source = Source("SECRET.md", Encoding.UTF8.GetBytes("plain\n"));

        await ImportRefused(source, "Secret is sensitive. Nothing was imported.");
        await ImportRefused(source, "Secret is sensitive. Nothing was imported.", confirmed: new Confirmation());
        Assert.Equal(0, data.Keys.Agrees);
    }

    // 385 AC-2: an empty file is refused, so the note it names keeps its bytes.
    [Fact]
    public async Task ImportNote_EmptyFile_RefusedKeepsTheNote()
    {
        data.WriteNote("Plan", "keep\n");
        string source = Source("Plan.md", []);

        ActionResult result = await ImportRefused(source, "Can't import an empty or special file: " + source);
        Assert.Equal(ActionReason.Invalid, result.Reason);
        result = await ImportRefused(source, "Can't import an empty or special file: " + source, confirmed: new Confirmation());
        Assert.Equal(ActionReason.Invalid, result.Reason);
        Assert.Equal("keep\n", File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
    }

    // 385 AC-2: a FIFO reports length 0, so it is never opened (no hang) and is refused.
    [Fact]
    public async Task ImportNote_Fifo_RefusedWithoutBlocking()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        data.WriteNote("Plan", "keep\n");
        string fifo = data.Outside("Plan.md");
        using (System.Diagnostics.Process mkfifo = System.Diagnostics.Process.Start("mkfifo", fifo))
        {
            mkfifo.WaitForExit();
        }

        ActionResult result = await ImportRefused(fifo, "Can't import an empty or special file: " + fifo, confirmed: new Confirmation());

        Assert.Equal(ActionReason.Invalid, result.Reason);
        Assert.Equal("keep\n", File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
    }

    // 385 AC-3: a source that doesn't end in .md is refused by the action itself, not only by the dialog filter.
    [Theory]
    [InlineData("notes.txt")]
    [InlineData("notes")]
    [InlineData("notes.md.txt")]
    public async Task ImportNote_NotMarkdown_Refused(string name)
    {
        data.WriteNote("Plan", "text\n");
        string source = Source(name, Encoding.UTF8.GetBytes("# Notes\n"));

        ActionResult result = await ImportRefused(source, "Can't import a file that isn't .md: " + source);

        Assert.Equal(ActionReason.Invalid, result.Reason);
    }

    // 385 AC-3: the .md ending is matched ignoring case.
    [Fact]
    public async Task ImportNote_UpperCaseMd_Imported()
    {
        string source = Source("a.MD", Encoding.UTF8.GetBytes("# a\n"));
        await data.RefreshAsync();

        ActionResult result = await data.Actions!.ImportNote(source, null);

        Assert.Equal(ActionKind.Done, result.Kind);
        Assert.Equal("# a\n", File.ReadAllText(Path.Combine(data.Root, "a.md")));
    }

    // 385 AC-5: a note that appears between the check and the save is not replaced without a confirmation.
    [Fact]
    public async Task ImportNote_NoteAppearsBeforeSave_NotConfirmedKeepsIt()
    {
        string source = Source("Plan.md", Encoding.UTF8.GetBytes("mine\n"));
        await data.RefreshAsync();
        string plan = Path.Combine(data.Root, "Plan.md");
        data.Notes!.BeforeSaveMove = () => File.WriteAllText(plan, "theirs\n");

        ActionResult result = await data.Actions!.ImportNote(source, null);

        Assert.Equal(ActionKind.Refused, result.Kind);
        Assert.Equal(ActionReason.NotConfirmed, result.Reason);
        Assert.Equal("Plan", result.Text);
        Assert.Equal("theirs\n", File.ReadAllText(plan));
        Assert.Empty(Directory.GetFiles(data.Root, "*.tmp"));

        data.Notes.BeforeSaveMove = null;
        ActionResult replaced = await data.Actions.ImportNote(source, new Confirmation());

        Assert.Equal(ActionKind.Done, replaced.Kind);
        Assert.Equal("mine\n", File.ReadAllText(plan));
    }

    // 385 AC-5: a sensitive note that appears between the check and the save wins: nothing plain is written.
    [Fact]
    public async Task ImportNote_SensitiveNoteAppearsBeforeSave_RefusedExists()
    {
        string source = Source("Plan.md", Encoding.UTF8.GetBytes("mine\n"));
        await data.RefreshAsync();
        data.Notes!.BeforeSaveMove = () => data.WriteSensitive("Plan", "sealed\n");

        ActionResult result = await data.Actions!.ImportNote(source, null);

        Assert.Equal(ActionKind.Refused, result.Kind);
        Assert.Equal(ActionReason.Exists, result.Reason);
        Assert.Equal("Plan is sensitive. Nothing was imported.", result.Text);
        Assert.False(File.Exists(Path.Combine(data.Root, "Plan.md")));
        Assert.Empty(Directory.GetFiles(data.Root, "*.tmp"));
    }

    // AC-3: a path that is not fully qualified is never resolved against the current directory.
    [Theory]
    [InlineData("Plan.md")]
    [InlineData("../Plan.md")]
    [InlineData("")]
    public async Task ImportNote_NotFullyQualified_Refused(string path)
    {
        data.WriteNote("Plan", "text\n");

        await ImportRefused(path, $"Can't read {path}.");
    }

    // AC-11: the result holds the path as it is; DesktopText.OneLine then shows a control character replaced.
    [Fact]
    public async Task ImportNote_ControlCharacterInThePath_ShownOnOneLine()
    {
        if (OperatingSystem.IsWindows())
        {
            return; // Windows paths can't hold control characters.
        }

        string folder = data.Outside("odd\u0007\nfolder");
        Directory.CreateDirectory(folder);
        string source = Path.Combine(folder, "Plan.md");
        File.WriteAllText(source, "text\n");
        await data.RefreshAsync();

        ActionResult result = await data.Actions!.ImportNote(source, null);

        Assert.Equal(ActionKind.Done, result.Kind);
        string shown = DesktopText.OneLine(result.Text);
        Assert.DoesNotContain('\n', shown);
        Assert.DoesNotContain('\u0007', shown);
        Assert.EndsWith("odd� folder" + Path.DirectorySeparatorChar + "Plan.md", shown, StringComparison.Ordinal);
    }

    // AC-4: the saved text goes to a new file as UTF-8 without a BOM; the data folder is untouched, no refresh.
    [Fact]
    public async Task ExportNote_PlainNote_WritesTextWithoutBom()
    {
        Directory.CreateDirectory(data.Root);
        File.WriteAllBytes(Path.Combine(data.Root, "Plan.md"), [.. Bom, .. Encoding.UTF8.GetBytes("# Plan\r\n\r\nÄ text\r\n")]);
        string target = data.Outside("Copy.md");
        await data.RefreshAsync();
        SortedDictionary<string, string> before = Files();
        int builds = data.State!.Builds;

        ActionResult result = await data.Actions!.ExportNote("Plan", target);

        Assert.Equal(ActionKind.Done, result.Kind);
        Assert.Equal($"Exported Plan to {target}", result.Text);
        Assert.Equal(Encoding.UTF8.GetBytes("# Plan\r\n\r\nÄ text\r\n"), File.ReadAllBytes(target));
        Assert.Equal(before, Files());
        Assert.Equal(builds, data.State.Builds);
    }

    // AC-5: a target inside the data folder, also in another case.
    [Fact]
    public async Task ExportNote_InsideTheFolder_Refused()
    {
        data.WriteNote("Plan", "text\n");

        await ExportRefused("Plan", Path.Combine(data.Root, "Copy.md"), "Export to a path outside the Context folder. Nothing was written.");
        // 298: another case is the same folder only on a file system that ignores case; fake that one.
        data.Notes!.IgnoresCase = _ => true;
        await ExportRefused(
            "Plan", Path.Combine(data.Root.ToUpperInvariant(), "sub", "Copy.md"), "Export to a path outside the Context folder. Nothing was written.");
    }

    // 972 AC-8: with IgnoresNormalization true, an export or plain copy (share, the same CopyTarget) into the data
    // folder spelled in the other Unicode form is refused; with it false the target is not refused as inside.
    [Theory]
    [InlineData("Caf\u00e9", "Cafe\u0301", true)]
    [InlineData("Cafe\u0301", "Caf\u00e9", true)]
    [InlineData("Caf\u00e9", "Cafe\u0301", false)]
    [InlineData("Cafe\u0301", "Caf\u00e9", false)]
    public async Task ExportAndShare_OtherUnicodeForm_FollowIgnoresNormalization(
        string rootName, string otherName, bool ignoresNormalization)
    {
        using DesktopFixture accented = new DesktopFixture(rootName) { Keys = FakeKeyStore.Ready() };
        accented.WriteNote("Plan", "text\n");
        await accented.RefreshAsync();
        accented.Notes!.IgnoresNormalization = () => ignoresNormalization;
        accented.Notes.IgnoresCase = _ => false;
        string exportTarget = Path.Combine(accented.Outside(otherName), "Copy.md");
        string shareTarget = Path.Combine(accented.Outside(otherName), "Copy.html");

        ActionResult exported = await accented.Actions!.ExportNote("Plan", exportTarget);
        ActionResult shared = await accented.Actions.ShareNote("Plan", shareTarget, leaveOutPrivate: true);

        if (ignoresNormalization)
        {
            Assert.Equal(ActionKind.Refused, exported.Kind);
            Assert.Equal(DesktopActions.ExportInsideText, exported.Text);
            Assert.Equal(ActionKind.Refused, shared.Kind);
            Assert.Equal(DesktopActions.ExportInsideText, shared.Text);
            Assert.False(File.Exists(Path.Combine(accented.Root, "Copy.md")));
            Assert.False(File.Exists(Path.Combine(accented.Root, "Copy.html")));
        }
        else
        {
            Assert.NotEqual(DesktopActions.ExportInsideText, exported.Text);
            Assert.NotEqual(DesktopActions.ExportInsideText, shared.Text);
        }
    }

    // AC-5: a target that reaches the data folder through a symbolic link.
    [Fact]
    public async Task ExportNote_InsideThroughASymlink_Refused()
    {
        data.WriteNote("Plan", "text\n");
        string link = data.Outside("link");
        if (!TryLink(link, data.Root))
        {
            return; // Symlinks can't be made here (Windows without the privilege).
        }

        await ExportRefused("Plan", Path.Combine(link, "Copy.md"), "Export to a path outside the Context folder. Nothing was written.");
    }

    // AC-5: an existing file is never overwritten.
    [Fact]
    public async Task ExportNote_TargetIsAFile_RefusedFileUnchanged()
    {
        data.WriteNote("Plan", "text\n");
        string target = Source("Copy.md", Encoding.UTF8.GetBytes("theirs\n"));
        SortedDictionary<string, string> outside = FileSnapshot.Take(data.Outside(string.Empty), "Context/");

        await ExportRefused("Plan", target, "That file already exists; choose a new name: " + target);

        Assert.Equal(outside, FileSnapshot.Take(data.Outside(string.Empty), "Context/"));
    }

    // AC-5: an existing directory gets the same answer, and nothing is put in it.
    [Fact]
    public async Task ExportNote_TargetIsADirectory_RefusedDirectoryUnchanged()
    {
        data.WriteNote("Plan", "text\n");
        string target = data.Outside("Copy.md");
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, "inner.txt"), "inner");
        SortedDictionary<string, string> outside = FileSnapshot.Take(target);

        await ExportRefused("Plan", target, "That file already exists; choose a new name: " + target);

        Assert.True(Directory.Exists(target));
        Assert.Equal(outside, FileSnapshot.Take(target));
    }

    // AC-5: a note that is gone.
    [Fact]
    public async Task ExportNote_UnknownNote_Refused()
    {
        data.WriteNote("Plan", "text\n");
        string target = data.Outside("Copy.md");

        await ExportRefused("Ghost", target, "Ghost no longer exists. Nothing was done.");

        Assert.False(File.Exists(target));
    }

    // AC-5: a sensitive note is refused, locked or open, and the private key is never asked for.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExportNote_Sensitive_RefusedWithoutAgree(bool open)
    {
        data.WriteSensitive("Secret", "sealed text\n");
        string target = data.Outside("Copy.md");
        await data.RefreshAsync();
        if (open)
        {
            Assert.NotNull(await data.State!.ReadSensitive("Secret"));
        }

        int agrees = data.Keys.Agrees;

        ActionResult result = await ExportRefused("secret", target, "Secret is sensitive. Make it plain to export it.");

        Assert.Equal(ActionKind.Refused, result.Kind);
        Assert.Equal(agrees, data.Keys.Agrees);
        Assert.False(File.Exists(target));
    }

    // AC-5: a note over 5 MB can't be read.
    [Fact]
    public async Task ExportNote_NoteOver5Mb_Failed()
    {
        Directory.CreateDirectory(data.Root);
        File.WriteAllBytes(Path.Combine(data.Root, "Big.md"), new byte[NoteStore.MaxEditBytes + 1]);
        string target = data.Outside("Copy.md");

        await ExportRefused("Big", target, "Can't read Big.", ActionKind.Failed);

        Assert.False(File.Exists(target));
    }

    // AC-5: a note that can't be read.
    [Fact]
    public async Task ExportNote_UnreadableNote_Failed()
    {
        if (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess)
        {
            return; // Unix permissions only, and root reads everything.
        }

        data.WriteNote("Plan", "text\n");
        string target = data.Outside("Copy.md");
        await data.RefreshAsync();
        File.SetUnixFileMode(Path.Combine(data.Root, "Plan.md"), UnixFileMode.None);

        ActionResult result = await data.Actions!.ExportNote("Plan", target);

        Assert.Equal(ActionKind.Failed, result.Kind);
        Assert.Equal("Can't read Plan.", result.Text);
        Assert.False(File.Exists(target));
        Assert.Equal(["Plan.md"], Directory.EnumerateFiles(data.Root).Select(f => Path.GetFileName(f)).Where(n => n != TagIndex.FileName).ToArray());
    }

    // AC-5: a target that can't be written (its folder is missing), and one that is not fully qualified.
    [Fact]
    public async Task ExportNote_CannotWrite_Failed()
    {
        data.WriteNote("Plan", "text\n");
        string target = Path.Combine(data.Outside("missing"), "Copy.md");

        await ExportRefused("Plan", target, $"Can't write {target}.", ActionKind.Failed);
        await ExportRefused("Plan", "Copy.md", "Can't write Copy.md.");

        Assert.False(Directory.Exists(data.Outside("missing")));
        Assert.False(File.Exists("Copy.md"));
    }

    // 597 AC-1, AC-8: the three image forms are copied (byte-equal, clash -2) and only their destinations rewritten;
    // the source and its images keep their bytes and times, and no history version is written.
    [Fact]
    public async Task ImportNote_Images_CopiedAndRewritten()
    {
        data.WriteNote("Other", "x\n");
        await data.RefreshAsync();
        Assert.Equal("pic.png", data.Actions!.Attachments.Add("Other", "pic.png", Png(9)).Name);
        Directory.CreateDirectory(data.Outside("img"));
        string pic = Image("img/pic.png", Png(1));
        string my = Image("img/My Pic.jpg", Jpeg(2));
        string other = Image("img/other pic.webp", WebP(3));
        DateTime stamp = new(2026, 10, 1, 8, 0, 0, DateTimeKind.Utc);
        foreach (string file in new[] { pic, my, other })
        {
            File.SetLastWriteTimeUtc(file, stamp);
        }

        byte[] bytes = [.. Bom, .. Encoding.UTF8.GetBytes(
            "# Plan\r\n![a](img/pic.png)\r\n![b](./img/My%20Pic.jpg \"t\")\r\n![c](<img/other pic.webp>)\r\n"), 0xFF];
        string source = Source("Plan.md", bytes);
        File.SetLastWriteTimeUtc(source, stamp);

        ActionResult result = await data.Actions.ImportNote(source, null);

        Assert.Equal(ActionKind.Done, result.Kind);
        Assert.Equal("Imported Plan." + Hint + source + " Copied 3 of 3 images.", result.Text);
        byte[] expected = [.. Bom, .. Encoding.UTF8.GetBytes(
            "# Plan\r\n![a](.attachments/pic-2.png)\r\n![b](.attachments/My-Pic.jpg \"t\")\r\n![c](.attachments/other-pic.webp)\r\n"), 0xFF];
        string plan = Path.Combine(data.Root, "Plan.md");
        Assert.Equal(expected, File.ReadAllBytes(plan));
        string folder = Path.Combine(data.Root, NoteAttachments.FolderName);
        Assert.Equal(Png(1), File.ReadAllBytes(Path.Combine(folder, "pic-2.png")));
        Assert.Equal(Jpeg(2), File.ReadAllBytes(Path.Combine(folder, "My-Pic.jpg")));
        Assert.Equal(WebP(3), File.ReadAllBytes(Path.Combine(folder, "other-pic.webp")));
        Assert.Equal(Png(9), File.ReadAllBytes(Path.Combine(folder, "pic.png")));

        IReadOnlyList<string> sources = NoteAttachments.ImageSources(Encoding.UTF8.GetString(File.ReadAllBytes(plan)));
        Assert.Equal([".attachments/pic-2.png", ".attachments/My-Pic.jpg", ".attachments/other-pic.webp"], sources);
        foreach (string src in sources)
        {
            Assert.NotNull(data.Actions.Attachments.TryResolve("Plan", src));
        }

        Assert.Equal(bytes, File.ReadAllBytes(source));
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(source));
        Assert.Equal(Png(1), File.ReadAllBytes(pic));
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(pic));
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(my));
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(other));
        Assert.False(Directory.Exists(Path.Combine(data.Root, NoteHistory.FolderName)));
        Assert.Empty(Directory.GetFiles(folder, "*.tmp"));
    }

    // 597 AC-2: a fully qualified path and a ".." path are copied the same way.
    [Fact]
    public async Task ImportNote_AbsoluteAndParentPaths_Copied()
    {
        Directory.CreateDirectory(data.Outside("notes"));
        Directory.CreateDirectory(data.Outside("pics"));
        string gif = Image("pics/b.gif", Gif(2));
        Image("pics/a.png", Png(1));
        string source = Source("notes/Plan.md", Encoding.UTF8.GetBytes($"![a](../pics/a.png)\n![b](<{gif}>)\n"));
        await data.RefreshAsync();

        ActionResult result = await data.Actions!.ImportNote(source, null);

        Assert.Equal("Imported Plan." + Hint + source + " Copied 2 of 2 images.", result.Text);
        Assert.Equal("![a](.attachments/a.png)\n![b](.attachments/b.gif)\n", File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
        Assert.Equal(Gif(2), File.ReadAllBytes(Path.Combine(data.Root, NoteAttachments.FolderName, "b.gif")));
    }

    // 597 AC-3: one file named twice, spelled differently, is stored once and both references point to it.
    [Fact]
    public async Task ImportNote_SameFileTwice_StoredOnce()
    {
        Directory.CreateDirectory(data.Outside("img"));
        Image("img/pic.png", Png(1));
        string source = Source("Plan.md", Encoding.UTF8.GetBytes("![a](img/pic.png) ![b](./img/../img/pic.png)\n"));
        await data.RefreshAsync();

        ActionResult result = await data.Actions!.ImportNote(source, null);

        Assert.Equal("Imported Plan." + Hint + source + " Copied 1 of 1 images.", result.Text);
        Assert.Equal("![a](.attachments/pic.png) ![b](.attachments/pic.png)\n", File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
        Assert.Equal(["pic.png"], Directory.GetFiles(Path.Combine(data.Root, NoteAttachments.FolderName)).Select(f => Path.GetFileName(f)));
    }

    // 597 AC-4, AC-6: URLs, code, other syntaxes are no local images: the note is stored byte-exact with today's line.
    [Fact]
    public async Task ImportNote_NoLocalImages_TodaysLineAndBytes()
    {
        Directory.CreateDirectory(data.Outside("img"));
        Image("img/x.png", Png(1));
        byte[] bytes = Encoding.UTF8.GetBytes(
            "![u](https://example.com/img/x.png) ![d](data:image/png;base64,AA) ![f](file:///img/x.png)\r\n"
            + "`![s](img/x.png)`\r\n```\r\n![c](img/x.png)\r\n```\r\n![r][id] <img src=\"img/x.png\"> ![[img/x.png]]\r\n\r\n[id]: img/x.png\r\n");
        string source = Source("Plan.md", bytes);
        await data.RefreshAsync();

        ActionResult result = await data.Actions!.ImportNote(source, null);

        Assert.Equal("Imported Plan." + Hint + source, result.Text);
        Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(data.Root, "Plan.md")));
        Assert.False(Directory.Exists(Path.Combine(data.Root, NoteAttachments.FolderName)));
    }

    // 597 AC-4: missing, a directory, empty, over 10 MB, SVG, PDF and a renamed file are left as written.
    [Fact]
    public async Task ImportNote_UnusableImages_LeftAsWritten()
    {
        Directory.CreateDirectory(data.Outside("img"));
        Directory.CreateDirectory(data.Outside("img/dir.png"));
        Image("img/empty.png", []);
        byte[] big = new byte[NoteAttachments.MaxBytes + 1];
        Png(1).CopyTo(big, 0);
        Image("img/big.png", big);
        Image("img/v.svg", Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\"/>"));
        Image("img/d.pdf", Encoding.UTF8.GetBytes("%PDF-1.4\n"));
        Image("img/renamed.jpg", Png(2));
        Image("img/text.png", Encoding.UTF8.GetBytes("not an image"));
        byte[] bytes = Encoding.UTF8.GetBytes(
            "![](img/none.png) ![](img/dir.png) ![](img/empty.png) ![](img/big.png) ![](img/v.svg) ![](img/d.pdf) "
            + "![](img/renamed.jpg) ![](img/text.png)\n");
        string source = Source("Plan.md", bytes);
        await data.RefreshAsync();

        ActionResult result = await data.Actions!.ImportNote(source, null);

        Assert.Equal(ActionKind.Done, result.Kind);
        Assert.Equal("Imported Plan." + Hint + source + " Copied 0 of 8 images.", result.Text);
        Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(data.Root, "Plan.md")));
        Assert.False(Directory.Exists(Path.Combine(data.Root, NoteAttachments.FolderName)));
    }

    // Review round 1 (security 1): UNC and //host/share destinations are left as written; nothing is stored.
    [Fact]
    public async Task ImportNote_NetworkPaths_LeftAsWritten()
    {
        byte[] bytes = Encoding.UTF8.GetBytes("![a](\\\\attacker.example\\s\\a.png) ![b](//attacker.example/s/b.png)\n");
        string source = Source("Plan.md", bytes);
        await data.RefreshAsync();

        ActionResult result = await data.Actions!.ImportNote(source, null);

        Assert.Equal("Imported Plan." + Hint + source + " Copied 0 of 2 images.", result.Text);
        Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(data.Root, "Plan.md")));
        Assert.False(Directory.Exists(Path.Combine(data.Root, NoteAttachments.FolderName)));
    }

    // 597 AC-4: a FIFO named as an image reports length 0, so it is never opened and the import does not block.
    [Fact]
    public async Task ImportNote_FifoImage_LeftWithoutBlocking()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string fifo = data.Outside("pipe.png");
        using (System.Diagnostics.Process mkfifo = System.Diagnostics.Process.Start("mkfifo", fifo))
        {
            mkfifo.WaitForExit();
        }

        byte[] bytes = Encoding.UTF8.GetBytes("![p](pipe.png)\n");
        string source = Source("Plan.md", bytes);
        await data.RefreshAsync();

        ActionResult result = await data.Actions!.ImportNote(source, null).WaitAsync(Wait);

        Assert.Equal("Imported Plan." + Hint + source + " Copied 0 of 1 images.", result.Text);
        Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(data.Root, "Plan.md")));
    }

    // 597 AC-5: at most 100 distinct files are copied; the rest stay as written.
    [Fact]
    public async Task ImportNote_OverTheCap_RestLeftAsWritten()
    {
        Directory.CreateDirectory(data.Outside("img"));
        StringBuilder text = new StringBuilder();
        for (int k = 1; k <= NoteAttachments.MaxLinkedNames + 1; k++)
        {
            Image($"img/p{k}.png", Png((byte)k));
            text.Append($"![](img/p{k}.png)\n");
        }

        string source = Source("Plan.md", Encoding.UTF8.GetBytes(text.ToString()));
        await data.RefreshAsync();

        ActionResult result = await data.Actions!.ImportNote(source, null);

        Assert.Equal("Imported Plan." + Hint + source + " Copied 100 of 101 images.", result.Text);
        Assert.Equal(100, Directory.GetFiles(Path.Combine(data.Root, NoteAttachments.FolderName)).Length);
        string stored = File.ReadAllText(Path.Combine(data.Root, "Plan.md"));
        Assert.Contains("![](.attachments/p100.png)\n", stored, StringComparison.Ordinal);
        Assert.EndsWith("![](img/p101.png)\n", stored, StringComparison.Ordinal);
    }

    // 597 AC-6: Replace copies the same way; the replaced note's old attachments stay.
    [Fact]
    public async Task ImportNote_Replace_CopiesAndKeepsOldAttachments()
    {
        data.WriteNote("Plan", "![o](.attachments/old.png)\n");
        await data.RefreshAsync();
        Assert.Equal("old.png", data.Actions!.Attachments.Add("Plan", "old.png", Png(7)).Name);
        Image("new.png", Png(1));
        string source = Source("Plan.md", Encoding.UTF8.GetBytes("![n](new.png)\n"));

        ActionResult result = await data.Actions.ImportNote(source, new Confirmation());

        Assert.Equal("Replaced Plan." + Hint + source + " Copied 1 of 1 images.", result.Text);
        Assert.Equal("![n](.attachments/new.png)\n", File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
        Assert.Equal(Png(7), File.ReadAllBytes(Path.Combine(data.Root, NoteAttachments.FolderName, "old.png")));
    }

    // 597 AC-7: when writing the rewritten note fails, the note keeps the source bytes and the stored images go.
    [Fact]
    public async Task ImportNote_RewriteFails_KeepsSourceBytesRemovesImages()
    {
        Image("a.png", Png(1));
        Image("b.png", Png(2));
        byte[] bytes = Encoding.UTF8.GetBytes("![a](a.png) ![b](b.png)\n");
        string source = Source("Plan.md", bytes);
        await data.RefreshAsync();
        int saves = 0;
        data.Notes!.BeforeSaveMove = () =>
        {
            if (++saves == 2)
            {
                throw new IOException("disk full /secret/path");
            }
        };

        ActionResult result = await data.Actions!.ImportNote(source, null);

        Assert.Equal(ActionKind.Done, result.Kind);
        Assert.Equal("Imported Plan." + Hint + source + " Couldn't copy its images.", result.Text);
        Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(data.Root, "Plan.md")));
        Assert.Empty(Directory.GetFiles(Path.Combine(data.Root, NoteAttachments.FolderName)));
        Assert.Empty(Directory.GetFiles(data.Root, "*.tmp"));
    }

    // 597 AC-7: an .attachments folder that can't be written (Unix): the note keeps the source bytes, nothing is left.
    [Fact]
    public async Task ImportNote_AttachmentsReadOnly_KeepsSourceBytes()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string folder = Path.Combine(data.Root, NoteAttachments.FolderName);
        Directory.CreateDirectory(folder);
        File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            Image("a.png", Png(1));
            byte[] bytes = Encoding.UTF8.GetBytes("![a](a.png)\n");
            string source = Source("Plan.md", bytes);
            await data.RefreshAsync();

            ActionResult result = await data.Actions!.ImportNote(source, null);

            Assert.Equal("Imported Plan." + Hint + source + " Couldn't copy its images.", result.Text);
            Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(data.Root, "Plan.md")));
            Assert.Empty(Directory.GetFileSystemEntries(folder));
        }
        finally
        {
            File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    // 597 AC-8: a sensitive name is refused before any image is read or stored.
    [Fact]
    public async Task ImportNote_SensitiveName_NoImageStored()
    {
        data.WriteSensitive("Secret", "sealed\n");
        Image("a.png", Png(1));
        string source = Source("Secret.md", Encoding.UTF8.GetBytes("![a](a.png)\n"));

        await ImportRefused(source, "Secret is sensitive. Nothing was imported.", confirmed: new Confirmation());

        Assert.False(Directory.Exists(Path.Combine(data.Root, NoteAttachments.FolderName)));
    }

    // 927 AC-6: a .md source that is a symbolic link (to a regular file) is refused; no note is written.
    [Fact]
    public async Task ImportNote_SourceIsAFileLink_RefusedAsSpecial()
    {
        string real = Source("real.md", Encoding.UTF8.GetBytes("# Real\n"));
        string link = data.Outside("Plan.md");
        if (!TryFileLink(link, real))
        {
            return; // Symlinks can't be made here (Windows without the privilege).
        }

        ActionResult result = await ImportRefused(link, "Can't import an empty or special file: " + link, confirmed: new Confirmation());

        Assert.Equal(ActionReason.Invalid, result.Reason);
        Assert.False(File.Exists(Path.Combine(data.Root, "Plan.md")));
    }

    // 927 AC-1, AC-5: an image destination that is a file link is refused by the no-follow read; it is not copied.
    [Fact]
    public async Task ImportNote_ImageIsAFileLink_NotCopied()
    {
        string real = Image("real.png", Png(1));
        if (!TryFileLink(data.Outside("pic.png"), real))
        {
            return;
        }

        byte[] bytes = Encoding.UTF8.GetBytes("![p](pic.png)\n");
        string source = Source("Plan.md", bytes);
        await data.RefreshAsync();

        ActionResult result = await data.Actions!.ImportNote(source, null);

        Assert.Equal("Imported Plan." + Hint + source + " Copied 0 of 1 images.", result.Text);
        Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(data.Root, "Plan.md")));
        Assert.False(Directory.Exists(Path.Combine(data.Root, NoteAttachments.FolderName)));
    }

    // 927 AC-1, AC-5: an image destination that is a dangling file link to a network-mount path is refused as a link,
    // its target never stat'ed; it is not copied and still counts.
    [Fact]
    public async Task ImportNote_ImageIsADanglingFileLinkToANetworkMount_NotCopied()
    {
        if (OperatingSystem.IsWindows() || !TryFileLink(data.Outside("pic.png"), "/net/ctxtest-host/share/pic.png"))
        {
            return;
        }

        byte[] bytes = Encoding.UTF8.GetBytes("![p](pic.png)\n");
        string source = Source("Plan.md", bytes);
        await data.RefreshAsync();

        ActionResult result = await data.Actions!.ImportNote(source, null);

        Assert.Equal("Imported Plan." + Hint + source + " Copied 0 of 1 images.", result.Text);
        Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(data.Root, "Plan.md")));
        Assert.False(Directory.Exists(Path.Combine(data.Root, NoteAttachments.FolderName)));
    }

    // 927 AC-1, AC-8: an image under a folder link to a network-mount path is skipped and never read (the link is
    // dangling: nothing ever touches its target); it still counts.
    [Fact]
    public async Task ImportNote_ImageUnderAFolderLinkToANetworkMount_Skipped()
    {
        if (OperatingSystem.IsWindows() || !TryLink(data.Outside("img"), "/net/ctxtest-host/share"))
        {
            return;
        }

        byte[] bytes = Encoding.UTF8.GetBytes("![p](img/pic.png)\n");
        string source = Source("Plan.md", bytes);
        await data.RefreshAsync();

        ActionResult result = await data.Actions!.ImportNote(source, null);

        Assert.Equal("Imported Plan." + Hint + source + " Copied 0 of 1 images.", result.Text);
        Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(data.Root, "Plan.md")));
        Assert.False(Directory.Exists(Path.Combine(data.Root, NoteAttachments.FolderName)));
    }

    // 927 AC-8: an image under a folder link to a local folder is copied.
    [Fact]
    public async Task ImportNote_ImageUnderAFolderLinkToALocalFolder_Copied()
    {
        Directory.CreateDirectory(data.Outside("real"));
        Image("real/pic.png", Png(1));
        if (!TryLink(data.Outside("img"), data.Outside("real")))
        {
            return;
        }

        string source = Source("Plan.md", Encoding.UTF8.GetBytes("![p](img/pic.png)\n"));
        await data.RefreshAsync();

        ActionResult result = await data.Actions!.ImportNote(source, null);

        Assert.Equal("Imported Plan." + Hint + source + " Copied 1 of 1 images.", result.Text);
        Assert.Equal("![p](.attachments/pic.png)\n", File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
        Assert.Equal(Png(1), File.ReadAllBytes(Path.Combine(data.Root, NoteAttachments.FolderName, "pic.png")));
    }

    // 927 AC-1, AC-9, AC-10: one import reads at most 200 MiB of images, in order. 20 files just under 10 MiB fit, the
    // 10 MiB one after them would go over and is skipped unread with its leaf named, and the 20 KiB one after it, which
    // fills the total exactly, is still copied. The skipped destination stays as written.
    [Fact]
    public async Task ImportNote_OverTheTotal_SkippedNamedLaterFilesKept()
    {
        Directory.CreateDirectory(data.Outside("img"));
        StringBuilder text = new StringBuilder();
        for (int k = 1; k <= 20; k++)
        {
            Padded($"img/p{k}.png", NoteAttachments.MaxBytes - 1024);
            text.Append($"![](img/p{k}.png)\n");
        }

        Padded("img/big.png", NoteAttachments.MaxBytes);
        Padded("img/last.png", 20 * 1024);
        text.Append("![](img/big.png)\n![](img/last.png)\n");
        string source = Source("Plan.md", Encoding.UTF8.GetBytes(text.ToString()));
        await data.RefreshAsync();

        ActionResult result = await data.Actions!.ImportNote(source, null);

        Assert.Equal(
            "Imported Plan." + Hint + source + " Copied 21 of 22 images. Over 200 MB in total, not copied: big.png.",
            result.Text);
        string folder = Path.Combine(data.Root, NoteAttachments.FolderName);
        Assert.Equal(21, Directory.GetFiles(folder).Length);
        Assert.Equal(20 * 1024, new FileInfo(Path.Combine(folder, "last.png")).Length);
        Assert.False(File.Exists(Path.Combine(folder, "big.png")));
        string stored = File.ReadAllText(Path.Combine(data.Root, "Plan.md"));
        Assert.Contains("![](img/big.png)\n![](.attachments/last.png)\n", stored, StringComparison.Ordinal);
    }

    // 927 AC-10: the over-total part names every skipped leaf in order.
    [Fact]
    public void ImportImagesOverTotalText_NamesTheLeavesInOrder()
    {
        Assert.Equal(string.Empty, DesktopActions.ImportImagesOverTotalText([]));
        Assert.Equal(" Over 200 MB in total, not copied: b.png, a.png.", DesktopActions.ImportImagesOverTotalText(["b.png", "a.png"]));
        Assert.Equal(
            "Imported P. The source is unchanged; delete it if you don't need the plain copy: /x/P.md Copied 1 of 3 images."
            + " Over 200 MB in total, not copied: b.png.",
            DesktopActions.ImportedText("P", "/x/P.md", false, 1, 3, false, ["b.png"]));
    }

    // A PNG header padded with zeros to the given length (sparse where the file system allows it).
    private void Padded(string name, long length)
    {
        string path = Image(name, Png(0));
        using FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Write);
        stream.SetLength(length);
    }

    private static bool TryFileLink(string link, string target)
    {
        try
        {
            File.CreateSymbolicLink(link, target);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private string Image(string name, byte[] bytes) => Source(name, bytes);

    private static byte[] Png(byte tail) => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, tail];

    private static byte[] Jpeg(byte tail) => [0xFF, 0xD8, 0xFF, 0xE0, tail];

    private static byte[] Gif(byte tail) => [.. "GIF89a"u8.ToArray(), tail];

    private static byte[] WebP(byte tail) => [.. "RIFF"u8.ToArray(), 4, 0, 0, 0, .. "WEBP"u8.ToArray(), tail];

    // No answer carries an exception's message (AC-3): the texts are the fixed ones asserted above, and every
    // refusal leaves the data folder as it was.
    private async Task<ActionResult> ImportRefused(
        string path, string text, ActionKind kind = ActionKind.Refused, Confirmation? confirmed = null)
    {
        await data.RefreshAsync();
        SortedDictionary<string, string> before = Files();
        int builds = data.State!.Builds;

        ActionResult result = await data.Actions!.ImportNote(path, confirmed);

        Assert.Equal(text, result.Text);
        Assert.Equal(kind, result.Kind);
        Assert.NotEqual(ActionReason.NotConfirmed, result.Reason);
        Assert.Equal(before, Files());
        Assert.Equal(builds, data.State.Builds);
        return result;
    }

    private async Task<ActionResult> ExportRefused(string name, string path, string text, ActionKind kind = ActionKind.Refused)
    {
        await data.RefreshAsync();
        SortedDictionary<string, string> before = Files();

        ActionResult result = await data.Actions!.ExportNote(name, path);

        Assert.Equal(text, result.Text);
        Assert.Equal(kind, result.Kind);
        Assert.Equal(before, Files());
        return result;
    }

    private string Source(string name, byte[] bytes)
    {
        string path = data.Outside(name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static bool TryLink(string link, string target)
    {
        try
        {
            Directory.CreateSymbolicLink(link, target);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private SortedDictionary<string, string> Files() => FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName);
}
