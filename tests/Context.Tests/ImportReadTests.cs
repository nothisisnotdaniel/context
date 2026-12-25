namespace Context.Tests;

// 927: the import reads' folder-link walk (NoteStore.ResolveImportImagePath) and the total budget (ImportBudget).
public sealed class ImportReadTests : IDisposable
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];

    private readonly string parent;

    public ImportReadTests()
    {
        parent = Path.Combine(Path.GetTempPath(), "context-import-read-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(parent);
    }

    public void Dispose()
    {
        if (Directory.Exists(parent))
        {
            Directory.Delete(parent, recursive: true);
        }
    }

    // AC-1, AC-7: a dangling folder link to a network-mount path is refused by its target alone; nothing touches it.
    [Fact]
    public void Resolve_FolderLinkToANetworkMount_IsNull()
    {
        string img = Path.Combine(parent, "img");
        if (OperatingSystem.IsWindows() || !TryLink(img, "/net/ctxtest-host/share"))
        {
            return;
        }

        Assert.Null(NoteStore.ResolveImportImagePath(Path.Combine(img, "pic.png"), parent));
        Assert.Null(NoteStore.ResolveImportImagePath(Path.Combine(img, "sub", "pic.png"), parent));
    }

    // AC-7: a link to a local folder resolves to that folder (its own links resolved too); the last part stays.
    [Fact]
    public void Resolve_FolderLinkToALocalFolder_ResolvesToIt()
    {
        string real = Path.Combine(parent, "real");
        Directory.CreateDirectory(real);
        File.WriteAllBytes(Path.Combine(real, "pic.png"), Png);
        string img = Path.Combine(parent, "img");
        if (!TryLink(img, real))
        {
            return;
        }

        string? expected = NoteStore.ResolveImportImagePath(Path.Combine(real, "pic.png"), parent);
        Assert.NotNull(expected);
        Assert.Equal(expected, NoteStore.ResolveImportImagePath(Path.Combine(img, "pic.png"), parent));
        Assert.Equal(expected, NoteStore.ResolveImportImagePath(expected, parent));
        Assert.Equal(Png, NoteStore.ReadImportImage(expected));
    }

    // AC-7: a relative link target is taken from the link's folder.
    [Fact]
    public void Resolve_RelativeTarget_TakenFromTheLinksFolder()
    {
        Directory.CreateDirectory(Path.Combine(parent, "real"));
        Directory.CreateDirectory(Path.Combine(parent, "a"));
        string link = Path.Combine(parent, "a", "img");
        if (!TryLink(link, Path.Combine("..", "real")))
        {
            return;
        }

        Assert.Equal(
            NoteStore.ResolveImportImagePath(Path.Combine(parent, "real", "pic.png"), parent),
            NoteStore.ResolveImportImagePath(Path.Combine(link, "pic.png"), parent));
    }

    // AC-7: a relative link that climbs to a network mount is refused as well.
    [Fact]
    public void Resolve_RelativeTargetOntoANetworkMount_IsNull()
    {
        string link = Path.Combine(parent, "img");
        string up = string.Concat(Enumerable.Repeat("../", 40));
        if (OperatingSystem.IsWindows() || !TryLink(link, up + "net/ctxtest-host/share"))
        {
            return;
        }

        Assert.Null(NoteStore.ResolveImportImagePath(Path.Combine(link, "pic.png"), parent));
    }

    // AC-7: a two-link loop ends after at most 40 links with null.
    [Fact]
    public void Resolve_LinkLoop_IsNull()
    {
        string a = Path.Combine(parent, "a");
        string b = Path.Combine(parent, "b");
        if (!TryLink(a, b) || !TryLink(b, a))
        {
            return;
        }

        Assert.Null(NoteStore.ResolveImportImagePath(Path.Combine(a, "pic.png"), parent));
    }

    // AC-7: the last part is never resolved, so a file link stays a link for the no-follow read.
    [Fact]
    public void Resolve_FileLinkAsTheLastPart_StaysAndIsRefused()
    {
        string real = Path.Combine(parent, "real.png");
        File.WriteAllBytes(real, Png);
        string link = Path.Combine(parent, "pic.png");
        try
        {
            File.CreateSymbolicLink(link, real);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return;
        }

        string? resolved = NoteStore.ResolveImportImagePath(link, parent);

        Assert.NotNull(resolved);
        Assert.Equal("pic.png", Path.GetFileName(resolved));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Throws<SpecialImportFileException>(() => NoteStore.ReadImportImage(resolved));
        }
    }

    // AC-1, AC-5: a dangling file link to a network-mount path is refused as a link by reading it only.
    [Fact]
    public void ReadImportImage_DanglingFileLinkToANetworkMount_Special()
    {
        string link = Path.Combine(parent, "pic.png");
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        File.CreateSymbolicLink(link, "/net/ctxtest-host/share/pic.png");

        Assert.Throws<SpecialImportFileException>(() => NoteStore.ReadImportImage(link));
        Assert.Throws<SpecialImportFileException>(() => NoteStore.ReadImportImage(link, new ImportBudget(100)));
        Assert.Throws<SpecialImportFileException>(() => NoteStore.ReadImport(link));
    }

    // AC-5: a file link is refused before its target is looked at: a link to a folder (whose stat would say missing)
    // or to a file over the cap (whose stat would say too large) is a special file too.
    [Fact]
    public void ReadImportImage_LinkToAFolderOrALargeFile_SpecialNotTheTargetsAnswer()
    {
        string folder = Path.Combine(parent, "folder");
        Directory.CreateDirectory(folder);
        string large = Path.Combine(parent, "large.png");
        File.WriteAllBytes(large, new byte[NoteAttachments.MaxBytes + 1]);
        string toFolder = Path.Combine(parent, "to-folder.png");
        string toLarge = Path.Combine(parent, "to-large.png");
        try
        {
            File.CreateSymbolicLink(toFolder, folder);
            File.CreateSymbolicLink(toLarge, large);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return;
        }

        Assert.Throws<SpecialImportFileException>(() => NoteStore.ReadImportImage(toFolder));
        Assert.Throws<SpecialImportFileException>(() => NoteStore.ReadImportImage(toLarge));
        Assert.Throws<InvalidDataException>(() => NoteStore.ReadImportImage(large));
    }

    // AC-4: a missing file is still FileNotFoundException after the link check.
    [Fact]
    public void ReadImportImage_Missing_NotFound()
    {
        Assert.Throws<FileNotFoundException>(() => NoteStore.ReadImportImage(Path.Combine(parent, "none.png")));
        Assert.Throws<FileNotFoundException>(() => NoteStore.ReadImportImage(Path.Combine(parent, "no", "none.png")));
    }

    // AC-7: a path that is no full path is refused.
    [Fact]
    public void Resolve_NotFull_IsNull()
    {
        Assert.Null(NoteStore.ResolveImportImagePath("pic.png", parent));
    }

    // AC-9: the budget takes a file only when it fits, and counts it in full.
    [Fact]
    public void Budget_TakesWhatFits()
    {
        ImportBudget budget = new ImportBudget(10);

        Assert.True(budget.TryTake(6));
        Assert.False(budget.TryTake(5));
        Assert.Equal(6, budget.Taken);
        Assert.True(budget.TryTake(4));
        Assert.Equal(10, budget.Taken);
        Assert.False(budget.TryTake(1));
        Assert.True(budget.TryTake(0));
    }

    // AC-9: a file over what is left is not read and throws ImportOverTotalException; a later one that fits is read and
    // counts in full.
    [Fact]
    public void ReadImportImage_OverTheBudget_NotTakenLaterOneFits()
    {
        string big = Path.Combine(parent, "big.png");
        File.WriteAllBytes(big, [.. Png, .. new byte[20]]);
        string small = Path.Combine(parent, "small.png");
        File.WriteAllBytes(small, Png);
        ImportBudget budget = new ImportBudget(Png.Length + 5);

        Assert.Throws<ImportOverTotalException>(() => NoteStore.ReadImportImage(big, budget));
        Assert.Equal(0, budget.Taken);
        Assert.Equal(Png, NoteStore.ReadImportImage(small, budget));
        Assert.Equal(Png.Length, budget.Taken);
        Assert.Equal(200L * 1024 * 1024, NoteStore.MaxImportTotalBytes);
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
}
