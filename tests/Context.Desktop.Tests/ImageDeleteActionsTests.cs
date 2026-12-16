using System.Text;

namespace Context.Tests;

/// <summary>
/// Job 691: DesktopActions.DeleteImage (NoteAttachments.DeleteUnused) on real files: the stored image goes only when
/// nothing in the note's level uses it any more; anything it can't check keeps the file.
/// </summary>
public sealed class ImageDeleteActionsTests : IDisposable
{
    private const string Src = ".attachments/shot.png";
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];
    private static readonly byte[] Pdf = Encoding.ASCII.GetBytes("%PDF-1.7\n%...");

    private readonly DesktopFixture data = new();

    public void Dispose() => data.Dispose();

    // AC-6/AC-8: the sole user's link is gone from the saved note: the file goes, then the empty .attachments folder.
    [Fact]
    public async Task SoleUserGone_Deleted_EmptyFolderRemoved()
    {
        await StoreUnlinked("Plan", "shot.png", Png);

        ActionResult result = await data.Actions!.DeleteImage("Plan", Src, new Confirmation());

        Assert.Equal((ActionKind.Done, "Deleted shot.png."), (result.Kind, result.Text));
        Assert.False(File.Exists(Path.Combine(data.Root, ".attachments", "shot.png")));
        Assert.False(Directory.Exists(Path.Combine(data.Root, ".attachments")));
        Assert.Equal("# Plan\n", File.ReadAllText(NotePath("Plan")));
    }

    // AC-8: another attachment keeps the folder; only the deleted image's file goes.
    [Fact]
    public async Task OtherFile_FolderStays()
    {
        data.WriteNote("Other", "# Other\n");
        await data.RefreshAsync();
        ActionResult other = await data.Actions!.AttachFiles("Other", 1, [new DroppedFile("plan.pdf", Pdf.Length, Pdf)]);
        data.WriteNote("Other", $"# Other\n\n[plan.pdf]({other.Attached![0].Src})\n");
        await StoreUnlinked("Plan", "shot.png", Png);

        ActionResult result = await data.Actions.DeleteImage("Plan", Src, new Confirmation());

        Assert.Equal((ActionKind.Done, "Deleted shot.png."), (result.Kind, result.Text));
        Assert.Equal(["plan.pdf"], Directory.GetFiles(Path.Combine(data.Root, ".attachments")).Select(Path.GetFileName));
    }

    // AC-6: a child note's image goes even with a sensitive note at the top level (only a top-level note's level
    // has one).
    [Fact]
    public async Task ChildNote_TopLevelSensitive_Deleted()
    {
        data.Keys = FakeKeyStore.Ready();
        data.WriteSensitive("Secret", "# Secret\n");
        data.WriteNote("Plan", "# Plan\n");
        data.WriteFile(Path.Combine("Plan", "Step.md"), "# Step\n");
        await StoreUnlinked("Plan/Step", "shot.png", Png);

        ActionResult result = await data.Actions!.DeleteImage("Plan/Step", Src, new Confirmation());

        Assert.Equal((ActionKind.Done, "Deleted shot.png."), (result.Kind, result.Text));
        Assert.False(Directory.Exists(Path.Combine(data.Root, "Plan", ".attachments")));
        Assert.Equal(0, data.Keys.Agrees);
    }

    // AC-6: a sibling's text (any case), the note's own kept version, a sibling's kept version or a top-level
    // sensitive note keep the file byte for byte, with no key-store call.
    [Theory]
    [InlineData("sibling text")]
    [InlineData("own kept version")]
    [InlineData("sibling kept version")]
    [InlineData("top-level sensitive")]
    public async Task InUse_FileStays(string user)
    {
        data.Keys = FakeKeyStore.Ready();
        data.WriteNote("Other", "# Other\n");
        await StoreUnlinked("Plan", "shot.png", Png);
        NoteHistory history = new(new NoteStore(data.Root), () => data.UtcNow);
        switch (user)
        {
            case "sibling text":
                data.WriteNote("Other", "# Other\n\n![x](.attachments/SHOT.PNG)\n");
                break;
            case "own kept version":
                Assert.NotNull(history.Keep(NotePath("Plan"), Encoding.UTF8.GetBytes("# Plan\n\n![shot](.attachments/shot.png)\n")));
                break;
            case "sibling kept version":
                Assert.NotNull(history.Keep(NotePath("Other"), Encoding.UTF8.GetBytes("old ![s](.attachments/shot.png)\n")));
                break;
            default:
                data.WriteSensitive("Secret", "# Secret\n");
                break;
        }

        await data.RefreshAsync();
        SortedDictionary<string, string> before = Files();

        ActionResult result = await data.Actions!.DeleteImage("Plan", Src, new Confirmation());

        Assert.Equal((ActionKind.Done, DesktopActions.ImageFileInUseText), (result.Kind, result.Text));
        Assert.Equal(before, Files());
        Assert.Equal(Png, File.ReadAllBytes(Path.Combine(data.Root, ".attachments", "shot.png")));
        Assert.Equal(0, data.Keys.Agrees);
    }

    // AC-7: a source TryResolve refuses (outside the folder, not a stored name, a sub folder, missing, not an image)
    // deletes nothing.
    [Theory]
    [InlineData("../shot.png")]
    [InlineData(".attachments/../shot.png")]
    [InlineData(".attachments/sub/shot.png")]
    [InlineData("pics/shot.png")]
    [InlineData(".attachments/missing.png")]
    [InlineData(".attachments/plan.pdf")]
    [InlineData(".attachments/")]
    public async Task RefusedSource_NothingDeleted(string src)
    {
        await StoreUnlinked("Plan", "shot.png", Png);
        Directory.CreateDirectory(Path.Combine(data.Root, ".attachments", "sub"));
        File.WriteAllBytes(Path.Combine(data.Root, ".attachments", "sub", "shot.png"), Png);
        File.WriteAllBytes(Path.Combine(data.Root, ".attachments", "plan.pdf"), Pdf);
        File.WriteAllBytes(Path.Combine(data.Root, "shot.png"), Png);
        Directory.CreateDirectory(Path.Combine(data.Root, "pics"));
        File.WriteAllBytes(Path.Combine(data.Root, "pics", "shot.png"), Png);
        SortedDictionary<string, string> before = Files();

        ActionResult result = await data.Actions!.DeleteImage("Plan", src, new Confirmation());

        Assert.Equal((ActionKind.Done, DesktopActions.ImageFileKeptText), (result.Kind, result.Text));
        Assert.Equal(before, Files());
    }

    // AC-7: a sensitive note's image is never deleted, with no key-store call.
    [Fact]
    public async Task SensitiveNote_NothingDeleted_NoKeyStore()
    {
        data.Keys = FakeKeyStore.Ready();
        data.WriteSensitive("Secret", "# Secret\n");
        Directory.CreateDirectory(Path.Combine(data.Root, ".attachments"));
        File.WriteAllBytes(Path.Combine(data.Root, ".attachments", "shot.png"), Png);
        await data.RefreshAsync();
        SortedDictionary<string, string> before = Files();

        ActionResult result = await data.Actions!.DeleteImage(NoteReference.Stored("Secret", true), Src, new Confirmation());

        Assert.Equal((ActionKind.Done, DesktopActions.ImageFileKeptText), (result.Kind, result.Text));
        Assert.Equal(before, Files());
        Assert.Equal(0, data.Keys.Agrees);
    }

    // AC-7: a sibling too large to read keeps the file.
    [Fact]
    public async Task OversizedSibling_NothingDeleted()
    {
        await StoreUnlinked("Plan", "shot.png", Png);
        File.WriteAllBytes(NotePath("Big"), new byte[NoteStore.MaxEditBytes + 1]);
        await data.RefreshAsync();

        ActionResult result = await data.Actions!.DeleteImage("Plan", Src, new Confirmation());

        Assert.Equal((ActionKind.Done, DesktopActions.ImageFileKeptText), (result.Kind, result.Text));
        Assert.Equal(Png, File.ReadAllBytes(Path.Combine(data.Root, ".attachments", "shot.png")));
    }

    // AC-7: an unreadable sibling, or a folder the file can't be deleted from, keeps the file (Unix modes only).
    [Theory]
    [InlineData("unreadable sibling")]
    [InlineData("read-only folder")]
    public async Task IoFailure_NothingDeleted(string failure)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        await StoreUnlinked("Plan", "shot.png", Png);
        data.WriteNote("Other", "# Other\n");
        await data.RefreshAsync();
        string locked = failure == "unreadable sibling" ? NotePath("Other") : Path.Combine(data.Root, ".attachments");
        UnixFileMode mode = File.GetUnixFileMode(locked);
        File.SetUnixFileMode(locked, failure == "unreadable sibling"
            ? UnixFileMode.None
            : UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            if (Readable(locked, failure))
            {
                // Running with rights that ignore file modes; there is nothing to check.
                return;
            }

            ActionResult result = await data.Actions!.DeleteImage("Plan", Src, new Confirmation());

            Assert.Equal((ActionKind.Done, DesktopActions.ImageFileKeptText), (result.Kind, result.Text));
        }
        finally
        {
            File.SetUnixFileMode(locked, mode);
        }

        Assert.Equal(Png, File.ReadAllBytes(Path.Combine(data.Root, ".attachments", "shot.png")));
    }

    // AC-7: a stored file or an .attachments folder that is a link is never deleted through, nor is its target.
    [Theory]
    [InlineData("file")]
    [InlineData("folder")]
    public async Task Symlink_NothingDeleted(string link)
    {
        data.WriteNote("Plan", "# Plan\n");
        string outside = Path.Combine(data.Root, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllBytes(Path.Combine(outside, "shot.png"), Png);
        string folder = Path.Combine(data.Root, ".attachments");
        try
        {
            if (link == "file")
            {
                Directory.CreateDirectory(folder);
                File.CreateSymbolicLink(Path.Combine(folder, "shot.png"), Path.Combine(outside, "shot.png"));
            }
            else
            {
                Directory.CreateSymbolicLink(folder, outside);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            // This OS refuses symlinks here; there is nothing to check.
            return;
        }

        await data.RefreshAsync();

        ActionResult result = await data.Actions!.DeleteImage("Plan", Src, new Confirmation());

        Assert.Equal((ActionKind.Done, DesktopActions.ImageFileKeptText), (result.Kind, result.Text));
        Assert.Equal(Png, File.ReadAllBytes(Path.Combine(outside, "shot.png")));
        Assert.NotNull(new FileInfo(Path.Combine(link == "file" ? folder : data.Root, link == "file" ? "shot.png" : ".attachments")).LinkTarget);
    }

    // AC-5: without a confirmation nothing is touched.
    [Fact]
    public async Task NotConfirmed_Refused_NothingTouched()
    {
        await StoreUnlinked("Plan", "shot.png", Png);
        SortedDictionary<string, string> before = Files();

        ActionResult result = await data.Actions!.DeleteImage("Plan", Src, null);

        Assert.Equal((ActionKind.Refused, ActionReason.NotConfirmed), (result.Kind, result.Reason));
        Assert.Equal(before, Files());
    }

    // AC-6/AC-8: through a journal-bound reference the file goes by the bound edit, then the empty folder; a sibling
    // that links it keeps it.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task JournalBound_EditPath(bool siblingUses)
    {
        await StoreUnlinked("Plan", "shot.png", Png);
        data.WriteNote("Other", siblingUses ? "# Other\n\n![s](.attachments/shot.png)\n" : "# Other\n");
        await data.RefreshAsync();
        NoteInfo note = Assert.Single(new NoteStore(data.Root).List(), n => n.Name == "Plan");
        using JournalDirectory directory = Assert.IsType<JournalDirectory>(JournalDirectory.Bind(data.Root));
        NoteReference bound = NoteReference.Bound(note, directory);
        Assert.NotNull(bound.BeginEdit());

        ActionResult result = await data.Actions!.DeleteImage(bound, Src, new Confirmation());

        Assert.Equal(ActionKind.Done, result.Kind);
        Assert.Equal(siblingUses ? DesktopActions.ImageFileInUseText : "Deleted shot.png.", result.Text);
        Assert.Equal(siblingUses, File.Exists(Path.Combine(data.Root, ".attachments", "shot.png")));
        Assert.Equal(siblingUses, Directory.Exists(Path.Combine(data.Root, ".attachments")));
    }

    // Stores file as an attachment of title, then saves the note without its link (as the editor does after removeImage).
    private async Task StoreUnlinked(string title, string file, byte[] bytes)
    {
        string leaf = title[(title.LastIndexOf('/') + 1)..];
        if (!File.Exists(NotePath(title)))
        {
            data.WriteNote(title, $"# {leaf}\n");
        }

        await data.RefreshAsync();
        ActionResult added = await data.Actions!.AttachFiles(title, 1, [new DroppedFile(file, bytes.Length, bytes)]);
        Assert.Equal(ActionKind.Done, Assert.Single(added.Attached!).Kind);
        File.WriteAllText(NotePath(title), $"# {leaf}\n");
        await data.RefreshAsync();
    }

    private static bool Readable(string path, string failure)
    {
        try
        {
            if (failure == "unreadable sibling")
            {
                _ = File.ReadAllBytes(path);
            }
            else
            {
                string probe = Path.Combine(path, "probe");
                File.WriteAllBytes(probe, []);
                File.Delete(probe);
            }

            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private string NotePath(string name) => Path.Combine(data.Root, name.Replace('/', Path.DirectorySeparatorChar) + ".md");

    private SortedDictionary<string, string> Files() => FileSnapshot.Take(data.Root, "context.db");
}
