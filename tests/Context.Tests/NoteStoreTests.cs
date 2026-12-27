namespace Context.Tests;

public sealed class NoteStoreTests : IDisposable
{
    // 972: one folder name in its two Unicode spellings, built from escapes (NFC é, and e + combining acute).
    private const string Nfc = "Caf\u00e9";
    private const string Nfd = "Cafe\u0301";

    private readonly string parent;
    private readonly string root;

    public NoteStoreTests()
    {
        parent = Path.Combine(Path.GetTempPath(), "context-notes-" + Guid.NewGuid().ToString("N"));
        root = Path.Combine(parent, "Context");
        Directory.CreateDirectory(parent);
    }

    public void Dispose()
    {
        if (Directory.Exists(parent))
        {
            Directory.Delete(parent, recursive: true);
        }
    }

    [Fact]
    public void DefaultFolder_IsContextInAppData()
    {
        string expected = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Context");

        Assert.Equal(expected, NoteStore.DefaultFolder());
    }

    // #339 AC-3: the bytes become a new file, and no temp file stays.
    [Fact]
    public void WritePlainCopyBytes_WritesTheBytes()
    {
        string target = Path.Combine(parent, "Plan.pdf");

        NoteStore.WritePlainCopyBytes(target, [1, 2, 0, 255]);

        Assert.Equal([1, 2, 0, 255], File.ReadAllBytes(target));
        Assert.Equal([target], Directory.GetFileSystemEntries(parent));
    }

    // #339 AC-3: an existing file or folder is never overwritten, and no temp file stays.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WritePlainCopyBytes_TargetExists_ThrowsUnchanged(bool folder)
    {
        string target = Path.Combine(parent, "Plan.pdf");
        if (folder)
        {
            Directory.CreateDirectory(target);
        }
        else
        {
            File.WriteAllText(target, "theirs");
        }

        Exception? failure = Record.Exception(() => NoteStore.WritePlainCopyBytes(target, [1]));

        Assert.True(failure is IOException or UnauthorizedAccessException);
        Assert.Equal([target], Directory.GetFileSystemEntries(parent));
        Assert.Equal(folder, Directory.Exists(target));
        Assert.True(folder || File.ReadAllText(target) == "theirs");
    }

    // #339 AC-3: a folder that is not there is not made.
    [Fact]
    public void WritePlainCopyBytes_NoFolder_Throws()
    {
        Assert.ThrowsAny<IOException>(() => NoteStore.WritePlainCopyBytes(Path.Combine(parent, "missing", "Plan.pdf"), [1]));
        Assert.Empty(Directory.GetFileSystemEntries(parent));
    }

    // AC-1
    [Fact]
    public void Create_WritesTitleHeading_Utf8NoBom_AndCreatesRoot()
    {
        NoteStore store = new NoteStore(root);
        Assert.False(Directory.Exists(root));

        NoteInfo note = store.Create("Shopping list");

        string path = Path.Combine(root, "Shopping list.md");
        Assert.True(File.Exists(path));
        Assert.Equal("Shopping list", note.Name);
        Assert.Equal("# Shopping list\n"u8.ToArray(), File.ReadAllBytes(path));
    }

    // AC-1
    [Fact]
    public void Create_KeepsNonAsciiTitle_WithoutBom()
    {
        NoteStore store = new NoteStore(root);

        store.Create("Grüße");

        byte[] bytes = File.ReadAllBytes(Path.Combine(root, "Grüße.md"));
        Assert.NotEqual(0xEF, bytes[0]);
        Assert.Equal("# Grüße\n", System.Text.Encoding.UTF8.GetString(bytes));
    }

