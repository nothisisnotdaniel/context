using Microsoft.Win32.SafeHandles;
using Xunit.Abstractions;

namespace Context.Tests;

public sealed class JournalDirectoryTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory().FullName;
    private readonly ITestOutputHelper output;

    public JournalDirectoryTests(ITestOutputHelper output)
    {
        this.output = output;
    }

    public void Dispose() => Directory.Delete(root, true);

    [Fact]
    public void SelectedRename_CarriesTheExactHistoryDirectory()
    {
        const string Name = "2026-10-29 Review ";
        NoteStore store = new(root);
        string path = Path.Combine(root, Name + ".md");
        File.WriteAllText(path, "#meeting\r\nFields:: original");
        string folder = NoteHistory.FolderFor(path);
        NoteHistory history = new(store, () => new DateTime(2026, 10, 29, 9, 0, 0, DateTimeKind.Utc));
        string id = Assert.IsType<string>(history.Keep(path, "Original version"u8.ToArray()));
        using JournalDirectory source = Assert.IsType<JournalDirectory>(JournalDirectory.Bind(root));
        NoteInfo note = Assert.Single(source.ListNotes());
        NoteInfo moved = Assert.IsType<NoteInfo>(store.Rename(NoteReference.Bound(note, source), "Renamed"));
        Assert.False(Directory.Exists(folder));
        Assert.Equal("#meeting\r\nFields:: original", File.ReadAllText(moved.Path));
        Assert.True(history.TryRead(moved, id, out byte[]? version));
        Assert.Equal("Original version"u8.ToArray(), version);
        NoteInfo upper = Assert.IsType<NoteInfo>(store.Rename(NoteReference.Bound(moved, source), "RENAMED"));
        Assert.Equal("RENAMED", Path.GetFileName(Assert.Single(Directory.GetDirectories(Path.Combine(root, NoteHistory.FolderName)))));
        Assert.True(history.TryRead(upper, id, out version));
        Assert.Equal("Original version"u8.ToArray(), version);
    }

    [Fact]
    public void CreatedVersion_RollbackKeepsLaterFileAtTheSameName()
    {
        NoteStore store = new(root);
        const string Name = "2026-10-29 Review ";
        string plain = Path.Combine(root, Name + ".md");
        File.WriteAllText(plain, "Fixture");
        NoteHistory history = new(store, () => new DateTime(2026, 10, 29, 9, 0, 0, DateTimeKind.Utc));
        string id = Assert.IsType<string>(history.Keep(plain, "Earlier"u8.ToArray()));
        string path = Path.Combine(NoteHistory.FolderFor(plain), id + "~" + Name + ".ctxs");
        using JournalDirectory directory = Assert.IsType<JournalDirectory>(JournalDirectory.Bind(root));
        using JournalDirectory.CreatedFile copy = directory.WriteSealedCopy(path, "First fixture"u8.ToArray());
        File.Move(path, path + ".old");
        File.WriteAllText(path, "Later fixture");
        copy.Rollback();
        Assert.Equal("Later fixture", File.ReadAllText(path));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void VerifiedDirectory_ListsItsOwnNotesAndKeepsTheSibling(bool changeRoot)
    {
        NoteStore store = new(Path.Combine(root, "notes"));
        store.Create("Meetings");
        store.CreateChild("Meetings", "Selected");
        store.CreateChild("Meetings", "Sibling");
        NoteInfo selected = store.CreateChild("Meetings/Selected", "2026-10-28");
        NoteInfo sibling = store.CreateChild("Meetings/Sibling", "2026-10-29");
        DateTime modified = new(2026, 10, 1, 8, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(selected.Path, modified);
        string target = changeRoot ? store.Root : Path.GetDirectoryName(selected.Path)!;
        NoteStore replacement = new(Path.Combine(root, "replacement"));
        replacement.CreateWithText("2001-01-01", "Other fixture");
        replacement.CreateWithText(selected.Title, "Different file with the same date");
        using JournalDirectory directory = Assert.IsType<JournalDirectory>(JournalDirectory.Bind(store.Root));
        int changes = 0;
        directory.BeforeEnumerate = path =>
        {
            if (path == target)
            {
                Directory.Move(target, Path.Combine(root, "previous"));
                Directory.Move(replacement.Root, target);
                changes++;
            }
        };

        IReadOnlyList<NoteInfo> listed = directory.ListNotes();
        Assert.Equal(1, changes);
        Assert.Equal(modified, Assert.Single(listed, n => n.Name == selected.Name).Modified.ToUniversalTime());
        Assert.Contains(listed, n => n.Name == sibling.Name);
        Assert.DoesNotContain(listed, n => n.Title == "2001-01-01");
    }

    [Fact]
    public void RedirectedMeetingFolder_IsRejectedBeforeOpeningTheNote()
    {
        NoteStore notes = new(root);
        notes.Create("Meetings");
        notes.CreateChild("Meetings", "Series");
        NoteInfo meeting = notes.CreateChild("Meetings/Series", "2026-10-29");
        using JournalDirectory directory = Assert.IsType<JournalDirectory>(JournalDirectory.Bind(root));
        using (FileStream original = directory.OpenNote(meeting))
        {
            Assert.True(original.CanRead);
        }

        string meetings = Path.Combine(root, "Meetings");
        string series = Path.Combine(meetings, "Series");
        string stored = Path.Combine(meetings, "Stored");
        Directory.Move(series, stored);
        Func<SafeFileHandle, FileAttributes>? readDirectoryAttributes = null;
        int directories = 0;
        try
        {
            Directory.CreateSymbolicLink(series, stored);
            Assert.True(File.GetAttributes(series).HasFlag(FileAttributes.ReparsePoint));
            Assert.ThrowsAny<IOException>(() => directory.OpenNote(meeting));
            output.WriteLine("Read-time check used a local directory link.");
        }
        catch (IOException ex) when (OperatingSystem.IsWindows() && (ex.HResult & 0xffff) == 1314)
        {
            // The native directory handles and the leaf are real. Supply the reparse bit on the second parent
            // when the Windows test account cannot create a directory link.
            Directory.Move(stored, series);
            readDirectoryAttributes = handle =>
            {
                FileAttributes type = File.GetAttributes(handle);
                return ++directories == 2 ? type | FileAttributes.ReparsePoint : type;
            };
            output.WriteLine("Windows denied directory-link creation (1314). The fixture supplied the Series handle's reparse bit.");
        }

        Assert.ThrowsAny<IOException>(() => directory.OpenNote(meeting,
            () => throw new InvalidOperationException("The leaf open was reached."), readDirectoryAttributes));
        if (readDirectoryAttributes is not null)
        {
            Assert.Equal(2, directories);
        }
    }

    // 619 AC-1: on Windows the rename follows the checked handle, so an entry swapped in after the identity
    // check is never moved; the checked file still arrives at its name.
    [Fact]
    public void WindowsRename_SwapAfterCheck_MovesOnlyTheCheckedFile()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }
        string path = Path.Combine(root, "Copy.ctxs");
        string aside = Path.Combine(root, "Aside.bin");
        string? swapped = null;
        JournalDirectory.BeforeRenameStep = (leaf, step) =>
        {
            if (swapped is null && step == "rename")
            {
                swapped = leaf;
                File.Move(Path.Combine(root, leaf), aside);
                File.WriteAllBytes(Path.Combine(root, leaf), "Swapped in"u8.ToArray());
            }
        };
        try
        {
            using JournalDirectory directory = Assert.IsType<JournalDirectory>(JournalDirectory.Bind(root));
            using (JournalDirectory.CreatedFile copy = directory.WriteSealedCopy(path, "Checked"u8.ToArray()))
            {
                Assert.NotNull(copy);
            }
        }
        finally
        {
            JournalDirectory.BeforeRenameStep = null;
        }

        Assert.NotNull(swapped);
        Assert.Equal("Checked"u8.ToArray(), File.ReadAllBytes(path));
        Assert.Equal("Swapped in"u8.ToArray(), File.ReadAllBytes(Path.Combine(root, swapped)));
        Assert.False(File.Exists(aside));
    }

    // 619 AC-2: on Windows an entry replaced before it is opened fails the identity check; nothing is renamed.
    [Fact]
    public void WindowsRename_ReplacedBeforeOpen_RefusesAndLeavesTheReplacement()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }
        string path = Path.Combine(root, "Copy.ctxs");
        string aside = Path.Combine(root, "Aside.bin");
        string? replaced = null;
        JournalDirectory.BeforeRenameStep = (leaf, step) =>
        {
            if (replaced is null && step == "open")
            {
                replaced = leaf;
                File.Move(Path.Combine(root, leaf), aside);
                File.WriteAllBytes(Path.Combine(root, leaf), "Replacement"u8.ToArray());
            }
        };
        try
        {
            using JournalDirectory directory = Assert.IsType<JournalDirectory>(JournalDirectory.Bind(root));
            Assert.Throws<IOException>(() => directory.WriteSealedCopy(path, "Checked"u8.ToArray()));
        }
        finally
        {
            JournalDirectory.BeforeRenameStep = null;
        }

        Assert.NotNull(replaced);
        Assert.Equal("Replacement"u8.ToArray(), File.ReadAllBytes(Path.Combine(root, replaced)));
        Assert.False(File.Exists(path));
        Assert.Equal(new[] { "Aside.bin", replaced }.Order(StringComparer.Ordinal),
            Directory.GetFileSystemEntries(root).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    // 619 AC-3: on Windows the handle rename never replaces an existing name, and the temp file is removed.
    [Fact]
    public void WindowsRename_ExistingName_ThrowsAndKeepsTheFile()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }
        string path = Path.Combine(root, "Copy.ctxs");
        File.WriteAllBytes(path, "Existing"u8.ToArray());
        using (JournalDirectory directory = Assert.IsType<JournalDirectory>(JournalDirectory.Bind(root)))
        {
            Assert.Throws<IOException>(() => directory.WriteSealedCopy(path, "Checked"u8.ToArray()));
        }

        Assert.Equal("Existing"u8.ToArray(), File.ReadAllBytes(path));
        Assert.Equal(["Copy.ctxs"], Directory.GetFileSystemEntries(root).Select(Path.GetFileName));
    }

    // Job 895 AC-2, AC-6: the folder listing leaves out a calendar file with a Windows device name.
    [Fact]
    public void ReadCalendars_LeavesOutDeviceNames()
    {
        string device = Path.Combine(root, "con.ics");
        try
        {
            DeviceFile.Write(device, "BEGIN:VCALENDAR\r\nEND:VCALENDAR\r\n");
            File.WriteAllText(Path.Combine(root, "a.ics"), "BEGIN:VCALENDAR\r\nEND:VCALENDAR\r\n");

            using JournalDirectory directory = Assert.IsType<JournalDirectory>(JournalDirectory.Bind(root));

            Assert.Equal(["a.ics"], directory.ReadCalendars().Select(c => c.Name));
        }
        finally
        {
            DeviceFile.Delete(device);
        }
    }
}