    // AC-2
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("a:b")]
    [InlineData("a\0b")]
    [InlineData("a\tb")]
    [InlineData(".hidden")]
    [InlineData("..")]
    [InlineData("../secret")]
    public void Create_RejectsInvalidTitle_WritesNothing(string title)
    {
        NoteStore store = new NoteStore(root);

        Assert.NotNull(NoteStore.ValidateTitle(title));
        Assert.Throws<ArgumentException>(() => store.Create(title));
        Assert.False(Directory.Exists(root));
        Assert.Empty(Directory.GetFileSystemEntries(parent));
    }

    // AC-2
    [Fact]
    public void Create_RejectsEveryInvalidFileNameChar()
    {
        NoteStore store = new NoteStore(root);

        foreach (char c in Path.GetInvalidFileNameChars())
        {
            Assert.Throws<ArgumentException>(() => store.Create($"a{c}b"));
        }

        Assert.False(Directory.Exists(root));
    }

    // AC-2
    [Fact]
    public void Create_TitleLength_100Ok_101Rejected()
    {
        NoteStore store = new NoteStore(root);

        Assert.Throws<ArgumentException>(() => store.Create(new string('a', 101)));
        Assert.False(Directory.Exists(root));

        store.Create(new string('a', 100));
        Assert.True(File.Exists(Path.Combine(root, new string('a', 100) + ".md")));
    }

    // AC-3
    [Theory]
    [InlineData("Shopping list")]
    [InlineData("SHOPPING LIST")]
    public void Create_Existing_ThrowsAndLeavesFileUnchanged(string title)
    {
        Directory.CreateDirectory(root);
        string path = Path.Combine(root, "Shopping list.md");
        byte[] original = "﻿my own text [x]\r\n"u8.ToArray();
        File.WriteAllBytes(path, original);
        NoteStore store = new NoteStore(root);

        Assert.Throws<NoteExistsException>(() => store.Create(title));

        Assert.Equal(original, File.ReadAllBytes(path));
        Assert.Single(Directory.GetFiles(root));
    }

    // AC-4
    [Fact]
    public void List_OnlyTopLevelMdFiles_SortedByNameIgnoringCase()
    {
        Directory.CreateDirectory(Path.Combine(root, "sub"));
        File.WriteAllText(Path.Combine(root, "sub", "y.md"), "y");
        File.WriteAllText(Path.Combine(root, "x.txt"), "x");
        File.WriteAllText(Path.Combine(root, "x.mdx"), "x");
        File.WriteAllText(Path.Combine(root, "beta.md"), "b");
        File.WriteAllText(Path.Combine(root, "Alpha.md"), "a");
        File.WriteAllText(Path.Combine(root, "gamma.md"), "g");
        DateTime modified = new DateTime(2026, 3, 4, 5, 6, 0, DateTimeKind.Local);
        File.SetLastWriteTime(Path.Combine(root, "beta.md"), modified);

        IReadOnlyList<NoteInfo> notes = new NoteStore(root).List();

        Assert.Equal(["Alpha", "beta", "gamma"], notes.Select(n => n.Name));
        Assert.Equal(modified, notes[1].Modified);
    }

    // AC-5
    [Fact]
    public void List_MissingRoot_IsEmpty_AndDoesNotCreateIt()
    {
        IReadOnlyList<NoteInfo> notes = new NoteStore(root).List();

        Assert.Empty(notes);
        Assert.False(Directory.Exists(root));
    }

    // AC-7
    [Theory]
    [InlineData("Shopping list")]
    [InlineData("shopping LIST")]
    [InlineData("Shopping list.md")]
    [InlineData("SHOPPING LIST.MD")]
    public void TryOpen_MatchesIgnoringCase_AndWithExtension(string name)
    {
        NoteStore store = new NoteStore(root);
        store.Create("Shopping list");
        File.AppendAllText(Path.Combine(root, "Shopping list.md"), "- milk [x]\n");

        Assert.True(store.TryOpen(name, out Note? note));
        Assert.NotNull(note);
        Assert.Equal("Shopping list", note.Name);
        Assert.Equal("# Shopping list\n- milk [x]\n", note.Text);
    }

    // AC-7
    [Fact]
    public void TryOpen_CannotEscapeRoot()
    {
        File.WriteAllText(Path.Combine(parent, "secret.md"), "secret");
        NoteStore store = new NoteStore(root);
        store.Create("note");

        Assert.False(store.TryOpen("../secret", out Note? relative));
        Assert.Null(relative);
        Assert.False(store.TryOpen("../secret.md", out _));
        Assert.False(store.TryOpen(Path.Combine(parent, "secret.md"), out _));
        Assert.False(store.TryOpen(Path.Combine(parent, "secret"), out _));
    }

    // AC-7
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(".md")]
    [InlineData("missing")]
    [InlineData("sub/y")]
    public void TryOpen_UnknownName_ReturnsFalse(string name)
    {
        Directory.CreateDirectory(Path.Combine(root, "sub"));
        File.WriteAllText(Path.Combine(root, "sub", "y.md"), "y");
        NoteStore store = new NoteStore(root);
        store.Create("note");

        Assert.False(store.TryOpen(name, out Note? note));
        Assert.Null(note);
    }

    // AC-7
    [Fact]
    public void TryOpen_MissingRoot_ReturnsFalse()
    {
        Assert.False(new NoteStore(root).TryOpen("x", out _));
        Assert.False(Directory.Exists(root));
    }

    // 013 AC-1
    [Theory]
    [InlineData("x.md", "x")]
    [InlineData("x.MD", "x")]
    [InlineData("x.md.md", "x")]
    [InlineData(" x .md ", "x")]
    [InlineData("x.mdx", "x.mdx")]
    [InlineData("notes.md draft", "notes.md draft")]
    [InlineData(".md", "")]
    [InlineData(".md.md", "")]
    public void NormalizeTitle_StripsTrailingMd(string title, string expected)
    {
        Assert.Equal(expected, NoteStore.NormalizeTitle(title));
    }

    // 013 AC-2
    [Fact]
    public void Create_TitleEndingInMd_WritesSingleExtension()
    {
        NoteStore store = new NoteStore(root);

        NoteInfo note = store.Create("x.md");

        Assert.Equal("x", note.Name);
        Assert.Equal("# x\n"u8.ToArray(), File.ReadAllBytes(Path.Combine(root, "x.md")));
        Assert.False(File.Exists(Path.Combine(root, "x.md.md")));
        Assert.Single(Directory.GetFiles(root));
    }

    // 013 AC-6
    [Fact]
    public void Create_100CharTitlePlusMd_IsAccepted()
    {
        NoteStore store = new NoteStore(root);
        string title = new string('a', 100);

        NoteInfo note = store.Create(title + ".md");

        Assert.Equal(title, note.Name);
        Assert.True(File.Exists(Path.Combine(root, title + ".md")));
    }

    // 013 AC-5, AC-6
    [Theory]
    [InlineData(".md")]
    [InlineData(".md.md")]
    [InlineData("a/b.md")]
    [InlineData(".x.md")]
    [InlineData("..md")]
    public void Create_InvalidAfterStripping_IsRejected(string title)
    {
        NoteStore store = new NoteStore(root);

        Assert.Throws<ArgumentException>(() => store.Create(title));
        Assert.False(Directory.Exists(root));
    }

    // 013 AC-4
    [Theory]
    [InlineData("x.md")]
    [InlineData("X.MD")]
    public void Create_ExistingAfterStripping_Throws(string title)
    {
        NoteStore store = new NoteStore(root);
        store.Create("x");

        NoteExistsException error = Assert.Throws<NoteExistsException>(() => store.Create(title));

        Assert.Equal("x", error.Name, ignoreCase: true);
        Assert.Single(Directory.GetFiles(root));
    }

    // 013 AC-7
    [Fact]
    public void TryOpen_LegacyDoubleExtension_OpensByListedName()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "x.md.md"), "legacy");
        NoteStore store = new NoteStore(root);

        Assert.Equal(["x.md"], store.List().Select(n => n.Name));
        Assert.True(store.TryOpen("x.md", out Note? note));
        Assert.NotNull(note);
        Assert.Equal("x.md", note.Name);
        Assert.Equal("legacy", note.Text);
    }

    // 013 AC-7
    [Fact]
    public void TryOpen_WithMd_StillOpensPlainNote()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "y.md"), "plain");
        NoteStore store = new NoteStore(root);

        Assert.True(store.TryOpen("y.md", out Note? note));
        Assert.NotNull(note);
        Assert.Equal("y", note.Name);
        Assert.Equal("plain", note.Text);
    }

    // 013 AC-7
    [Fact]
    public void TryOpen_BothFilesExist_TypedNameWinsThenStripped()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "x.md.md"), "legacy");
        File.WriteAllText(Path.Combine(root, "x.md"), "plain");
        NoteStore store = new NoteStore(root);

        Assert.True(store.TryOpen("x.md", out Note? legacy));
        Assert.Equal("legacy", legacy!.Text);
        Assert.True(store.TryOpen("x", out Note? plain));
        Assert.Equal("plain", plain!.Text);
    }

    private const string ReservedMessage =
        "A note title can't be a name Windows reserves (CON, PRN, AUX, NUL, COM1-9, LPT1-9).";

    private const string TrailingMessage = "A note title can't end with a dot or a space.";

    // 018 AC-1
    [Theory]
    [InlineData("CON")]
    [InlineData("con")]
    [InlineData("Prn")]
    [InlineData("AUX")]
    [InlineData("nul")]
    [InlineData("COM1")]
    [InlineData("com9")]
    [InlineData("LPT1")]
    [InlineData("lpt9")]
    [InlineData("COM\u00B9")]
    [InlineData("LPT\u00B3")]
    [InlineData("CON.txt")]
    [InlineData("nul.tar.gz")]
    [InlineData("Aux.notes")]
    [InlineData("CON .txt")]
    public void ValidateTitle_WindowsReservedName_IsRejected(string title)
    {
        Assert.Equal(ReservedMessage, NoteStore.ValidateTitle(title));
    }

    // 018 AC-2
    [Theory]
    [InlineData("CONSOLE")]
    [InlineData("Contact")]
    [InlineData("ICON")]
    [InlineData("NULL")]
    [InlineData("COM")]
    [InlineData("COM0")]
    [InlineData("COM10")]
    [InlineData("LPT")]
    [InlineData("LPT0")]
    [InlineData("my CON")]
    [InlineData("CON x")]
    [InlineData("AUX-notes")]
    [InlineData("x.CON")]
    public void ValidateTitle_ResemblesReservedName_IsValid(string title)
    {
        Assert.Null(NoteStore.ValidateTitle(title));
    }

    // 018 AC-3
    [Theory]
    [InlineData("x.")]
    [InlineData("x..")]
    [InlineData("Notes...")]
    [InlineData("x ")]
    public void ValidateTitle_TrailingDotOrSpace_IsRejected(string title)
    {
        Assert.Equal(TrailingMessage, NoteStore.ValidateTitle(title));
    }

    // 018 AC-4
    [Theory]
    [InlineData("v1.2 notes")]
    [InlineData("a. b")]
    [InlineData("Shopping list")]
    public void ValidateTitle_InnerDotsAndSpaces_AreValid(string title)
    {
        Assert.Null(NoteStore.ValidateTitle(title));
    }

    // 018 AC-5
    [Theory]
    [InlineData(".", "A note title can't start with a dot.")]
    [InlineData("..", "A note title can't start with a dot.")]
    [InlineData("a/b.", "A note title can't contain / \\ : or control characters.")]
    public void ValidateTitle_ExistingRules_KeepPriority(string title, string message)
    {
        Assert.Equal(message, NoteStore.ValidateTitle(title));
    }

    // 018 AC-5
    [Fact]
    public void ValidateTitle_TooLongEndingInDot_GetsLengthMessage()
    {
        string title = new string('a', 100) + ".";

        Assert.Equal("A note title can be at most 100 characters.", NoteStore.ValidateTitle(title));
    }

    // 018 AC-6
    [Theory]
    [InlineData("CON")]
    [InlineData("nul.txt")]
    [InlineData("x.")]
    [InlineData("x..md")]
    public void Create_WindowsUnsafeTitle_IsRejected(string title)
    {
        NoteStore store = new NoteStore(root);

        Assert.Throws<ArgumentException>(() => store.Create(title));
        Assert.False(Directory.Exists(root));
    }

    // AC-10
    [Fact]
    public void Save_InvalidTitle_Throws()
    {
        NoteStore store = new NoteStore(root);

        Assert.Throws<ArgumentException>(() => store.Save("CON", [1]));
        Assert.False(Directory.Exists(root));
    }

    // AC-9
    [Fact]
    public void Contains_IsTrueForRootAndInside_FalseOutside_AndFollowsLinks()
    {
        Directory.CreateDirectory(root);
        NoteStore store = new NoteStore(root);
        string link = Path.Combine(parent, "link");
        Directory.CreateSymbolicLink(link, root);

        Assert.True(store.Contains(root));
        Assert.True(store.Contains(Path.Combine(root, "x.md")));
        Assert.True(store.Contains(Path.Combine(root, "sub", "..", "x.md")));
        Assert.True(store.Contains(Path.Combine(link, "x.md")));
        Assert.False(store.Contains(Path.Combine(parent, "x.md")));
        Assert.False(store.Contains(root + "-other"));
    }

    // 298 AC-5: the answers for the root, inside, `..`, a link, the parent and a sibling don't depend on IgnoresCase.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Contains_RootInsideAndOutside_DoNotDependOnIgnoresCase(bool ignoresCase)
    {
        Directory.CreateDirectory(root);
        NoteStore store = new NoteStore(root) { IgnoresCase = _ => ignoresCase };
        string link = Path.Combine(parent, "link");
        Directory.CreateSymbolicLink(link, root);

        Assert.True(store.Contains(root));
        Assert.True(store.Contains(Path.Combine(root, "x.md")));
        Assert.True(store.Contains(Path.Combine(root, "sub", "..", "x.md")));
        Assert.True(store.Contains(Path.Combine(link, "x.md")));
        Assert.False(store.Contains(parent));
        Assert.False(store.Contains(Path.Combine(parent, "x.md")));
        Assert.False(store.Contains(root + "-other"));
        Assert.False(store.Contains(Path.Combine(root + "-other", "x.md")));
    }

    // 298 AC-6: a path that matches the root only when case is ignored is inside only when the file system ignores case.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Contains_CaseChangedRoot_FollowsIgnoresCase(bool ignoresCase)
    {
        Directory.CreateDirectory(root);
        string? seen = null;
        NoteStore store = new NoteStore(root)
        {
            IgnoresCase = folder =>
            {
                seen = folder;
                return ignoresCase;
            },
        };
        string caseChanged = Path.Combine(parent, "CONTEXT", "x.md");

        Assert.Equal(ignoresCase, store.Contains(caseChanged));
        Assert.NotNull(seen);
        Assert.EndsWith("Context", seen, StringComparison.Ordinal);
    }

    // 972 AC-1: on macOS the real default treats the NFC and the NFD spelling of the root as one path, both ways.
    [Theory]
    [InlineData(Nfc, Nfd)]
    [InlineData(Nfd, Nfc)]
    public void Contains_OtherUnicodeForm_DefaultOnMacOS_IsInside(string rootName, string otherName)
    {
        if (!OperatingSystem.IsMacOS())
        {
            return;
        }

        string accented = Path.Combine(parent, rootName);
        Directory.CreateDirectory(accented);
        NoteStore store = new NoteStore(accented);

        Assert.True(store.Contains(Path.Combine(parent, otherName)));
        Assert.True(store.Contains(Path.Combine(parent, otherName, "x.md")));
    }

    // 972 AC-1, AC-4: with IgnoresNormalization true the other spelling of the root and a path below it are inside, in
    // both directions; a sibling and the parent stay outside.
    [Theory]
    [InlineData(Nfc, Nfd)]
    [InlineData(Nfd, Nfc)]
    public void Contains_OtherUnicodeForm_IgnoresNormalization_IsInside(string rootName, string otherName)
    {
        string accented = Path.Combine(parent, rootName);
        Directory.CreateDirectory(accented);
        NoteStore store = new NoteStore(accented) { IgnoresNormalization = () => true, IgnoresCase = _ => false };

        Assert.True(store.Contains(Path.Combine(parent, otherName)));
        Assert.True(store.Contains(Path.Combine(parent, otherName, "x.md")));
        Assert.True(store.Contains(Path.Combine(parent, rootName, "x.md")));
        Assert.False(store.Contains(Path.Combine(parent, otherName + "-other")));
        Assert.False(store.Contains(Path.Combine(parent, otherName + "-other", "x.md")));
        Assert.False(store.Contains(parent));
        Assert.False(store.Contains(Path.Combine(parent, "x.md")));
    }

    // 972 AC-2: with IgnoresNormalization false (Windows and Linux) the two spellings stay different paths.
    [Theory]
    [InlineData(Nfc, Nfd)]
    [InlineData(Nfd, Nfc)]
    public void Contains_OtherUnicodeForm_KeepsNormalization_IsOutside(string rootName, string otherName)
    {
        string accented = Path.Combine(parent, rootName);
        Directory.CreateDirectory(accented);
        NoteStore store = new NoteStore(accented) { IgnoresNormalization = () => false, IgnoresCase = _ => true };

        Assert.False(store.Contains(Path.Combine(parent, otherName)));
        Assert.False(store.Contains(Path.Combine(parent, otherName, "x.md")));
        Assert.True(store.Contains(Path.Combine(parent, rootName, "x.md")));
    }

    // 972 AC-2: on Windows and Linux the real default keeps the two spellings apart.
    [Theory]
    [InlineData(Nfc, Nfd)]
    [InlineData(Nfd, Nfc)]
    public void Contains_OtherUnicodeForm_DefaultOffMacOS_IsOutside(string rootName, string otherName)
    {
        if (OperatingSystem.IsMacOS())
        {
            return;
        }

        string accented = Path.Combine(parent, rootName);
        Directory.CreateDirectory(accented);
        NoteStore store = new NoteStore(accented);

        Assert.False(store.IgnoresNormalization());
        Assert.False(store.Contains(Path.Combine(parent, otherName)));
        Assert.False(store.Contains(Path.Combine(parent, otherName, "x.md")));
    }

    // 972 AC-4: a candidate that differs from the root in both form and case is inside only when IgnoresCase answers
    // true, and IgnoresCase gets the resolved root as spelled.
    [Theory]
    [InlineData(Nfc, "CAFE\u0301", false)]
    [InlineData(Nfc, "CAFE\u0301", true)]
    [InlineData(Nfd, "CAF\u00c9", false)]
    [InlineData(Nfd, "CAF\u00c9", true)]
    public void Contains_OtherFormAndCase_FollowsIgnoresCase(string rootName, string otherName, bool ignoresCase)
    {
        string accented = Path.Combine(parent, rootName);
        Directory.CreateDirectory(accented);
        string? seen = null;
        NoteStore store = new NoteStore(accented)
        {
            IgnoresNormalization = () => true,
            IgnoresCase = folder =>
            {
                seen = folder;
                return ignoresCase;
            },
        };

        Assert.Equal(ignoresCase, store.Contains(Path.Combine(parent, otherName, "x.md")));
        Assert.NotNull(seen);
        Assert.EndsWith(rootName, seen, StringComparison.Ordinal);
    }

    // 972 AC-5: a candidate with a lone surrogate never throws and gets the same answer with and without the seam.
    // The names are built in the test, not as theory data, so no runner has to serialise invalid UTF-16.
    [Fact]
    public void Contains_LoneSurrogate_SameAnswerEitherWay()
    {
        Directory.CreateDirectory(root);
        NoteStore normalizing = new NoteStore(root) { IgnoresNormalization = () => true, IgnoresCase = _ => false };
        NoteStore plain = new NoteStore(root) { IgnoresNormalization = () => false, IgnoresCase = _ => false };
        foreach (string name in new[] { "a\ud800b", "Context\udc00" })
        {
            string outside = Path.Combine(parent, name);
            string inside = Path.Combine(root, name);

            Assert.Equal(plain.Contains(outside), normalizing.Contains(outside));
            Assert.Equal(plain.Contains(inside), normalizing.Contains(inside));
            Assert.False(normalizing.Contains(outside));
            Assert.True(normalizing.Contains(inside));
        }
    }

    // 298 AC-7: the default probe agrees with what the file system does in the same folder.
    [Fact]
    public void IgnoresCase_Default_AgreesWithFileSystem()
    {
        NoteStore store = new NoteStore(root);
        Directory.CreateDirectory(Path.Combine(parent, "probe-a"));
        bool groundTruth = Directory.Exists(Path.Combine(parent, "probe-A"));

        Assert.Equal(groundTruth, store.IgnoresCase(parent));
        Assert.Equal(groundTruth, store.IgnoresCase(Path.Combine(parent, "probe-a")));
    }

    // 298 AC-8: when SameEntry throws, the default probe answers true (the more refusing answer).
    [Fact]
    public void IgnoresCase_SameEntryThrowsIOException_IsTrue()
    {
        NoteStore store = new NoteStore(root) { SameEntry = (_, _) => throw new IOException("probe failed") };

        Assert.True(store.IgnoresCase(parent));
    }

    // 298 AC-8
    [Fact]
    public void IgnoresCase_SameEntryThrowsUnauthorizedAccess_IsTrue()
    {
        NoteStore store = new NoteStore(root) { SameEntry = (_, _) => throw new UnauthorizedAccessException("denied") };

        Assert.True(store.IgnoresCase(parent));
    }

    // 298 AC-8: a path with no letter to flip (the file system root) can't be probed, so it answers true; a folder
    // without a letter is probed through the nearest folder above it that has one.
    [Fact]
    public void IgnoresCase_NoLetterToFlip_IsTrue_ElseProbesFolderAbove()
    {
        string digits = Path.Combine(parent, "123");
        Directory.CreateDirectory(digits);
        List<string> probed = [];
        NoteStore store = new NoteStore(root)
        {
            SameEntry = (original, _) =>
            {
                probed.Add(original);
                return false;
            },
        };

        Assert.True(store.IgnoresCase(Path.GetPathRoot(parent)!));
        Assert.Empty(probed);
        Assert.False(store.IgnoresCase(digits));
        Assert.Equal([parent], probed);
    }

    // 876 AC-6: a name that is missing or has no ASCII letter can't be probed, so it answers true.
    [Fact]
    public void NameIgnoresCase_MissingOrNoLetter_IsTrue()
    {
        Directory.CreateDirectory(root);
        File.WriteAllBytes(Path.Combine(root, "123"), [1]);

        Assert.True(NoteStore.NameIgnoresCase(root, "missing.md"));
        Assert.True(NoteStore.NameIgnoresCase(root, "123"));
    }

    // 876 AC-6: when the check throws (no folder, an invalid or over-long name) it answers true.
    [Fact]
    public void NameIgnoresCase_CheckFails_IsTrue()
    {
        Directory.CreateDirectory(root);

        Assert.True(NoteStore.NameIgnoresCase(null!, "plan.md"));
        Assert.True(NoteStore.NameIgnoresCase(root, "pl\0an.md"));
        Assert.True(NoteStore.NameIgnoresCase(root, new string('a', 5000) + ".md"));
    }

    // 876 AC-6: for an existing file and an existing folder the probe agrees with the file system in that folder.
    [Fact]
    public void NameIgnoresCase_FileAndFolder_AgreeWithFileSystem()
    {
        Directory.CreateDirectory(root);
        File.WriteAllBytes(Path.Combine(root, "plan.md"), [1]);
        Directory.CreateDirectory(Path.Combine(root, "Work"));

        Assert.Equal(File.Exists(Path.Combine(root, "Plan.md")), NoteStore.NameIgnoresCase(root, "plan.md"));
        Assert.Equal(Directory.Exists(Path.Combine(root, "work")), NoteStore.NameIgnoresCase(root, "Work"));
    }

    // 876 AC-6: on a case-sensitive folder, plan.md alone and plan.md next to Plan.md both answer false. A temp disk
    // that ignores case can't hold both, so the second half returns early there.
    [Fact]
    public void NameIgnoresCase_CaseSensitiveFolder_IsFalse()
    {
        Directory.CreateDirectory(root);
        File.WriteAllBytes(Path.Combine(root, "plan.md"), [1]);
        if (NoteStore.NameIgnoresCase(root, "plan.md"))
        {
            Assert.True(File.Exists(Path.Combine(root, "Plan.md")));
            return;
        }

        File.WriteAllBytes(Path.Combine(root, "Plan.md"), [2]);

        Assert.False(NoteStore.NameIgnoresCase(root, "plan.md"));
        Assert.False(NoteStore.NameIgnoresCase(root, "Plan.md"));
    }

    // 298 AC-1 / AC-2: the temp name stays short for any valid title and keeps short titles whole.
    [Theory]
    [InlineData("Shopping list")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaab")]
    [InlineData("cjk100")]
    [InlineData("emoji50")]
    [InlineData("cjk72")]
    public void TempPath_IsInFolder_Short_AndWholeRunes(string title)
    {
        title = title switch
        {
            "cjk100" => new string('漢', 100),
            "cjk72" => new string('漢', 72),
            "emoji50" => string.Concat(Enumerable.Repeat("😀", 50)),
            _ => title,
        };
        Assert.Null(NoteStore.ValidateTitle(title));

        string temp = NoteStore.TempPath(root, title);
        string name = Path.GetFileName(temp);

        Assert.Equal(root, Path.GetDirectoryName(temp));
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(name) <= 255);
        Assert.StartsWith(".", name, StringComparison.Ordinal);
        Assert.EndsWith(".tmp", name, StringComparison.Ordinal);
        Assert.Matches(@"\.md\.[0-9a-f]{32}\.tmp$", name);
        for (int i = 0; i < name.Length; i++)
        {
            if (char.IsHighSurrogate(name[i]))
            {
                Assert.True(i + 1 < name.Length && char.IsLowSurrogate(name[i + 1]));
                i++;
            }
            else
            {
                Assert.False(char.IsLowSurrogate(name[i]));
            }
        }

        string prefix = name[1..name.LastIndexOf(".md.", StringComparison.Ordinal)];
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(prefix) <= NoteStore.MaxTempPrefixBytes);
        Assert.StartsWith(prefix, title, StringComparison.Ordinal);
        if (System.Text.Encoding.UTF8.GetByteCount(title) <= NoteStore.MaxTempPrefixBytes)
        {
            Assert.Matches("^" + System.Text.RegularExpressions.Regex.Escape("." + title + ".md.") + "[0-9a-f]{32}\\.tmp$", name);
        }
    }

    // 298 AC-3: a 72-character CJK title saves, replaces and leaves no temp file.
    [Fact]
    public void Save_LongMultiByteTitle_CreatesAndReplaces_NoTempLeft()
    {
        NoteStore store = new NoteStore(root);
        string title = new string('漢', 72);
        byte[] first = System.Text.Encoding.UTF8.GetBytes("# first\n");
        byte[] second = System.Text.Encoding.UTF8.GetBytes("# second\n");

        (NoteInfo note, bool replaced) = store.Save(title, first);

        string path = Path.Combine(root, title + ".md");
        Assert.False(replaced);
        Assert.Equal(title, note.Name);
        Assert.Equal(first, File.ReadAllBytes(path));
        Assert.Empty(Directory.GetFiles(root, "*.tmp"));

        (_, bool replacedAgain) = store.Save(title, second);

        Assert.True(replacedAgain);
        Assert.Equal(second, File.ReadAllBytes(path));
        Assert.Empty(Directory.GetFiles(root, "*.tmp"));
    }

    // 298 AC-4: CreateWithText with a 72-character CJK title succeeds and leaves no temp file.
    [Fact]
    public void CreateWithText_LongMultiByteTitle_NoTempLeft()
    {
        NoteStore store = new NoteStore(root);
        string title = new string('漢', 72);

        NoteInfo note = store.CreateWithText(title, "# text\n");

        Assert.Equal("# text\n", File.ReadAllText(note.Path));
        Assert.Equal(Path.Combine(root, title + ".md"), note.Path);
        Assert.Empty(Directory.GetFiles(root, "*.tmp"));
    }

    [Fact]
    public void ReadImport_RejectsMissingAndTooLarge()
    {
        Directory.CreateDirectory(parent);
        string big = Path.Combine(parent, "big.md");
        File.WriteAllBytes(big, new byte[NoteStore.MaxImportBytes + 1]);

        Assert.Throws<FileNotFoundException>(() => NoteStore.ReadImport(Path.Combine(parent, "none.md")));
        Assert.Throws<InvalidDataException>(() => NoteStore.ReadImport(big));
    }

    // 132 AC-7: the old magic bytes (00 43 54 58 45) get no special handling anywhere in the store.
    [Fact]
    public void FileStartingWithTheOldMagicBytes_IsReadLikeAnyOtherFile()
    {
        Directory.CreateDirectory(root);
        byte[] bytes = [0x00, 0x43, 0x54, 0x58, 0x45, 0x01, .. "rest\n"u8];
        File.WriteAllBytes(Path.Combine(root, "Old.md"), bytes);
        string outside = Path.Combine(parent, "old-import.md");
        File.WriteAllBytes(outside, bytes);
        NoteStore store = new NoteStore(root);
        NoteInfo info = Assert.Single(store.List());

        Assert.Equal("\0CTXE\u0001rest\n", store.Read(info));
        Assert.True(store.TryOpen("Old", out Note? note));
        Assert.Equal("\0CTXE\u0001rest\n", note!.Text);
        EditableNote editable = store.ReadForEdit(info);
        Assert.Equal("\0CTXE\u0001rest\n", editable.Text);
        Assert.Equal(NoteSaveResult.Saved, store.SaveIfUnchanged(editable, editable.Text + "more\n", out _));
        Assert.Equal((byte[])[.. bytes, .. "more\n"u8], File.ReadAllBytes(info.Path));
        Assert.Equal(bytes, NoteStore.ReadImport(outside));
    }

    // 132 AC-9: Save writes exactly the given bytes, for a new note and over an existing one.
    [Fact]
    public void Save_CreatesOrReplaces_KeepingTheExistingName_AndWritesTheBytesAsGiven()
    {
        NoteStore store = new NoteStore(root);
        store.Create("Plan");

        (NoteInfo replaced, bool wasReplaced) = store.Save("plan.md", "# New\n"u8.ToArray());
        (NoteInfo created, bool createdReplaced) = store.Save("Fresh", "# Fresh\n"u8.ToArray());

        Assert.True(wasReplaced);
        Assert.Equal("Plan", replaced.Name);
        Assert.False(createdReplaced);
        Assert.Equal(["Fresh", "Plan"], store.List().Select(n => n.Name));
        Assert.Equal("# New\n"u8.ToArray(), File.ReadAllBytes(replaced.Path));
        Assert.Equal("# Fresh\n"u8.ToArray(), File.ReadAllBytes(created.Path));
        Assert.Empty(Directory.GetFiles(root, "*.tmp"));
    }

    // 385 AC-1 (was 123 round 2): an empty file, a FIFO and /dev/null are refused; a FIFO is never opened, so the
    // import can't hang. A directory and a missing path stay "not found", a big file stays "too large".
    [Fact]
    public async Task ReadImport_FifoEmptyFileOrDevice_IsRefusedWithoutBlocking()
    {
        Directory.CreateDirectory(parent);
        string empty = Path.Combine(parent, "empty.md");
        File.WriteAllBytes(empty, []);
        string folder = Path.Combine(parent, "folder.md");
        Directory.CreateDirectory(folder);
        string big = Path.Combine(parent, "big.md");
        File.WriteAllBytes(big, new byte[NoteStore.MaxImportBytes + 1]);

        Assert.Throws<SpecialImportFileException>(() => NoteStore.ReadImport(empty));
        Assert.Throws<FileNotFoundException>(() => NoteStore.ReadImport(folder));
        Assert.Throws<FileNotFoundException>(() => NoteStore.ReadImport(Path.Combine(parent, "none.md")));
        Assert.Throws<InvalidDataException>(() => NoteStore.ReadImport(big));

        if (OperatingSystem.IsWindows())
        {
            return;
        }

        Assert.Throws<SpecialImportFileException>(() => NoteStore.ReadImport("/dev/null"));

        string fifo = Path.Combine(parent, "pipe.md");
        using (System.Diagnostics.Process mkfifo = System.Diagnostics.Process.Start("mkfifo", fifo))
        {
            mkfifo.WaitForExit();
        }

        Task<byte[]> read = Task.Run(() => NoteStore.ReadImport(fifo));
        Assert.Same(read, await Task.WhenAny(read, Task.Delay(TimeSpan.FromSeconds(5))));
        await Assert.ThrowsAsync<SpecialImportFileException>(() => read);
    }

    // 927 AC-5: off Windows a path whose last part is a symbolic link to a regular file is refused by both import
    // reads (no-follow open); the file itself still reads with its exact bytes.
    [Fact]
    public void ReadImport_AndReadImportImage_OnAFileLink_AreRefusedAsSpecial()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        byte[] bytes = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2];
        string real = Path.Combine(parent, "real.png");
        File.WriteAllBytes(real, bytes);
        string link = Path.Combine(parent, "link.png");
        string mdLink = Path.Combine(parent, "link.md");
        File.CreateSymbolicLink(link, real);
        File.CreateSymbolicLink(mdLink, real);

        Assert.Throws<SpecialImportFileException>(() => NoteStore.ReadImport(mdLink));
        Assert.Throws<SpecialImportFileException>(() => NoteStore.ReadImportImage(link));
        Assert.Throws<SpecialImportFileException>(() => NoteStore.ReadImportImage(link, new ImportBudget(NoteStore.MaxImportTotalBytes)));
        Assert.Equal(bytes, NoteStore.ReadImport(real));
        Assert.Equal(bytes, NoteStore.ReadImportImage(real));
    }

    // 927 AC-5: ReadImportImage keeps what it throws today for a missing file, a folder, an empty file, /dev/null, a
    // file over its cap and a FIFO (without blocking).
    [Fact]
    public async Task ReadImportImage_FifoEmptyFolderDeviceAndBig_AsBefore()
    {
        string empty = Path.Combine(parent, "empty.png");
        File.WriteAllBytes(empty, []);
        string folder = Path.Combine(parent, "folder.png");
        Directory.CreateDirectory(folder);
        string big = Path.Combine(parent, "big.png");
        File.WriteAllBytes(big, new byte[NoteAttachments.MaxBytes + 1]);

        Assert.Throws<SpecialImportFileException>(() => NoteStore.ReadImportImage(empty));
        Assert.Throws<FileNotFoundException>(() => NoteStore.ReadImportImage(folder));
        Assert.Throws<FileNotFoundException>(() => NoteStore.ReadImportImage(Path.Combine(parent, "none.png")));
        Assert.Throws<InvalidDataException>(() => NoteStore.ReadImportImage(big));

        if (OperatingSystem.IsWindows())
        {
            return;
        }

        Assert.Throws<SpecialImportFileException>(() => NoteStore.ReadImportImage("/dev/null"));

        string fifo = Path.Combine(parent, "pipe.png");
        using (System.Diagnostics.Process mkfifo = System.Diagnostics.Process.Start("mkfifo", fifo))
        {
            mkfifo.WaitForExit();
        }

        Task<byte[]> read = Task.Run(() => NoteStore.ReadImportImage(fifo));
        Assert.Same(read, await Task.WhenAny(read, Task.Delay(TimeSpan.FromSeconds(5))));
        await Assert.ThrowsAsync<SpecialImportFileException>(() => read);
    }

    // 385 AC-3: the .md rule both front ends share, ignoring case.
    [Theory]
    [InlineData("notes.txt", false)]
    [InlineData("notes", false)]
    [InlineData("notes.md.txt", false)]
    [InlineData("a.MD", true)]
    [InlineData("notes.md", true)]
    public void IsImportSource_NeedsMdEnding(string name, bool accepted)
    {
        Assert.Equal(accepted, NoteStore.IsImportSource(Path.Combine(parent, name)));
    }

    // 385 AC-4: create-only writes a free name, and refuses a plain note that exists (ignoring case).
    [Fact]
    public void Save_CreateOnly_WritesFreeName_RefusesExistingNote()
    {
        NoteStore store = new NoteStore(root);
        store.Create("Plan");
        string plan = Path.Combine(root, "Plan.md");
        byte[] before = File.ReadAllBytes(plan);

        (NoteInfo created, bool replaced) = store.Save("Fresh", "# Fresh\n"u8.ToArray(), createOnly: true);
        NoteTakenException taken = Assert.Throws<NoteTakenException>(() => store.Save("plan", "new\n"u8.ToArray(), createOnly: true));

        Assert.False(replaced);
        Assert.Equal("# Fresh\n"u8.ToArray(), File.ReadAllBytes(created.Path));
        Assert.Equal("Plan", taken.Name);
        Assert.Equal(before, File.ReadAllBytes(plan));
        Assert.Empty(Directory.GetFiles(root, "*.tmp"));
    }

    // 385 AC-4: a plain note that appears between the check and the move is never replaced.
    [Fact]
    public void Save_CreateOnly_NoteAppearsBeforeMove_ThrowsTakenAndKeepsIt()
    {
        NoteStore store = new NoteStore(root);
        Directory.CreateDirectory(root);
        string plan = Path.Combine(root, "Plan.md");
        byte[] theirs = "# Theirs\n"u8.ToArray();
        store.BeforeSaveMove = () => File.WriteAllBytes(plan, theirs);

        NoteTakenException taken = Assert.Throws<NoteTakenException>(() => store.Save("Plan", "mine\n"u8.ToArray(), createOnly: true));

        Assert.Equal("Plan", taken.Name);
        Assert.Equal(theirs, File.ReadAllBytes(plan));
        Assert.Empty(Directory.GetFiles(root, "*.tmp"));
    }

    // 385 AC-4: a sensitive note that appears between the check and the move, or exists before, still wins.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Save_SensitiveNoteAppearsBeforeMove_ThrowsExists(bool createOnly)
    {
        NoteStore store = new NoteStore(root);
        Directory.CreateDirectory(root);
        store.BeforeSaveMove = () => File.WriteAllText(Path.Combine(root, "Plan.ctxs"), "sealed");

        NoteExistsException exists = Assert.Throws<NoteExistsException>(() => store.Save("Plan", "mine\n"u8.ToArray(), createOnly));

        Assert.Equal("Plan", exists.Name);
        Assert.False(File.Exists(Path.Combine(root, "Plan.md")));
        Assert.Empty(Directory.GetFiles(root, "*.tmp"));
        Assert.Throws<NoteExistsException>(() => new NoteStore(root).Save("Plan", "again\n"u8.ToArray(), createOnly: true));
        Assert.Equal(["Plan.ctxs"], Directory.GetFiles(root).Select(Path.GetFileName));
    }

    // 134 AC-1: a rename moves the file, keeps its bytes and last-write time, strips .md and returns the new note.
    [Fact]
    public void Rename_Valid_MovesFileKeepingBytesAndTime()
    {
        NoteStore store = new NoteStore(root);
        store.Create("Plan");
        string old = Path.Combine(root, "Plan.md");
        byte[] bytes = "# Plan\r\nKept\r\n"u8.ToArray();
        File.WriteAllBytes(old, bytes);
        DateTime time = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(old, time);

        NoteInfo? renamed = store.Rename("plan", "  Project.md ");

        Assert.NotNull(renamed);
        Assert.Equal("Project", renamed.Name);
        Assert.Equal(Path.Combine(root, "Project.md"), renamed.Path);
        Assert.False(File.Exists(old));
        Assert.Equal(bytes, File.ReadAllBytes(renamed.Path));
        Assert.Equal(time, File.GetLastWriteTimeUtc(renamed.Path));
        Assert.Equal(["Project"], store.List().Select(n => n.Name).ToArray());
    }

    // 134 AC-1: an invalid title throws with the ValidateTitle text and moves nothing.
    [Theory]
    [InlineData("")]
    [InlineData("a/b")]
    [InlineData(".hidden")]
    [InlineData("CON")]
    [InlineData("a:b.md")]
    public void Rename_InvalidTitle_ThrowsValidateText(string title)
    {
        NoteStore store = new NoteStore(root);
        store.Create("Plan");

        ArgumentException error = Assert.Throws<ArgumentException>(() => store.Rename("Plan", title));

        Assert.StartsWith(NoteStore.ValidateTitle(NoteStore.NormalizeTitle(title))!, error.Message, StringComparison.Ordinal);
        Assert.Equal(["Plan"], store.List().Select(n => n.Name).ToArray());
    }

    // 134 AC-1: another note with that title, ignoring case, is never overwritten.
    [Fact]
    public void Rename_OtherNoteExistsIgnoringCase_Throws()
    {
        NoteStore store = new NoteStore(root);
        store.Create("Plan");
        store.Create("Other");

        NoteExistsException error = Assert.Throws<NoteExistsException>(() => store.Rename("Plan", "OTHER"));

        Assert.Equal("Note OTHER already exists.", error.Message);
        Assert.Equal("# Other\n", File.ReadAllText(Path.Combine(root, "Other.md")));
        Assert.Equal(["Other", "Plan"], store.List().Select(n => n.Name).ToArray());
    }

    // 134 AC-1: a case-only rename of the same note is allowed.
    [Fact]
    public void Rename_CaseOnly_Renames()
    {
        NoteStore store = new NoteStore(root);
        store.Create("Plan");

        NoteInfo? renamed = store.Rename("Plan", "plan");

        Assert.Equal("plan", renamed!.Name);
        Assert.Equal(["plan"], store.List().Select(n => n.Name).ToArray());
        Assert.Equal("# Plan\n", File.ReadAllText(renamed.Path));
    }

    // 134 AC-1: a missing note gives null and creates nothing.
    [Fact]
    public void Rename_Missing_ReturnsNull()
    {
        NoteStore store = new NoteStore(root);
        store.Create("Plan");

        Assert.Null(store.Rename("Nope", "Other"));
        Assert.Equal(["Plan"], store.List().Select(n => n.Name).ToArray());
    }

    // 134 AC-1: the same title as before writes nothing and returns the note.
    [Fact]
    public void Rename_SameName_WritesNothing()
    {
        NoteStore store = new NoteStore(root);
        store.Create("Plan");
        string path = Path.Combine(root, "Plan.md");
        DateTime time = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(path, time);

        NoteInfo? same = store.Rename("Plan", "Plan.md");

        Assert.Equal("Plan", same!.Name);
        Assert.Equal(path, same.Path);
        Assert.Equal(time, File.GetLastWriteTimeUtc(path));
        Assert.Equal(path, Assert.Single(Directory.GetFiles(root)));
    }

    // 134 AC-2: a delete removes the matched note only.
    [Fact]
    public void Delete_Hit_DeletesThatNote()
    {
        NoteStore store = new NoteStore(root);
        store.Create("Plan");
        store.Create("Other");

        Assert.True(store.Delete("plan.md"));

        Assert.Equal(["Other"], store.List().Select(n => n.Name).ToArray());
    }

    // 134 AC-2: a name that matches no note deletes nothing, also files outside the root or not in List().
    [Theory]
    [InlineData("Nope")]
    [InlineData("../outside")]
    [InlineData("sub/inner")]
    [InlineData("notes.txt")]
    [InlineData("notes")]
    public void Delete_Miss_DeletesNothing(string name)
    {
        NoteStore store = new NoteStore(root);
        store.Create("Plan");
        File.WriteAllText(Path.Combine(parent, "outside.md"), "x");
        Directory.CreateDirectory(Path.Combine(root, "sub"));
        File.WriteAllText(Path.Combine(root, "sub", "inner.md"), "x");
        File.WriteAllText(Path.Combine(root, "notes.txt"), "x");

        Assert.False(store.Delete(name));

        Assert.True(File.Exists(Path.Combine(parent, "outside.md")));
        Assert.True(File.Exists(Path.Combine(root, "sub", "inner.md")));
        Assert.True(File.Exists(Path.Combine(root, "notes.txt")));
        Assert.Equal(["Plan"], store.List().Select(n => n.Name).ToArray());
    }

    // 136 AC-9: a sensitive note is a top-level <name>.ctxs; Core lists it by name and never as a plain note.
    [Fact]
    public void ListSensitive_ListsTopLevelSealedFiles_ByNameOnly()
    {
        Directory.CreateDirectory(Path.Combine(root, "sub"));
        File.WriteAllText(Path.Combine(root, "Plan.md"), "plain");
        File.WriteAllText(Path.Combine(root, "beta.ctxs"), "sealed-b");
        File.WriteAllText(Path.Combine(root, "Alpha.ctxs"), "sealed-a");
        File.WriteAllText(Path.Combine(root, "sub", "Inner.ctxs"), "sealed-i");
        File.WriteAllText(Path.Combine(root, ".Alpha.ctxs.1234.tmp"), "temp");
        NoteStore store = new NoteStore(root);

        IReadOnlyList<NoteInfo> found = store.ListSensitive();

        Assert.Equal(".ctxs", NoteStore.SensitiveExtension);
        Assert.Equal(["Alpha", "beta"], found.Select(n => n.Name).ToArray());
        Assert.Equal(Path.Combine(root, "Alpha.ctxs"), found[0].Path);
        Assert.Equal(["Plan"], store.List().Select(n => n.Name).ToArray());
        Assert.Empty(new NoteStore(Path.Combine(parent, "nothing")).ListSensitive());
        Assert.False(Directory.Exists(Path.Combine(parent, "nothing")));
    }

    // 136 AC-9: found by name ignoring case, exact case first; never opened or read as a plain note.
    [Fact]
    public void TryFindSensitive_FindsByName_AndPlainLookupsMiss()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "Plan.ctxs"), "sealed");
        File.WriteAllText(Path.Combine(root, "Other.md"), "plain");
        NoteStore store = new NoteStore(root);

        Assert.True(store.TryFindSensitive(" plan ", out NoteInfo? found));
        Assert.Equal("Plan", found!.Name);
        Assert.False(store.TryFindSensitive("Other", out _));
        Assert.False(store.TryFindSensitive("Gone", out _));
        Assert.False(store.TryFind("Plan", out _));
        Assert.False(store.TryOpen("Plan", out _));
    }

    // 136 AC-7: DeleteSensitive removes only the .ctxs; Delete never removes one.
    [Fact]
    public void DeleteSensitive_RemovesOnlyTheSealedFile()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "Plan.ctxs"), "sealed");
        File.WriteAllText(Path.Combine(root, "Plan.md"), "plain");
        File.WriteAllText(Path.Combine(root, "Only.ctxs"), "sealed");
        NoteStore store = new NoteStore(root);

        Assert.False(store.Delete("Only"));
        Assert.True(File.Exists(Path.Combine(root, "Only.ctxs")));
        Assert.False(store.DeleteSensitive("Gone"));

        Assert.True(store.DeleteSensitive("plan"));

        Assert.False(File.Exists(Path.Combine(root, "Plan.ctxs")));
        Assert.Equal("plain", File.ReadAllText(Path.Combine(root, "Plan.md")));
        Assert.True(File.Exists(Path.Combine(root, "Only.ctxs")));
    }

    // 136 AC-7: a sensitive note's name is taken: no plain note is created, saved or renamed onto it.
    [Fact]
    public void SensitiveName_IsTakenForPlainNotes()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "Plan.ctxs"), "sealed");
        File.WriteAllText(Path.Combine(root, "Other.md"), "plain");
        NoteStore store = new NoteStore(root);

        Assert.Throws<NoteExistsException>(() => store.Create("plan"));
        Assert.Throws<NoteExistsException>(() => store.CreateWithText("Plan", "text"));
        Assert.Throws<NoteExistsException>(() => store.Save("PLAN", "text"u8.ToArray()));
        Assert.Throws<NoteExistsException>(() => store.Rename("Other", "Plan"));

        Assert.Equal(["Other.md", "Plan.ctxs"], Directory.GetFiles(root).Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal("sealed", File.ReadAllText(Path.Combine(root, "Plan.ctxs")));
    }

    // Writes a note file below the root; segments are joined as folders (Meetings/Meeting 1 -> Meetings/Meeting 1.md).
    private string WriteAt(string name, string text)
    {
        string path = Path.Combine([root, .. name.Split('/')]) + ".md";
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    // 152 AC-1: children are listed depth-first under Parent/Title, siblings by title ignoring case.
    [Fact]
    public void List_Subpages_DepthFirst_WithFullNames()
    {
        WriteAt("Meetings", "m");
        WriteAt("Meetings/meeting 2", "2");
        WriteAt("Meetings/Meeting 1", "1");
        WriteAt("Meetings/Meeting 1/Notes", "n");
        WriteAt("alpha", "a");
        WriteAt("Zeta", "z");

        IReadOnlyList<NoteInfo> notes = new NoteStore(root).List();

        Assert.Equal(["alpha", "Meetings", "Meetings/Meeting 1", "Meetings/Meeting 1/Notes", "Meetings/meeting 2", "Zeta"],
            notes.Select(n => n.Name).ToArray());
        NoteInfo deep = notes[3];
        Assert.Equal("Notes", deep.Title);
        Assert.Equal("Meetings/Meeting 1", deep.Parent);
        Assert.Equal(Path.Combine(root, "Meetings", "Meeting 1", "Notes.md"), deep.Path);
        Assert.Null(notes[1].Parent);
        Assert.Equal("Meetings", notes[1].Title);
    }

    // 152 AC-1: the child folder matches the stem exactly first, then ignoring case.
    [Fact]
    public void List_ChildFolder_MatchesIgnoringCase()
    {
        WriteAt("Plan", "p");
        Directory.CreateDirectory(Path.Combine(root, "plan"));
        File.WriteAllText(Path.Combine(root, "plan", "Step.md"), "s");

        IReadOnlyList<NoteInfo> notes = new NoteStore(root).List();

        Assert.Equal(["Plan", "Plan/Step"], notes.Select(n => n.Name).ToArray());
    }

    // 152 AC-1: orphan, hidden, calendar folders, bad or too-long titles and nested .ctxs are never listed.
    [Fact]
    public void List_SkipsOrphanHiddenCalendar_BadTitles_AndNestedSealed()
    {
        WriteAt("Orphan/Child", "o");
        WriteAt(".hidden", "h");
        WriteAt(".hidden/Inner", "i");
        WriteAt("calendar", "c");
        WriteAt("calendar/Event", "e");
        WriteAt("Notes", "n");
        WriteAt("Notes/.dot", "d");
        WriteAt("Notes/.dot/Deep", "d");
        WriteAt("Notes/Good", "g");
        File.WriteAllText(Path.Combine(root, "Notes", "Secret.ctxs"), "sealed");
        File.WriteAllText(Path.Combine(root, "Notes", "trail .md"), "bad");
        File.WriteAllText(Path.Combine(root, "Notes", "CON.md"), "bad");
        string longTitle = new string('a', NoteStore.MaxTitleLength);
        string deep = "Notes";
        for (int i = 0; i < 4; i++)
        {
            deep += "/" + longTitle;
            WriteAt(deep, "x");
        }

        NoteStore store = new NoteStore(root);
        IReadOnlyList<NoteInfo> notes = store.List();

        string[] names = notes.Select(n => n.Name).ToArray();
        Assert.Contains("calendar", names);
        Assert.Contains("Notes/Good", names);
        Assert.DoesNotContain(names, n => n.StartsWith("Orphan", StringComparison.Ordinal));
        Assert.DoesNotContain(names, n => n.Contains(".hidden/", StringComparison.Ordinal) || n.Contains(".dot", StringComparison.Ordinal));
        Assert.DoesNotContain("calendar/Event", names);
        Assert.DoesNotContain(names, n => n.Contains("Secret", StringComparison.Ordinal) || n.Contains("trail", StringComparison.Ordinal) || n.Contains("CON", StringComparison.Ordinal));
        Assert.All(names, n => Assert.True(n.Length <= NoteStore.MaxNameLength));
        Assert.Equal(3, names.Count(n => n.StartsWith("Notes/a", StringComparison.Ordinal)));
        Assert.Empty(store.ListSensitive());
    }

    // 152 AC-1: a symlinked child folder is never followed.
    [Fact]
    public void List_SymlinkedFolder_IsNotFollowed()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string outside = Path.Combine(parent, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "Leak.md"), "leak");
        WriteAt("Link", "l");
        Directory.CreateSymbolicLink(Path.Combine(root, "Link"), outside);

        IReadOnlyList<NoteInfo> notes = new NoteStore(root).List();

        Assert.Equal(["Link"], notes.Select(n => n.Name).ToArray());
    }

    // 152 AC-2: a data folder of today lists the same names, paths and order, and listing changes nothing.
    [Fact]
    public void List_TodaysDataFolder_Unchanged()
    {
        WriteAt("Plan", "p");
        WriteAt("beta", "b");
        WriteAt("Alpha", "a");
        Directory.CreateDirectory(Path.Combine(root, "calendar"));
        File.WriteAllText(Path.Combine(root, "calendar", "work.ics"), "BEGIN:VCALENDAR");
        File.WriteAllText(Path.Combine(root, "todos.json"), "[]");
        File.WriteAllText(Path.Combine(root, "context.db"), "db");
        string[] before = Snapshot();

        IReadOnlyList<NoteInfo> notes = new NoteStore(root).List();

        Assert.Equal(["Alpha", "beta", "Plan"], notes.Select(n => n.Name).ToArray());
        Assert.Equal(["Alpha.md", "beta.md", "Plan.md"], notes.Select(n => Path.GetRelativePath(root, n.Path)).ToArray());
        Assert.All(notes, n => Assert.Null(n.Parent));
        Assert.Equal(before, Snapshot());
    }

    private string[] Snapshot() =>
        Directory.GetFileSystemEntries(root, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(root, f) + ":" + (File.Exists(f) ? File.ReadAllText(f) : "dir"))
            .Order(StringComparer.Ordinal)
            .ToArray();

    // 152 AC-3: a child is found by full name with the usual rules; paths never match.
    [Fact]
    public void TryFind_Child_ByFullName_NeverByPath()
    {
        string path = WriteAt("Meetings", "m");
        WriteAt("Meetings/Meeting 1", "1");
        WriteAt("Orphan/Child", "o");
        NoteStore store = new NoteStore(root);

        Assert.True(store.TryFind("Meetings/Meeting 1", out NoteInfo? exact));
        Assert.Equal("Meetings/Meeting 1", exact!.Name);
        Assert.True(store.TryFind(" meetings/MEETING 1.md ", out NoteInfo? loose));
        Assert.Equal("Meetings/Meeting 1", loose!.Name);
        Assert.False(store.TryFind("Meetings/../Meetings", out _));
        Assert.False(store.TryFind("Meetings\\Meeting 1", out _));
        Assert.False(store.TryFind(path, out _));
        Assert.False(store.TryFind(Path.Combine(root, "Meetings", "Meeting 1"), out _));
        Assert.False(store.TryFind("Orphan/Child", out _));
        Assert.False(store.TryOpen("Orphan/Child", out _));
    }

    // 152 AC-4: CreateChild writes the heading into the parent's folder, creating it.
    [Fact]
    public void CreateChild_WritesHeading_InParentFolder()
    {
        WriteAt("Meetings", "m");
        NoteStore store = new NoteStore(root);

        NoteInfo made = store.CreateChild("meetings", "  Meeting 1 ");

        Assert.Equal("Meetings/Meeting 1", made.Name);
        Assert.Equal(Path.Combine(root, "Meetings", "Meeting 1.md"), made.Path);
        Assert.Equal("# Meeting 1\n"u8.ToArray(), File.ReadAllBytes(made.Path));
        NoteInfo deeper = store.CreateChild("Meetings/Meeting 1", "Notes");
        Assert.Equal(Path.Combine(root, "Meetings", "Meeting 1", "Notes.md"), deeper.Path);
        Assert.Equal(["Meetings", "Meetings/Meeting 1", "Meetings/Meeting 1/Notes"], store.List().Select(n => n.Name).ToArray());
    }

    // 152 AC-4: bad titles, clashes, missing or calendar parents and long names are refused.
    [Fact]
    public void CreateChild_Refusals()
    {
        WriteAt("Meetings", "m");
        WriteAt("Meetings/Meeting 1", "1");
        WriteAt("Calendar", "c");
        WriteAt("Calendar/Sub", "s");
        NoteStore store = new NoteStore(root);
        string[] before = Snapshot();

        Assert.Throws<ArgumentException>(() => store.CreateChild("Meetings", "a/b"));
        Assert.Throws<ArgumentException>(() => store.CreateChild("Meetings", ""));
        Assert.Throws<NoteExistsException>(() => store.CreateChild("Meetings", "MEETING 1"));
        Assert.Throws<ArgumentException>(() => store.CreateChild("Gone", "Child"));
        Assert.Throws<ArgumentException>(() => store.CreateChild("Calendar", "Child"));
        Assert.Throws<ArgumentException>(() => store.CreateChild("../Meetings", "Child"));

        string longTitle = new string('a', NoteStore.MaxTitleLength);
        string name = "Meetings";
        for (int i = 0; i < 3; i++)
        {
            name = store.CreateChild(name, longTitle).Name;
        }

        before = Snapshot();
        Assert.Throws<ArgumentException>(() => store.CreateChild(name, longTitle));
        Assert.Equal(before, Snapshot());
    }

    // 152 AC-5: renaming a parent moves its children; bytes stay; old names are gone.
    [Fact]
    public void Rename_WithChildren_MovesSubtree()
    {
        WriteAt("Meetings", "m");
        WriteAt("Meetings/Meeting 1", "one");
        WriteAt("Meetings/Meeting 1/Notes", "notes");
        NoteStore store = new NoteStore(root);

        NoteInfo? renamed = store.Rename("Meetings", "Calls");

        Assert.Equal("Calls", renamed!.Name);
        Assert.Equal(["Calls", "Calls/Meeting 1", "Calls/Meeting 1/Notes"], store.List().Select(n => n.Name).ToArray());
        Assert.Equal("one", File.ReadAllText(Path.Combine(root, "Calls", "Meeting 1.md")));
        Assert.Equal("notes", File.ReadAllText(Path.Combine(root, "Calls", "Meeting 1", "Notes.md")));
        Assert.False(Directory.Exists(Path.Combine(root, "Meetings")));
        Assert.False(File.Exists(Path.Combine(root, "Meetings.md")));
    }

    // 152 AC-5: a child keeps its parent; a case-only rename with children keeps them; clashes are against siblings.
    [Fact]
    public void Rename_Child_CaseOnly_AndSiblingClash()
    {
        WriteAt("Meetings", "m");
        WriteAt("Meetings/Meeting 1", "one");
        WriteAt("Meetings/Meeting 1/Notes", "notes");
        WriteAt("Meetings/Other", "o");
        WriteAt("Other", "top");
        File.WriteAllText(Path.Combine(root, "Secret.ctxs"), "sealed");
        NoteStore store = new NoteStore(root);

        Assert.Throws<NoteExistsException>(() => store.Rename("Meetings/Meeting 1", "other"));
        NoteInfo? sensitiveTitle = store.Rename("Meetings/Other", "Secret");
        Assert.Equal("Meetings/Secret", sensitiveTitle!.Name);
        Assert.Throws<NoteExistsException>(() => store.Rename("Meetings", "secret"));
        Assert.Throws<ArgumentException>(() => store.Rename("Meetings/Meeting 1", "a/b"));

        NoteInfo? caseOnly = store.Rename("Meetings/Meeting 1", "MEETING 1");

        Assert.Equal("Meetings/MEETING 1", caseOnly!.Name);
        Assert.Equal(["Meetings", "Meetings/MEETING 1", "Meetings/MEETING 1/Notes", "Meetings/Secret", "Other"],
            store.List().Select(n => n.Name).ToArray());
        Assert.Equal("notes", File.ReadAllText(Path.Combine(root, "Meetings", "MEETING 1", "Notes.md")));

        NoteInfo? top = store.Rename("meetings", "MEETINGS");
        Assert.Equal("MEETINGS", top!.Name);
        Assert.Contains("MEETINGS/MEETING 1/Notes", store.List().Select(n => n.Name));
    }

    // 152 AC-6: Move puts a note and its subtree under another note, and back to the top level.
    [Fact]
    public void Move_SubtreeUnderParent_AndBackToTop()
    {
        WriteAt("Meetings", "m");
        WriteAt("Archive", "a");
        WriteAt("Meetings/Meeting 1", "one");
        NoteStore store = new NoteStore(root);

        NoteInfo? moved = store.Move("Meetings", "archive");

        Assert.Equal("Archive/Meetings", moved!.Name);
        Assert.Equal(["Archive", "Archive/Meetings", "Archive/Meetings/Meeting 1"], store.List().Select(n => n.Name).ToArray());
        Assert.Equal("one", File.ReadAllText(Path.Combine(root, "Archive", "Meetings", "Meeting 1.md")));
        Assert.Null(store.Move("Gone", null));

        NoteInfo? back = store.Move("Archive/Meetings", "  ");

        Assert.Equal("Meetings", back!.Name);
        Assert.Equal(["Archive", "Meetings", "Meetings/Meeting 1"], store.List().Select(n => n.Name).ToArray());
        Assert.Equal(store.List()[1], store.Move("Meetings", null));
    }

    // 152 AC-6: under itself, a descendant, calendar, a missing parent, too long or a clash is refused; nothing changes.
    [Fact]
    public void Move_Refusals_ChangeNothing()
    {
        WriteAt("Meetings", "m");
        WriteAt("Meetings/Meeting 1", "one");
        WriteAt("calendar", "c");
        WriteAt("Archive", "a");
        WriteAt("Archive/Meeting 1", "clash");
        WriteAt("Top", "t");
        WriteAt("Meetings/Top", "child");
        string longTitle = new string('a', NoteStore.MaxTitleLength);
        WriteAt("Long", "l");
        WriteAt("Long/" + longTitle, "x");
        WriteAt("Long/" + longTitle + "/" + longTitle, "x");
        WriteAt("Long/" + longTitle + "/" + longTitle + "/" + longTitle, "x");
        WriteAt(longTitle, "deep");
        WriteAt(longTitle + "/" + longTitle, "deep child");
        NoteStore store = new NoteStore(root);
        string[] before = Snapshot();

        Assert.Throws<ArgumentException>(() => store.Move("Meetings", "Meetings"));
        Assert.Throws<ArgumentException>(() => store.Move("Meetings", "Meetings/Meeting 1"));
        Assert.Throws<ArgumentException>(() => store.Move("Meetings", "Calendar"));
        Assert.Throws<ArgumentException>(() => store.Move("Meetings", "Gone"));
        Assert.Throws<ArgumentException>(() => store.Move(longTitle, "Long/" + longTitle + "/" + longTitle));
        Assert.Throws<NoteExistsException>(() => store.Move("Meetings/Meeting 1", "Archive"));
        Assert.Throws<NoteExistsException>(() => store.Move("Meetings/top", null));

        Assert.Equal(before, Snapshot());
    }

    // 152 AC-6: when the folder move fails after the file move, the file goes back and the exception propagates.
    [Fact]
    public void Move_FolderMoveFails_RestoresFile()
    {
        WriteAt("Meetings", "m");
        WriteAt("Meetings/Meeting 1", "one");
        WriteAt("Archive", "a");
        NoteStore store = new NoteStore(root);
        string[] before = Snapshot();
        store.BeforeFolderMove = () => throw new IOException("disk gone");

        IOException error = Assert.Throws<IOException>(() => store.Move("Meetings", "Archive"));

        Assert.Equal("disk gone", error.Message);
        Assert.Equal(before, Snapshot());
        Assert.Equal(["Archive", "Meetings", "Meetings/Meeting 1"], store.List().Select(n => n.Name).ToArray());
    }

    // 152 AC-5: the same restore holds for a rename.
    [Fact]
    public void Rename_FolderMoveFails_RestoresFile()
    {
        WriteAt("Meetings", "m");
        WriteAt("Meetings/Meeting 1", "one");
        NoteStore store = new NoteStore(root);
        string[] before = Snapshot();
        store.BeforeFolderMove = () => throw new UnauthorizedAccessException("no");

        Assert.Throws<UnauthorizedAccessException>(() => store.Rename("Meetings", "Calls"));

        Assert.Equal(before, Snapshot());
    }

    // 152 AC-7: Descendants counts the notes below; Delete removes the subtree and only empty folders.
    [Fact]
    public void Delete_Subtree_KeepsStrayFiles()
    {
        WriteAt("Meetings", "m");
        WriteAt("Meetings/Meeting 1", "one");
        WriteAt("Meetings/Meeting 1/Notes", "notes");
        WriteAt("Meetings/Meeting 2", "two");
        File.WriteAllText(Path.Combine(root, "Meetings", "keep.txt"), "stray");
        WriteAt("Other", "o");
        NoteStore store = new NoteStore(root);

        Assert.Equal(3, store.Descendants("Meetings"));
        Assert.Equal(1, store.Descendants("meetings/meeting 1"));
        Assert.Equal(0, store.Descendants("Other"));
        Assert.Equal(0, store.Descendants("Gone"));

        Assert.True(store.Delete("Meetings"));

        Assert.Equal(["Other"], store.List().Select(n => n.Name).ToArray());
        Assert.False(File.Exists(Path.Combine(root, "Meetings.md")));
        Assert.False(Directory.Exists(Path.Combine(root, "Meetings", "Meeting 1")));
        Assert.Equal("stray", File.ReadAllText(Path.Combine(root, "Meetings", "keep.txt")));
    }

    // 152 AC-7: deleting a child leaves its parent and siblings.
    [Fact]
    public void Delete_Child_RemovesEmptyFolder()
    {
        WriteAt("Meetings", "m");
        WriteAt("Meetings/Meeting 1", "one");
        NoteStore store = new NoteStore(root);

        Assert.True(store.Delete("Meetings/Meeting 1"));

        Assert.Equal(["Meetings"], store.List().Select(n => n.Name).ToArray());
        Assert.True(File.Exists(Path.Combine(root, "Meetings.md")));
    }

    // 174: a version file in a note's history folder (".history/<Title>/<id>.md" next to the note).
    private string WriteVersion(string name, string id, string text)
    {
        string[] parts = name.Split('/');
        string folder = Path.Combine([root, .. parts[..^1], NoteHistory.FolderName, parts[^1]]);
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, id + ".md");
        File.WriteAllText(path, text);
        return path;
    }

    private NoteHistory HistoryOf(NoteStore store) =>
        new NoteHistory(store, () => new DateTime(2026, 10, 29, 9, 0, 0, DateTimeKind.Utc));

    // 174 AC-1: a save with a history keeps the previous bytes, unchanged, before the note changes.
    [Fact]
    public void SaveIfUnchanged_WithHistory_KeepsThePreviousBytes()
    {
        string path = WriteAt("Work/Projects/N", "\uFEFFold\r\n");
        WriteAt("Work", "w");
        WriteAt("Work/Projects", "p");
        NoteStore store = new NoteStore(root);
        byte[] before = File.ReadAllBytes(path);
        Assert.True(store.TryFind("Work/Projects/N", out NoteInfo? note));
        EditableNote opened = store.ReadForEdit(note!);

        Assert.Equal(NoteSaveResult.Saved, store.SaveIfUnchanged(opened, "new\n", out _, HistoryOf(store)));

        string version = Path.Combine(root, "Work", "Projects", ".history", "N", "20261029T090000000Z.md");
        Assert.Equal(before, File.ReadAllBytes(version));
        Assert.Equal(["Work", "Work/Projects", "Work/Projects/N"], store.List().Select(n => n.Name));
    }

    // 174 AC-1: unchanged text and a file changed on disk keep no version.
    [Fact]
    public void SaveIfUnchanged_UnchangedOrChangedOnDisk_KeepsNothing()
    {
        string path = WriteAt("Plan", "old\n");
        NoteStore store = new NoteStore(root);
        Assert.True(store.TryFind("Plan", out NoteInfo? note));
        EditableNote opened = store.ReadForEdit(note!);

        Assert.Equal(NoteSaveResult.Unchanged, store.SaveIfUnchanged(opened, "old\n", out _, HistoryOf(store)));
        File.WriteAllText(path, "outside\n");
        Assert.Equal(NoteSaveResult.ChangedOnDisk, store.SaveIfUnchanged(opened, "mine\n", out _, HistoryOf(store)));

        Assert.False(Directory.Exists(Path.Combine(root, ".history")));
    }

    // 174 AC-4: when the version can't be written the note is not changed and no temp file is left.
    [Fact]
    public void SaveIfUnchanged_KeepFails_LeavesTheNote()
    {
        string path = WriteAt("Plan", "old\n");
        File.WriteAllText(Path.Combine(root, ".history"), "in the way");
        NoteStore store = new NoteStore(root);
        Assert.True(store.TryFind("Plan", out NoteInfo? note));
        EditableNote opened = store.ReadForEdit(note!);

        Assert.Throws<NoteHistoryException>(() => store.SaveIfUnchanged(opened, "new\n", out _, HistoryOf(store)));

        Assert.Equal("old\n", File.ReadAllText(path));
        Assert.Equal([".history", "Plan.md"], Directory.GetFiles(root).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    // 174 AC-6: a rename moves the history; a case-only rename too.
    [Fact]
    public void Rename_MovesTheHistory_CaseOnlyToo()
    {
        WriteAt("Plan", "p");
        WriteVersion("Plan", "20261029T090000000Z", "old");
        NoteStore store = new NoteStore(root);

        store.Rename("Plan", "Project");
        Assert.Equal("old", File.ReadAllText(Path.Combine(root, ".history", "Project", "20261029T090000000Z.md")));
        Assert.Equal(["Project"], Directory.GetDirectories(Path.Combine(root, ".history")).Select(Path.GetFileName));

        store.Rename("Project", "PROJECT");
        Assert.Equal(["PROJECT"], Directory.GetDirectories(Path.Combine(root, ".history")).Select(Path.GetFileName));
        Assert.Equal("old", File.ReadAllText(Path.Combine(root, ".history", "PROJECT", "20261029T090000000Z.md")));
    }

    // 174 AC-6: a rename never moves a history over an existing one; nothing moves.
    [Fact]
    public void Rename_TargetHistoryExists_ChangesNothing()
    {
        WriteAt("Plan", "p");
        WriteVersion("Plan", "20261029T090000000Z", "mine");
        WriteVersion("Project", "20261028T090000000Z", "left over");
        NoteStore store = new NoteStore(root);

        Assert.ThrowsAny<IOException>(() => store.Rename("Plan", "Project"));

        Assert.True(File.Exists(Path.Combine(root, "Plan.md")));
        Assert.Equal("mine", File.ReadAllText(Path.Combine(root, ".history", "Plan", "20261029T090000000Z.md")));
        Assert.Equal("left over", File.ReadAllText(Path.Combine(root, ".history", "Project", "20261028T090000000Z.md")));
    }

    // 174 AC-6: a move takes the history to the new folder; the subpages' histories move with the child folder.
    [Fact]
    public void Move_TakesTheHistory_AndTheSubpagesHistories()
    {
        WriteAt("Work", "w");
        WriteAt("Plan", "p");
        WriteAt("Plan/Step", "s");
        WriteVersion("Plan", "20261029T090000000Z", "plan old");
        WriteVersion("Plan/Step", "20261029T090000000Z", "step old");
        NoteStore store = new NoteStore(root);

        store.Move("Plan", "Work");

        Assert.Equal("plan old", File.ReadAllText(Path.Combine(root, "Work", ".history", "Plan", "20261029T090000000Z.md")));
        Assert.Equal("step old", File.ReadAllText(Path.Combine(root, "Work", "Plan", ".history", "Step", "20261029T090000000Z.md")));
        Assert.False(Directory.Exists(Path.Combine(root, ".history")));
        Assert.Equal(["Work", "Work/Plan", "Work/Plan/Step"], store.List().Select(n => n.Name));
    }

    // 174 AC-6: Delete keeps the history unless asked; with removeHistory every deleted note's history goes.
    [Fact]
    public void Delete_History_OnlyWhenAsked()
    {
        WriteAt("Plan", "p");
        WriteAt("Plan/Step", "s");
        WriteAt("Other", "o");
        WriteVersion("Plan", "20261029T090000000Z", "plan old");
        WriteVersion("Plan/Step", "20261029T090000000Z", "step old");
        WriteVersion("Other", "20261029T090000000Z", "other old");
        NoteStore store = new NoteStore(root);

        Assert.True(store.Delete("Other"));
        Assert.True(File.Exists(Path.Combine(root, ".history", "Other", "20261029T090000000Z.md")));

        Assert.True(store.Delete("Plan", removeHistory: true));
        Assert.False(Directory.Exists(Path.Combine(root, "Plan")));
        Assert.False(Directory.Exists(Path.Combine(root, ".history", "Plan")));
        Assert.True(Directory.Exists(Path.Combine(root, ".history", "Other")));
    }

    // 174 AC-6: a delete with removeHistory removes a .history it empties, so a later note starts with none.
    [Fact]
    public void Delete_RemoveHistory_RemovesAnEmptiedHistoryFolder()
    {
        WriteAt("Plan", "p");
        WriteVersion("Plan", "20261029T090000000Z", "old");
        NoteStore store = new NoteStore(root);

        Assert.True(store.Delete("Plan", removeHistory: true));

        Assert.False(Directory.Exists(Path.Combine(root, ".history")));
    }

    // 174 AC-6: DeleteSensitive keeps the history unless asked.
    [Fact]
    public void DeleteSensitive_History_OnlyWhenAsked()
    {
        Directory.CreateDirectory(root);
        File.WriteAllBytes(Path.Combine(root, "Plan.ctxs"), [1]);
        File.WriteAllBytes(Path.Combine(root, "Other.ctxs"), [1]);
        string folder = Path.Combine(root, ".history");
        Directory.CreateDirectory(Path.Combine(folder, "Plan"));
        Directory.CreateDirectory(Path.Combine(folder, "Other"));
        File.WriteAllBytes(Path.Combine(folder, "Plan", "20261029T090000000Z~Plan.ctxs"), [2]);
        File.WriteAllBytes(Path.Combine(folder, "Other", "20261029T090000000Z~Other.ctxs"), [2]);
        NoteStore store = new NoteStore(root);

        Assert.True(store.DeleteSensitive("Other"));
        Assert.True(File.Exists(Path.Combine(folder, "Other", "20261029T090000000Z~Other.ctxs")));

        Assert.True(store.DeleteSensitive("Plan", removeHistory: true));
        Assert.False(Directory.Exists(Path.Combine(folder, "Plan")));
        Assert.True(store.DeleteSensitive("Other", removeHistory: false) is false);
    }

    // 174 AC-14: a top-level dot-file is not listed, and neither is a .md under .history.
    [Fact]
    public void List_LeavesOutDotFilesAndHistory()
    {
        WriteAt("Plan", "p");
        WriteAt(".x", "hidden");
        WriteVersion("Plan", "20261029T090000000Z", "old");
        WriteAt("Plan/Step", "s");
        WriteVersion("Plan/Step", "20261029T090000000Z", "old");
        NoteStore store = new NoteStore(root);

        Assert.Equal(["Plan", "Plan/Step"], store.List().Select(n => n.Name));
        Assert.False(store.TryFind(".x", out _));
    }

    // 174 AC-14: titles like .history and .drafts are refused when creating, renaming and adding a subpage.
    [Theory]
    [InlineData(".history")]
    [InlineData(".drafts")]
    public void DotTitles_AreRefused_Everywhere(string title)
    {
        WriteAt("Plan", "p");
        NoteStore store = new NoteStore(root);

        Assert.Equal("A note title can't start with a dot.", Assert.Throws<ArgumentException>(() => store.Create(title)).Message.Split(" (")[0]);
        Assert.Equal("A note title can't start with a dot.", Assert.Throws<ArgumentException>(() => store.Rename("Plan", title)).Message.Split(" (")[0]);
        Assert.Equal("A note title can't start with a dot.", Assert.Throws<ArgumentException>(() => store.CreateChild("Plan", title)).Message.Split(" (")[0]);
        Assert.Equal(["Plan"], store.List().Select(n => n.Name));
    }

    // 275 ----------------------------------------------------------------------------------------

    private const int HangTimeoutMs = 30_000;

    private NoteInfo BigNote(string name, long length)
    {
        Directory.CreateDirectory(root);
        string path = Path.Combine(root, name + ".md");
        using (FileStream stream = new FileStream(path, FileMode.Create))
        {
            stream.Write("#work\n"u8);
            stream.SetLength(length);
        }

        return new NoteStore(root).List().Single(n => n.Name == name);
    }

    // 275 AC-4: a note of exactly MaxNoteBytes reads; one byte more throws FileTooLargeException.
    [Fact]
    public void Read_AtAndOverMaxNoteBytes()
    {
        NoteStore store = new NoteStore(root);
        string text = store.Read(BigNote("Exact", NoteStore.MaxNoteBytes));
        Assert.Equal(NoteStore.MaxNoteBytes, text.Length);
        Assert.StartsWith("#work\n", text);

        FileTooLargeException ex = Assert.Throws<FileTooLargeException>(() => store.Read(BigNote("Over", NoteStore.MaxNoteBytes + 1)));
        Assert.Equal("Too large.", ex.Message);
        Assert.IsAssignableFrom<IOException>(ex);
    }

    [Fact]
    public void ReadPlainFile_OnlyReadsTheNoteInThisStore()
    {
        NoteStore notes = new(root);
        NoteStore other = new(Path.Combine(parent, "other"));
        NoteInfo local = notes.CreateWithText("2026-10-29", "Local fixture");
        NoteInfo outside = other.CreateWithText("2026-10-29", "Other fixture");

        using JournalDirectory directory = Assert.IsType<JournalDirectory>(JournalDirectory.Bind(notes.Root));
        using FileStream plain = directory.OpenNote(local);
        Assert.Equal("Local fixture", NoteStore.DecodeText(BoundedFile.Read(plain, NoteStore.MaxNoteBytes)));
        Assert.ThrowsAny<IOException>(() => directory.OpenNote(outside));
    }

    // 275 AC-4: a FIFO x.md reads as "" without blocking.
    [Fact(Timeout = HangTimeoutMs)]
    public async Task Read_Fifo_ReturnsEmptyWithoutBlocking()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        Directory.CreateDirectory(root);
        string fifo = Path.Combine(root, "x.md");
        using (System.Diagnostics.Process mkfifo = System.Diagnostics.Process.Start("mkfifo", fifo))
        {
            mkfifo.WaitForExit();
        }

        NoteStore store = new NoteStore(root);
        string text = await Task.Run(() => store.Read(new NoteInfo("x", DateTime.MinValue, fifo)));

        Assert.Equal("", text);
    }

    // 275 AC-8: note symlinks at the top level and in a child folder are not listed or found; regular siblings are.
    [Fact]
    public void List_FileSymlinks_AreLeftOut()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string outside = Path.Combine(parent, "secret.txt");
        File.WriteAllText(outside, "secret");
        WriteAt("Plain", "p");
        WriteAt("Meetings", "m");
        WriteAt("Meetings/y", "y");
        File.CreateSymbolicLink(Path.Combine(root, "Link.md"), outside);
        File.CreateSymbolicLink(Path.Combine(root, "Meetings", "x.md"), outside);
        NoteStore store = new NoteStore(root);

        Assert.Equal(["Meetings", "Meetings/y", "Plain"], store.List().Select(n => n.Name).ToArray());
        Assert.False(store.TryFind("Link", out NoteInfo? link));
        Assert.Null(link);
        Assert.False(store.TryFind("Meetings/x", out NoteInfo? child));
        Assert.Null(child);
    }

    // 275 AC-9: .md and .ctxs files are listed whatever the case of their extension, on every OS.
    [Fact]
    public void List_ExtensionInAnyCase_IsListed()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "Upper.MD"), "u");
        File.WriteAllText(Path.Combine(root, "Parent.md"), "p");
        Directory.CreateDirectory(Path.Combine(root, "Parent"));
        File.WriteAllText(Path.Combine(root, "Parent", "Child.Md"), "c");
        File.WriteAllText(Path.Combine(root, "Secret.CTXS"), "s");
        NoteStore store = new NoteStore(root);

        Assert.Equal(["Parent", "Parent/Child", "Upper"], store.List().Select(n => n.Name).ToArray());
        Assert.Equal(["Secret"], store.ListSensitive().Select(n => n.Name).ToArray());
    }

    // 617 AC-1: a child folder swapped for a link to an outside folder right before the write is refused; nothing is
    // written outside the root, and a child folder the call created is not left behind.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CreateChild_FolderSwappedForLink_ThrowsNoteChanged_NothingOutside(bool folderExists)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        WriteAt("Meetings", "m");
        if (folderExists)
        {
            WriteAt("Meetings/Meeting 1", "one");
        }

        string outside = Outside();
        string away = Path.Combine(parent, "away");
        string folder = Path.Combine(root, "Meetings");
        NoteStore store = new NoteStore(root);
        store.BeforeChildWrite = () =>
        {
            Directory.Move(folder, away);
            Directory.CreateSymbolicLink(folder, outside);
        };

        NoteChangedException error = Assert.Throws<NoteChangedException>(() => store.CreateChild("Meetings", "Meeting 2"));

        Assert.Equal("Meetings", error.Name);
        Assert.Empty(Directory.GetFileSystemEntries(outside));
        Assert.False(File.Exists(Path.Combine(away, "Meeting 2.md")));
        Assert.Equal(folderExists, File.Exists(Path.Combine(away, "Meeting 1.md")));
    }

    // 617 AC-2: the target level folder swapped for a link right before the file move: nothing moves, nothing appears
    // outside the root, and the note (bytes) and its subpages stay.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MoveOrRename_TargetLevelSwappedForLink_ThrowsNoteChanged_NothingMoved(bool move)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        WriteAt("Meetings", "m");
        WriteAt("Meetings/Meeting 1", "one");
        WriteAt("Meetings/Meeting 1/Notes", "notes");
        WriteAt("Archive", "a");
        string outside = Outside();
        string away = Path.Combine(parent, "away");
        // A move goes into Archive/ (created by the move), a rename stays in Meetings/.
        string level = Path.Combine(root, move ? "Archive" : "Meetings");
        NoteStore store = new NoteStore(root);
        store.BeforeFileMove = () =>
        {
            Directory.Move(level, away);
            Directory.CreateSymbolicLink(level, outside);
        };

        NoteChangedException error = Assert.Throws<NoteChangedException>(
            () => move ? store.Move("Meetings/Meeting 1", "Archive") : store.Rename("Meetings/Meeting 1", "Meeting 2"));

        Assert.Equal("Meetings/Meeting 1", error.Name);
        Assert.Empty(Directory.GetFileSystemEntries(outside));
        string meetings = move ? Path.Combine(root, "Meetings") : away;
        Assert.Equal("one", File.ReadAllText(Path.Combine(meetings, "Meeting 1.md")));
        Assert.Equal("notes", File.ReadAllText(Path.Combine(meetings, "Meeting 1", "Notes.md")));
        Assert.False(File.Exists(Path.Combine(meetings, "Meeting 2.md")));
        Assert.False(Directory.Exists(Path.Combine(meetings, "Meeting 2")));
        if (move)
        {
            Assert.Empty(Directory.GetFileSystemEntries(away));
        }
    }

    // 617 AC-2: the note's file swapped for a link right before the move: the link is never moved, nothing appears
    // outside the root and the subpages stay.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MoveOrRename_FileSwappedForLink_ThrowsNoteChanged_NothingMoved(bool move)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        WriteAt("Meetings", "m");
        string note = WriteAt("Meetings/Meeting 1", "one");
        WriteAt("Meetings/Meeting 1/Notes", "notes");
        WriteAt("Archive", "a");
        string outside = Outside();
        string target = Path.Combine(outside, "target.md");
        File.WriteAllText(target, "outside");
        string kept = Path.Combine(parent, "kept.md");
        NoteStore store = new NoteStore(root);
        store.BeforeFileMove = () =>
        {
            File.Move(note, kept);
            File.CreateSymbolicLink(note, target);
        };

        NoteChangedException error = Assert.Throws<NoteChangedException>(
            () => move ? store.Move("Meetings/Meeting 1", "Archive") : store.Rename("Meetings/Meeting 1", "Meeting 2"));

        Assert.Equal("Meetings/Meeting 1", error.Name);
        Assert.Equal(target, Assert.Single(Directory.GetFileSystemEntries(outside)));
        Assert.Equal("outside", File.ReadAllText(target));
        Assert.Equal("one", File.ReadAllText(kept));
        Assert.Equal(target, new FileInfo(note).LinkTarget);
        Assert.Equal("notes", File.ReadAllText(Path.Combine(root, "Meetings", "Meeting 1", "Notes.md")));
        Assert.False(File.Exists(Path.Combine(root, "Meetings", "Meeting 2.md")));
        Assert.False(Directory.Exists(Path.Combine(root, "Archive")));
    }

    // 617 AC-3: the note's child folder swapped for a link right before the folder move: the file goes back.
    [Fact]
    public void Move_ChildFolderSwappedForLink_ThrowsNoteChanged_FileBack()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string note = WriteAt("Meetings", "m");
        WriteAt("Meetings/Meeting 1", "one");
        WriteAt("Archive", "a");
        string outside = Outside();
        string away = Path.Combine(parent, "away");
        string folder = Path.Combine(root, "Meetings");
        NoteStore store = new NoteStore(root);
        store.BeforeFolderMove = () =>
        {
            Directory.Move(folder, away);
            Directory.CreateSymbolicLink(folder, outside);
        };

        NoteChangedException error = Assert.Throws<NoteChangedException>(() => store.Move("Meetings", "Archive"));

        Assert.Equal("Meetings", error.Name);
        Assert.Equal("m", File.ReadAllText(note));
        Assert.False(File.Exists(Path.Combine(root, "Archive", "Meetings.md")));
        Assert.False(Directory.Exists(Path.Combine(root, "Archive")));
        Assert.Empty(Directory.GetFileSystemEntries(outside));
        Assert.Equal("one", File.ReadAllText(Path.Combine(away, "Meeting 1.md")));
    }

    // 617 AC-4: a child folder swapped for a link to an outside folder holding <child>.md right before the deletes:
    // nothing is deleted, also not the outside file.
    [Fact]
    public void Delete_ChildFolderSwappedForLink_ThrowsNoteChanged_OutsideFileStays()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string note = WriteAt("Meetings", "m");
        WriteAt("Meetings/Meeting 1", "one");
        string outside = Outside();
        string outsideFile = Path.Combine(outside, "Meeting 1.md");
        File.WriteAllText(outsideFile, "outside");
        string away = Path.Combine(parent, "away");
        string folder = Path.Combine(root, "Meetings");
        NoteStore store = new NoteStore(root);
        store.BeforeDeleteFiles = () =>
        {
            Directory.Move(folder, away);
            Directory.CreateSymbolicLink(folder, outside);
        };

        NoteChangedException error = Assert.Throws<NoteChangedException>(() => store.Delete("Meetings"));

        Assert.Equal("Meetings", error.Name);
        Assert.Equal("outside", File.ReadAllText(outsideFile));
        Assert.Equal("m", File.ReadAllText(note));
        Assert.Equal("one", File.ReadAllText(Path.Combine(away, "Meeting 1.md")));
    }

    // 617 AC-4 (review round 1): a child folder holding only .attachments swapped for a link after the file deletes:
    // the cleanup never deletes the .attachments behind the link.
    [Fact]
    public void Delete_ChildFolderSwappedBeforeCleanup_OutsideAttachmentsStay()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        WriteAt("Plan", "p");
        string folder = Path.Combine(root, "Plan");
        Directory.CreateDirectory(Path.Combine(folder, ".attachments"));
        File.WriteAllText(Path.Combine(folder, ".attachments", "own.pdf"), "own");
        string outside = Outside();
        string outsideFile = Path.Combine(outside, ".attachments", "x.pdf");
        Directory.CreateDirectory(Path.GetDirectoryName(outsideFile)!);
        File.WriteAllText(outsideFile, "outside");
        string away = Path.Combine(parent, "away");
        NoteStore store = new NoteStore(root);
        store.BeforeDeleteFolders = () =>
        {
            Directory.Move(folder, away);
            Directory.CreateSymbolicLink(folder, outside);
        };

        Assert.True(store.Delete("Plan", removeHistory: false, removeAttachments: true));

        Assert.False(File.Exists(Path.Combine(root, "Plan.md")));
        Assert.Equal("outside", File.ReadAllText(outsideFile));
        Assert.Equal(outside, new DirectoryInfo(folder).LinkTarget);
        Assert.Equal("own", File.ReadAllText(Path.Combine(away, ".attachments", "own.pdf")));
    }

    // 617 AC-6: moving a parent's only subpage away removes the parent's now empty child folder; anything else in it
    // (a stray file, a .history) keeps it.
    [Theory]
    [InlineData(null)]
    [InlineData("notes.txt")]
    [InlineData(".history/Other/1.md")]
    public void Move_LastSubpage_RemovesEmptyOldFolderOnly(string? other)
    {
        WriteAt("Meetings", "m");
        WriteAt("Meetings/Meeting 1", "one");
        string folder = Path.Combine(root, "Meetings");
        if (other is not null)
        {
            string path = Path.Combine([folder, .. other.Split('/')]);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "other");
        }

        NoteStore store = new NoteStore(root);

        NoteInfo? moved = store.Move("Meetings/Meeting 1", null);

        Assert.Equal("Meeting 1", moved!.Name);
        Assert.Equal("one", File.ReadAllText(Path.Combine(root, "Meeting 1.md")));
        Assert.Equal(other is not null, Directory.Exists(folder));
        if (other is not null)
        {
            Assert.Equal("other", File.ReadAllText(Path.Combine([folder, .. other.Split('/')])));
        }

        Assert.True(Directory.Exists(root));
        Assert.Equal(["Meeting 1", "Meetings"], store.List().Select(n => n.Name).ToArray());
    }

    // 617 AC-6: a move of a top-level note never removes the root, and a rename keeps its level.
    [Fact]
    public void Move_TopLevelAndRename_KeepRootAndLevel()
    {
        WriteAt("Plan", "p");
        WriteAt("Archive", "a");
        WriteAt("Meetings", "m");
        WriteAt("Meetings/Meeting 1", "one");
        NoteStore store = new NoteStore(root);

        store.Move("Plan", "Archive");
        store.Move("Archive/Plan", null);
        store.Rename("Meetings/Meeting 1", "Meeting 2");

        Assert.True(Directory.Exists(root));
        Assert.Equal("one", File.ReadAllText(Path.Combine(root, "Meetings", "Meeting 2.md")));
        Assert.False(Directory.Exists(Path.Combine(root, "Archive")));
    }

    // 617 AC-7: one name rule: the exact match first, then the first one ignoring case.
    [Fact]
    public void Match_PrefersExactCase_ThenIgnoringCase()
    {
        string[] names = ["plan", "Plan", "PLAN"];

        Assert.Equal("Plan", NoteStore.Match(names, "Plan", n => n));
        Assert.Equal("plan", NoteStore.Match(names, "plan", n => n));
        Assert.Equal("plan", NoteStore.Match(names, "pLaN", n => n));
        Assert.Null(NoteStore.Match(names, "Other", n => n));
    }

    // 617 AC-7: TryFind, the FindEntry lookups (Rename here) and TryFindSensitive prefer the exact case where the
    // folder can hold both Plan and plan (a case-sensitive file system); the source keeps one rule only.
    [Fact]
    public void Lookups_TwoNotesDifferingInCase_PreferExactCase()
    {
        Assert.DoesNotContain("FindExact", File.ReadAllText(Path.Combine(RepoRoot(), "src", "Context.Core", "NoteStore.cs")));
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "probe"), "p");
        bool caseSensitive = !File.Exists(Path.Combine(root, "PROBE"));
        File.Delete(Path.Combine(root, "probe"));
        if (!caseSensitive)
        {
            return;
        }

        WriteAt("Plan", "upper");
        WriteAt("plan", "lower");
        File.WriteAllText(Path.Combine(root, "Secret.ctxs"), "s1");
        File.WriteAllText(Path.Combine(root, "secret.ctxs"), "s2");
        NoteStore store = new NoteStore(root);

        Assert.True(store.TryFind("plan", out NoteInfo? lower));
        Assert.Equal("plan", lower!.Name);
        Assert.True(store.TryFind("Plan", out NoteInfo? upper));
        Assert.Equal("Plan", upper!.Name);
        Assert.True(store.TryFindSensitive("secret", out NoteInfo? sealedLower));
        Assert.Equal("secret", sealedLower!.Name);
        Assert.True(store.TryFindSensitive("Secret", out NoteInfo? sealedUpper));
        Assert.Equal("Secret", sealedUpper!.Name);
        Assert.Equal("lower", store.Rename("plan", "lower")!.Name);
        Assert.Equal("upper", File.ReadAllText(Path.Combine(root, "Plan.md")));
        Assert.Equal("lower", File.ReadAllText(Path.Combine(root, "lower.md")));
    }

    private const string InvisibleText = "A note title can't contain invisible characters.";

    // Job 897 AC-1/AC-7: a new title with an invisible character is refused with its own message; a joined emoji stays.
    [Fact]
    public void ValidateTitle_InvisibleCharacter_IsRefused()
    {
        Assert.Equal(InvisibleText, NoteStore.ValidateTitle("Anna\u200BSchmidt"));
        Assert.Equal(InvisibleText, NoteStore.ValidateTitle("abc\u202Etxt"));
        Assert.Equal(InvisibleText, NoteStore.ValidateTitle("x\U000E0041"));
        Assert.Equal(InvisibleText, NoteStore.ValidateTitle("x\uD800y"));
        Assert.Null(NoteStore.ValidateTitle("\U0001F469\u200D\U0001F4BB Team"));
        // The control-character check comes first.
        Assert.Equal("A note title can't contain / \\ : or control characters.", NoteStore.ValidateTitle("a\u0007\u200B"));
        // A stored name is only checked like before.
        Assert.Null(NoteStore.ValidateStoredTitle("Anna\u200BSchmidt"));
        Assert.NotNull(NoteStore.ValidateStoredTitle("a/b"));
    }

    // Job 897 AC-7: every create path refuses it; nothing is written.
    [Fact]
    public void Create_InvisibleTitle_Refused()
    {
        NoteStore store = new NoteStore(root);
        store.Create("Parent");

        Assert.Equal(InvisibleText, Assert.Throws<ArgumentException>(() => store.Create("Anna\u200BSchmidt")).Message.Split(" (")[0]);
        Assert.Throws<ArgumentException>(() => store.CreateChild("Parent", "a\u202Eb"));
        Assert.Throws<ArgumentException>(() => store.CreateWithText("a\u200Bb", "x"));
        Assert.Throws<ArgumentException>(() => store.Save("a\u200Bb", [1]));
        Assert.Throws<ArgumentException>(() => store.Rename("Parent", "Par\u200Bent"));
        Assert.Equal(["Parent"], store.List().Select(n => n.Name).ToArray());
    }

    // Job 897 AC-8: notes named with an invisible character before the check still list, open, save, move and get
    // subpages.
    [Theory]
    [InlineData("\u202E")]
    [InlineData("\u200B")]
    public void ExistingInvisibleNames_StillWork(string invisible)
    {
        string top = "Top" + invisible + "Note";
        string sub = "Sub" + invisible + "Page";
        WriteAt(top, "# top\n");
        WriteAt("Parent", "# parent\n");
        WriteAt("Parent/" + sub, "# sub\n");
        NoteStore store = new NoteStore(root);

        Assert.Equal(["Parent", "Parent/" + sub, top], store.List().Select(n => n.Name).ToArray());

        // Opens and saves in place.
        NoteInfo topNote = store.List().Single(n => n.Name == top);
        EditableNote opened = store.ReadForEdit(topNote);
        Assert.Equal("# top\n", opened.Text);
        Assert.Equal(NoteSaveResult.Saved, store.SaveIfUnchanged(opened, "# top\nmore\n", out _));
        (NoteInfo saved, bool replaced) = store.Save(top, "# top\nagain\n"u8.ToArray());
        Assert.True(replaced);
        Assert.Equal(top, saved.Name);
        Assert.Equal("# top\nagain\n", File.ReadAllText(Path.Combine(root, top + ".md")));

        // Gets a subpage, and the subpage moves to the top level and back under the top note.
        NoteInfo child = store.CreateChild("Parent/" + sub, "Child");
        Assert.Equal("Parent/" + sub + "/Child", child.Name);
        Assert.Equal(sub, store.Move("Parent/" + sub, null)!.Name);
        Assert.Equal(top + "/" + sub, store.Move(sub, top)!.Name);
        Assert.Contains(top + "/" + sub + "/Child", store.List().Select(n => n.Name));
    }

    // A folder next to the root, outside it.
    private string Outside()
    {
        string outside = Path.Combine(parent, "outside");
        Directory.CreateDirectory(outside);
        return outside;
    }

    private static string RepoRoot()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Context.slnx")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        Assert.Fail("No folder containing Context.slnx found above " + AppContext.BaseDirectory);
        return "";
    }

    // Job 895 AC-2, AC-6: files with a Windows device name are left out of the note lists, top level and child level.
    [Fact]
    public void List_LeavesOutDeviceNames()
    {
        Directory.CreateDirectory(Path.Combine(root, "Child"));
        string[] devices =
        [
            Path.Combine(root, "con.md"), Path.Combine(root, "NUL.txt.md"), Path.Combine(root, "Child", "lpt1.md"),
            Path.Combine(root, "aux.ctxs"),
        ];
        try
        {
            foreach (string device in devices)
            {
                DeviceFile.Write(device, "device-named");
            }

            File.WriteAllText(Path.Combine(root, "a.md"), "plain");
            File.WriteAllText(Path.Combine(root, "Child.md"), "parent");
            File.WriteAllText(Path.Combine(root, "Child", "b.md"), "child");
            File.WriteAllText(Path.Combine(root, "Plan.ctxs"), "sealed");
            NoteStore store = new NoteStore(root);

            Assert.Equal(["Child", "Child/b", "a"], store.List().Select(n => n.Name).Order(StringComparer.Ordinal));
            Assert.Equal(["Plan"], store.ListSensitive().Select(n => n.Name));
        }
        finally
        {
            foreach (string device in devices)
            {
                DeviceFile.Delete(device);
            }
        }
    }
}
