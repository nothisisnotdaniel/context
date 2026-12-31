using System.Text;

namespace Context.Tests;

public sealed class JournalEditorIntegrityTests : IDisposable
{
    private const string Name = "2026-10-29";
    private const string Body = "# 2026-10-29\r\nowner:: Example\r\n![photo](.attachments/photo.png)\n";
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);
    private readonly DesktopFixture data = new();
    private readonly DesktopFixture other = new();

    public void Dispose()
    {
        other.Dispose();
        data.Dispose();
    }

    // An editor bound to a verified note directory: it keeps its own handle and reads the selected file through it.
    private sealed class BoundNote : IDisposable
    {
        private readonly NoteInfo note;
        private readonly JournalDirectory? source;
        private JournalDirectory? directory;

        internal BoundNote(NoteInfo note, JournalDirectory? source)
        {
            this.note = note;
            this.source = source;
        }

        internal NoteReference Target => NoteReference.Bound(note, directory ?? throw new IOException("Note folder unavailable."));

        internal Task<bool> Bind() => Task.Run(() =>
        {
            try
            {
                directory = source?.Retain(note);
                return Target.Matches(note);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        });

        internal BoundNote Relocated(NoteInfo moved) => new(moved, directory);

        internal Task<EditableNote?> ReadForEdit() => Task.Run(() =>
        {
            try
            {
                return NoteStore.ReadSelectedForEdit(note, Target);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        });

        public void Dispose() => directory?.Dispose();
    }

    private static byte[] Image(byte marker) => [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a, marker];

    private static (NoteInfo Note, string Version) Prepare(DesktopFixture fixture, string body, string version, byte image,
        string extension = ".md")
    {
        NoteStore store = new(fixture.Root);
        Directory.CreateDirectory(store.Root);
        File.WriteAllBytes(Path.Combine(store.Root, Name + extension), [0xef, 0xbb, 0xbf, .. Encoding.UTF8.GetBytes(body)]);
        NoteInfo note = Assert.Single(store.List(), n => n.Name == Name);
        store.Create("Destination");
        store.CreateChild("Destination", "Existing");
        Assert.Equal(AttachmentAddKind.Added, new NoteAttachments(store).Add(note.Reference, "photo.png", Image(image)).Kind);
        NoteHistory history = new(store, () => fixture.UtcNow);
        return (note, Assert.IsType<string>(history.Keep(note.Path, Encoding.UTF8.GetBytes(version))));
    }

    private static string VersionPath(NoteInfo note, string id) => Path.Combine(NoteHistory.FolderFor(note.Path), id + ".md");

    [Theory]
    [InlineData("absent")]
    [InlineData("occupied destination")]
    [InlineData("unreadable source")]
    public async Task MoveWithMissingRelativeImage_PreservesTheNoteVersionAndImageOwnership(string imageState)
    {
        NoteStore store = new(data.Root);
        NoteInfo note = store.Create(Name);
        store.Create("Destination");
        NoteInfo neighbor = store.CreateChild("Destination", "Neighbor", "owner:: Neighbor");
        const string Current = "owner:: Zoë\r\n![photo](.attachments/photo.png)\n";
        const string Previous = "owner:: 前\n![old](.attachments/photo.png)\r\n";
        byte[] body = [.. Encoding.Unicode.Preamble, .. Encoding.Unicode.GetBytes(Current)];
        byte[] kept = [.. Encoding.BigEndianUnicode.Preamble, .. Encoding.BigEndianUnicode.GetBytes(Previous)];
        File.WriteAllBytes(note.Path, body);
        string id = Assert.IsType<string>(new NoteHistory(store, () => data.UtcNow).Keep(note.Path, kept));
        NoteAttachments images = new(store);
        if (imageState == "occupied destination")
        {
            images.Add(neighbor.Reference, "photo.png", Image(8));
        }
        if (imageState == "unreadable source")
        {
            images.Add(note.Reference, "photo.png", Image(3));
        }
        await data.RefreshAsync().WaitAsync(Wait);
        EditableNote opened = Assert.IsType<EditableNote>(await data.State!.ReadForEdit(Name).WaitAsync(Wait));
        Assert.Null(opened.Target.Source);
        using JournalDirectory directory = Assert.IsType<JournalDirectory>(JournalDirectory.Bind(data.Root));
        directory.EntryAvailable = path => path != Path.Combine(NoteAttachments.Folder(note), "photo.png");
        NoteReference target = imageState == "unreadable source" ? NoteReference.Bound(note, directory) : opened.Target;
        ActionResult result = await data.Actions!.MoveNote(target, "Destination").WaitAsync(Wait);
        if (imageState != "absent")
        {
            Assert.Equal(ActionKind.Failed, result.Kind);
            Assert.Equal(body, File.ReadAllBytes(note.Path));
            Assert.Equal(kept, File.ReadAllBytes(VersionPath(note, id)));
            Assert.Equal(imageState == "unreadable source" ? Image(3) : Image(8),
                images.TryResolve(imageState == "unreadable source" ? note.Reference : neighbor.Reference, ".attachments/photo.png")?.Bytes);
            Assert.False(File.Exists(Path.Combine(data.Root, "Destination", Name + ".md")));
            return;
        }
        Assert.Equal(ActionKind.Done, result.Kind);
        NoteInfo moved = Assert.IsType<NoteInfo>(result.RelocatedNote);
        Assert.Equal(body, File.ReadAllBytes(moved.Path));
        Assert.Equal(kept, File.ReadAllBytes(VersionPath(moved, id)));
        Assert.False(File.Exists(note.Path));
        EditableNote reopened = Assert.IsType<EditableNote>(await data.State.ReadForEdit(moved.Name).WaitAsync(Wait));
        Assert.Equal(Current.Replace("\r\n", "\n", StringComparison.Ordinal), reopened.Text);
        Assert.False(File.Exists(Path.Combine(NoteAttachments.Folder(moved), "photo.png")));
        Assert.Null(images.TryResolve(reopened.Target, ".attachments/photo.png"));
        Assert.Equal(ActionKind.Done, (await data.Actions.RestoreVersion(moved.Name, id, reopened, new Confirmation()).WaitAsync(Wait)).Kind);
        Assert.Equal(kept, File.ReadAllBytes(moved.Path));
        Assert.Null(images.TryResolve(reopened.Target, ".attachments/photo.png"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NestedMove_OpensTheExactNoteAndVersionAfterPruningTheSourceFolders(bool changeTimeOnly)
    {
        NoteStore store = new(data.Root);
        store.Create("Meetings");
        store.CreateChild("Meetings", "Series");
        store.CreateChild("Meetings/Series", "Archive");
        NoteInfo note = store.CreateChild("Meetings/Series", Name);
        File.WriteAllText(note.Path, Body);
        new NoteAttachments(store).Add(note.Reference, "photo.png", Image(3));
        byte[] original = File.ReadAllBytes(note.Path);
        const string Earlier = "owner:: 前\r\n![photo](.attachments/photo.png)\n";
        byte[] kept = [.. Encoding.Unicode.Preamble, .. Encoding.Unicode.GetBytes(Earlier)];
        string id = Assert.IsType<string>(new NoteHistory(store, () => data.UtcNow).Keep(note.Path, kept));
        await data.RefreshAsync().WaitAsync(Wait);
        using JournalDirectory directory = Assert.IsType<JournalDirectory>(JournalDirectory.Bind(data.Root));
        string images = NoteAttachments.Folder(note);
        bool clockAdvanced = false;
        if (changeTimeOnly)
        {
            directory.FolderChangeTime = handle =>
            {
                if (Path.GetFileName(JournalDirectory.CheckedPath(handle, true)) == "Series" && !Directory.Exists(images))
                {
                    clockAdvanced = true;
                    return 2;
                }
                return 1;
            };
        }
        using BoundNote link = new(note, directory);
        Assert.True(await link.Bind().WaitAsync(Wait));
        EditableNote opened = Assert.IsType<EditableNote>(await link.ReadForEdit().WaitAsync(Wait));
        ActionResult result = await data.Actions!.MoveNote(link.Target, "Meetings/Series/Archive").WaitAsync(Wait);
        Assert.Equal(ActionKind.Done, result.Kind);
        NoteInfo moved = Assert.IsType<NoteInfo>(result.RelocatedNote);
        Assert.False(Directory.Exists(images));
        Assert.False(Directory.Exists(Path.GetDirectoryName(NoteHistory.FolderFor(note.Path))));
        using BoundNote relocated = link.Relocated(moved);
        Assert.True(await relocated.Bind().WaitAsync(Wait));
        Assert.Equal(changeTimeOnly, clockAdvanced);
        EditableNote current = Assert.IsType<EditableNote>(await relocated.ReadForEdit().WaitAsync(Wait));
        Assert.Equal("Meetings/Series/Archive/" + Name, current.Name);
        Assert.Equal(opened.Text, current.Text);
        Assert.Equal(original, File.ReadAllBytes(moved.Path));
        Assert.Equal(kept, File.ReadAllBytes(VersionPath(moved, id)));
        Assert.Equal(id, Assert.Single((await data.State!.History(relocated.Target).WaitAsync(Wait)).Versions).Id);
        Assert.Equal(ActionKind.Done, (await data.Actions.RestoreVersion(moved.Name, id, current, new Confirmation()).WaitAsync(Wait)).Kind);
        Assert.Equal(kept, File.ReadAllBytes(moved.Path));
        await AssertSharedImage(relocated.Target, "moved-meeting.html", 3, 8);
        EditableNote restored = Assert.IsType<EditableNote>(await relocated.ReadForEdit().WaitAsync(Wait));
        Assert.Equal(ActionKind.Done, (await data.Actions.SaveNote(restored, "owner:: Retried").WaitAsync(Wait)).Kind);
        Assert.Equal("owner:: Retried", (await relocated.ReadForEdit().WaitAsync(Wait))?.Text);
    }

    [Fact]
    public async Task SaveRollback_FinalEditorReadRefusalReportsTheReadableOriginalAndKeptVersion()
    {
        NoteStore store = new(data.Root);
        store.Create("Meetings");
        store.CreateChild("Meetings", "Series");
        NoteInfo note = store.CreateChild("Meetings/Series", Name);
        byte[] original = [.. Encoding.Unicode.Preamble, .. Encoding.Unicode.GetBytes(Body)];
        File.WriteAllBytes(note.Path, original);
        byte[] kept = "owner:: Earlier\r\n"u8.ToArray();
        string id = Assert.IsType<string>(new NoteHistory(store, () => data.UtcNow).Keep(note.Path, kept));
        await data.RefreshAsync().WaitAsync(Wait);
        using JournalDirectory directory = Assert.IsType<JournalDirectory>(JournalDirectory.Bind(data.Root));
        using BoundNote link = new(note, directory);
        Assert.True(await link.Bind().WaitAsync(Wait));
        EditableNote opened = Assert.IsType<EditableNote>(await link.ReadForEdit().WaitAsync(Wait));
        JournalDirectory editor = Assert.IsType<JournalDirectory>(link.Target.Source);
        bool retiring = false, finalEditorRead = false;
        editor.RemovalAvailable = path =>
        {
            retiring |= path == note.Path;
            return path != note.Path;
        };
        // Traversal of the selected note's editor parent follows the transaction's own storage checks.
        editor.FolderOpened = _ => finalEditorRead |= retiring;
        editor.EntryAvailable = path => !finalEditorRead || path != note.Path;
        ActionResult failed = await data.Actions!.SaveNote(opened, "owner:: Updated").WaitAsync(Wait);
        Assert.True(finalEditorRead);
        Assert.Equal(ActionKind.Failed, failed.Kind);
        Assert.Null(await link.ReadForEdit().WaitAsync(Wait));
        string copy = Assert.Single(failed.RecoveryFiles, p => File.ReadAllBytes(p).SequenceEqual(original));
        Assert.NotEqual(Path.GetFileName(note.Path), Path.GetFileName(copy));
        Assert.Contains(copy, failed.Text);
        Assert.Contains(failed.RecoveryFiles, p => Path.GetFileName(p) == id + ".md" && File.ReadAllBytes(p).SequenceEqual(kept));
        Assert.Equal(original, File.ReadAllBytes(note.Path));
        Assert.Equal(kept, File.ReadAllBytes(VersionPath(note, id)));
    }

    [Theory]
    [InlineData("save")]
    [InlineData("rename")]
    [InlineData("move-source")]
    [InlineData("move-destination")]
    [InlineData("move-published")]
    public async Task ChangedBindingDuringPublication_PreservesBothNotesHistoriesAndImages(string operation)
    {
        (NoteInfo note, string id) = Prepare(data, Body, "Earlier selected", 1);
        (NoteInfo second, string otherId) = Prepare(other, "Independent note", "Independent history", 2);
        await data.RefreshAsync().WaitAsync(Wait);
        using JournalDirectory directory = Assert.IsType<JournalDirectory>(JournalDirectory.Bind(data.Root));
        string destination = Path.Combine(data.Root, "Destination");
        string activeStore = data.Root;
        directory.EntryAvailable = path => activeStore == data.Root
            || (operation is "move-destination" or "move-published" ? path != destination : path != note.Path);
        using BoundNote link = new(note, directory);
        Assert.True(await link.Bind().WaitAsync(Wait));
        EditableNote opened = Assert.IsType<EditableNote>(await link.ReadForEdit().WaitAsync(Wait));
        byte[] before = File.ReadAllBytes(note.Path);
        if (operation == "move-published")
        {
            data.Actions!.Attachments.BeforeMoveStep = step =>
            {
                if (step == "rewrite")
                {
                    activeStore = other.Root;
                }
            };
        }
        else
        {
            data.Notes!.BeforeEditPublish = () => activeStore = other.Root;
        }
        ActionResult result = operation switch
        {
            "save" => await data.Actions!.SaveNote(opened, "changed").WaitAsync(Wait),
            "rename" => await data.Actions!.RenameNote(link.Target, "Renamed", new Confirmation()).WaitAsync(Wait),
            _ => await data.Actions!.MoveNote(link.Target, "Destination").WaitAsync(Wait),
        };
        Assert.Equal(other.Root, activeStore);
        Assert.NotEqual(ActionKind.Done, result.Kind);
        Assert.Equal(before, File.ReadAllBytes(note.Path));
        Assert.Equal("Earlier selected", File.ReadAllText(VersionPath(note, id)));
        Assert.Single(Directory.GetFiles(NoteHistory.FolderFor(note.Path)));
        Assert.Equal("Independent note", File.ReadAllText(second.Path));
        Assert.Equal("Independent history", File.ReadAllText(VersionPath(second, otherId)));
        Assert.Single(Directory.GetFiles(NoteHistory.FolderFor(second.Path)));
        foreach (DesktopFixture store in new[] { data, other })
        {
            Assert.False(File.Exists(Path.Combine(store.Root, "Renamed.md")));
            Assert.False(File.Exists(Path.Combine(store.Root, "Destination", Name + ".md")));
            Assert.False(Directory.Exists(Path.Combine(store.Root, ".history", "Renamed")));
            Assert.False(Directory.Exists(Path.Combine(store.Root, "Destination", ".history", Name)));
            Assert.False(Directory.Exists(Path.Combine(store.Root, "Destination", ".attachments")));
            Assert.Equal(Image(store == data ? (byte)1 : (byte)2), File.ReadAllBytes(Path.Combine(store.Root, ".attachments", "photo.png")));
        }
    }

    [Fact]
    public async Task SaveThenMove_PreservesFieldsLineEndingsVersionsAndAttachmentClash()
    {
        string earlierBody = Body.Replace("photo.png)\n", "earlier.png)\r\nstatus:: Ready\n", StringComparison.Ordinal);
        (NoteInfo note, string id) = Prepare(data, earlierBody, "Earliest", 3);
        await data.RefreshAsync().WaitAsync(Wait);
        Assert.Equal(AttachmentAddKind.Added, data.Actions!.Attachments.Add(note.Reference, "earlier.png", Image(9)).Kind);
        using JournalDirectory directory = Assert.IsType<JournalDirectory>(JournalDirectory.Bind(data.Root));
        using BoundNote link = new(note, directory);
        Assert.True(await link.Bind().WaitAsync(Wait));
        EditableNote opened = Assert.IsType<EditableNote>(await link.ReadForEdit().WaitAsync(Wait));
        string edited = opened.Text.Replace("Example", "Edited", StringComparison.Ordinal).Replace("earlier.png)", "photo.png)", StringComparison.Ordinal);
        ActionResult saved = await data.Actions.SaveNote(opened, edited).WaitAsync(Wait);
        Assert.Equal(ActionKind.Done, saved.Kind);
        Assert.Equal(AttachmentAddKind.Added, new NoteAttachments(data.Notes!).Add("Destination/Existing", "photo.png", Image(4)).Kind);
        ActionResult move = await data.Actions.MoveNote(link.Target, "Destination").WaitAsync(Wait);
        Assert.Equal(ActionKind.Done, move.Kind);
        NoteInfo moved = Assert.IsType<NoteInfo>(move.RelocatedNote);
        string expected = earlierBody.Replace("Example", "Edited", StringComparison.Ordinal).Replace("earlier.png)", "photo-2.png)", StringComparison.Ordinal);
        byte[] bytes = [0xef, 0xbb, 0xbf, .. Encoding.UTF8.GetBytes(expected)];
        Assert.Equal(bytes, File.ReadAllBytes(moved.Path));
        Assert.Equal("Earliest", File.ReadAllText(VersionPath(moved, id)));
        NoteVersion latest = data.State!.HistoryStore.Versions(moved).First();
        byte[] earlierBytes = [0xef, 0xbb, 0xbf, .. Encoding.UTF8.GetBytes(earlierBody)];
        Assert.Equal(earlierBytes, File.ReadAllBytes(VersionPath(moved, latest.Id)));
        Assert.False(File.Exists(note.Path));
        string assets = Path.Combine(data.Root, "Destination", ".attachments");
        Assert.Equal(Image(4), File.ReadAllBytes(Path.Combine(assets, "photo.png")));
        Assert.Equal(Image(3), File.ReadAllBytes(Path.Combine(assets, "photo-2.png")));
        Assert.False(File.Exists(Path.Combine(data.Root, ".attachments", "photo.png")));
        using BoundNote relocated = link.Relocated(moved);
        Assert.True(await relocated.Bind().WaitAsync(Wait));
        EditableNote current = Assert.IsType<EditableNote>(await relocated.ReadForEdit().WaitAsync(Wait));
        Assert.Equal(expected.Replace("\r\n", "\n", StringComparison.Ordinal), current.Text);
        await AssertSharedImage(relocated.Target, "moved.html", 3, 4);
        Assert.Equal(ActionKind.Done,
            (await data.Actions.RestoreVersion(moved.Name, latest.Id, current, new Confirmation()).WaitAsync(Wait)).Kind);
        await AssertSharedImage(relocated.Target, "restored.html", 9, 4);
        Assert.Equal(Image(4), File.ReadAllBytes(Path.Combine(assets, "photo.png")));
    }

    private async Task AssertSharedImage(NoteReference target, string output, byte expected, byte otherImage)
    {
        string path = data.Outside(output);
        Assert.Equal(ActionKind.Done, (await data.Actions!.ShareNote(target, path, false).WaitAsync(Wait)).Kind);
        string html = File.ReadAllText(path);
        Assert.Contains(Convert.ToBase64String(Image(expected)), html);
        Assert.DoesNotContain(Convert.ToBase64String(Image(otherImage)), html);
    }

    [Theory]
    [InlineData("save", "note")]
    [InlineData("save", "existing version")]
    [InlineData("save", "new version")]
    [InlineData("save", "new image")]
    [InlineData("save", "image")]
    [InlineData("rename", "version")]
    [InlineData("rename", "image")]
    [InlineData("move", "note")]
    [InlineData("move", "version")]
    [InlineData("move", "image")]
    public async Task PublicationUnavailableAtLastRemoval_SameEditorRecoversFieldsHistoryAndImage(string action, string file)
    {
        (NoteInfo note, string id) = Prepare(data, Body, "Earlier selected", 3);
        await data.RefreshAsync().WaitAsync(Wait);
        data.Actions!.Attachments.Add("Destination/Existing", "photo.png", Image(4));
        if (file == "new image")
        {
            data.Actions.Attachments.Add(note.Reference, "new.png", Image(8));
        }
        using JournalDirectory directory = Assert.IsType<JournalDirectory>(JournalDirectory.Bind(data.Root));
        string destination = action switch
        {
            "save" => note.Path,
            "rename" => Path.Combine(data.Root, "Renamed.md"),
            _ => Path.Combine(data.Root, "Destination", Name + ".md"),
        };
        string affected = file switch
        {
            "note" => destination,
            "new image" => Path.Combine(NoteAttachments.Folder(note), "new.png"),
            "image" => Path.Combine(Path.GetDirectoryName(destination)!, ".attachments", action == "move" ? "photo-2.png" : "photo.png"),
            _ => Path.Combine(NoteHistory.FolderFor(destination), (file == "new version" ? id + "-1" : id) + ".md"),
        };
        bool retiring = false, readRefused = false;
        directory.RemovalAvailable = path =>
        {
            retiring |= path == note.Path;
            return true;
        };
        directory.EntryAvailable = path =>
        {
            if (retiring && (!readRefused || file == "new image") && path == affected)
            {
                readRefused = true;
                return false;
            }
            return true;
        };
        using BoundNote link = new(note, directory);
        Assert.True(await link.Bind().WaitAsync(Wait));
        EditableNote opened = Assert.IsType<EditableNote>(await link.ReadForEdit().WaitAsync(Wait));
        SortedDictionary<string, string> before = Files();
        ActionResult result = action switch
        {
            "save" => await data.Actions.SaveNote(opened, file == "new image" ? "![new](.attachments/new.png)" : "owner:: Edited").WaitAsync(Wait),
            "rename" => await data.Actions.RenameNote(link.Target, "Renamed", new Confirmation()).WaitAsync(Wait),
            _ => await data.Actions.MoveNote(link.Target, "Destination").WaitAsync(Wait),
        };
        Assert.True(readRefused);
        Assert.NotEqual(ActionKind.Done, result.Kind);
        Assert.Equal(before, Files());
        Assert.Equal(opened.Text, (await link.ReadForEdit().WaitAsync(Wait))?.Text);
        Assert.Equal(id, Assert.Single((await data.State!.History(link.Target).WaitAsync(Wait)).Versions).Id);
        Assert.Equal("Earlier selected", await data.State.ReadVersion(link.Target, id).WaitAsync(Wait));
        await AssertSharedImage(link.Target, "original.html", 3, 4);
        Assert.Equal(ActionKind.Done, (await data.Actions.SaveNote(opened, "owner:: Recovered").WaitAsync(Wait)).Kind);
        Assert.Equal("owner:: Recovered", (await link.ReadForEdit().WaitAsync(Wait))?.Text);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SustainedOriginalReadRefusal_ReportsAnIndependentReadableCopy(bool refuseVersion)
    {
        (NoteInfo note, string id) = Prepare(data, Body, "owner:: Earlier", 3);
        await data.RefreshAsync().WaitAsync(Wait);
        using JournalDirectory directory = Assert.IsType<JournalDirectory>(JournalDirectory.Bind(data.Root));
        string refused = refuseVersion ? VersionPath(note, id) : Path.Combine(NoteAttachments.Folder(note), "photo.png");
        bool retiring = false;
        directory.RemovalAvailable = path => { retiring |= path == note.Path; return true; };
        directory.EntryAvailable = path => !retiring || path != refused;
        using BoundNote link = new(note, directory);
        Assert.True(await link.Bind().WaitAsync(Wait));
        EditableNote opened = Assert.IsType<EditableNote>(await link.ReadForEdit().WaitAsync(Wait));
        ActionResult result = await data.Actions!.SaveNote(opened, "owner:: Edited").WaitAsync(Wait);
        Assert.True(retiring);
        Assert.Equal(ActionKind.Failed, result.Kind);
        string recovery = Assert.Single(Directory.GetFiles(Path.GetDirectoryName(refused)!, ".*.tmp"));
        Assert.Contains("Recovery is incomplete", result.Text);
        Assert.Contains(recovery, result.Text);
        Assert.DoesNotContain(refused, result.Text);
        Assert.Equal(refuseVersion ? "owner:: Earlier"u8.ToArray() : Image(3), File.ReadAllBytes(recovery));
        Assert.Equal(opened.Text, (await link.ReadForEdit().WaitAsync(Wait))?.Text);
        if (refuseVersion)
        {
            Assert.Null(await data.State!.ReadVersion(link.Target, id).WaitAsync(Wait));
            await AssertSharedImage(link.Target, "recovered.html", 3, 4);
        }
        Assert.IsType<JournalDirectory>(link.Target.Source).EntryAvailable = null;
        Assert.Equal("owner:: Earlier", await data.State!.ReadVersion(link.Target, id).WaitAsync(Wait));
        Assert.Equal(ActionKind.Done, (await data.Actions.SaveNote(opened, "owner:: Verified").WaitAsync(Wait)).Kind);
    }

    [Theory]
    [InlineData("rename", "version")]
    [InlineData("rename", "historical image")]
    [InlineData("move", "image")]
    [InlineData("move", "version")]
    public async Task DescendantUnavailableAtRetirement_RecoversBothEditorsAndTheirHistory(string action, string member)
    {
        (NoteInfo parent, string first) = Prepare(data, Body, "owner:: Earlier parent", 3);
        NoteStore store = new(data.Root);
        NoteInfo child = store.CreateChild(Name, "Child", "owner:: Current child\n![figure](.attachments/child.png)");
        NoteAttachments assets = new(store);
        assets.Add(child.Reference, "child.png", Image(5));
        assets.Add(child.Reference, "previous.png", Image(6));
        string prior = "owner:: Earlier child\n![prior](.attachments/previous.png)";
        string id = Assert.IsType<string>(new NoteHistory(store, () => data.UtcNow).Keep(child.Path, Encoding.UTF8.GetBytes(prior)));
        await data.RefreshAsync().WaitAsync(Wait);
        using JournalDirectory directory = Assert.IsType<JournalDirectory>(JournalDirectory.Bind(data.Root));
        string tree = action == "move" ? Path.Combine(data.Root, "Destination", Name) : Path.Combine(data.Root, "Renamed");
        string refused = member == "version" ? Path.Combine(tree, ".history", "Child", id + ".md")
            : Path.Combine(tree, ".attachments", member == "image" ? "child.png" : "previous.png");
        bool retiring = false, readRefused = false;
        directory.RemovalAvailable = path => { retiring |= path == parent.Path; return true; };
        directory.EntryAvailable = path =>
        {
            if (retiring && path == refused)
            {
                readRefused = true;
                return false;
            }
            return true;
        };
        using BoundNote link = new(parent, directory);
        Assert.True(await link.Bind().WaitAsync(Wait));
        EditableNote opened = Assert.IsType<EditableNote>(await link.ReadForEdit().WaitAsync(Wait));
        SortedDictionary<string, string> before = Files();
        ActionResult result = action == "move" ? await data.Actions!.MoveNote(link.Target, "Destination").WaitAsync(Wait)
            : await data.Actions!.RenameNote(link.Target, "Renamed", new Confirmation()).WaitAsync(Wait);
        Assert.True(readRefused);
        Assert.Equal(ActionKind.Failed, result.Kind);
        Assert.Equal(before, Files());
        Assert.Equal(opened.Text, (await link.ReadForEdit().WaitAsync(Wait))?.Text);
        Assert.Equal("owner:: Earlier parent", await data.State!.ReadVersion(link.Target, first).WaitAsync(Wait));
        EditableNote restored = Assert.IsType<EditableNote>(await data.State.ReadForEdit(child.Name).WaitAsync(Wait));
        Assert.Contains("owner:: Current child", restored.Text);
        Assert.Equal(prior, await data.State.ReadVersion(restored.Target, id).WaitAsync(Wait));
        await AssertSharedImage(restored.Target, "child.html", 5, 6);
        Assert.Equal(ActionKind.Done, (await data.Actions.RestoreVersion(child.Name, id, restored, new Confirmation()).WaitAsync(Wait)).Kind);
        await AssertSharedImage(restored.Target, "earlier-child.html", 6, 5);
        Assert.Equal(ActionKind.Done, (await data.Actions.SaveNote(opened, "owner:: Recovered").WaitAsync(Wait)).Kind);
    }

    [Fact]
    public async Task RestoredFileWithOnlyChangeTime_RemainsBoundToTheOpenEditor()
    {
        (NoteInfo note, string id) = Prepare(data, Body, "Earlier selected", 1);
        await data.RefreshAsync().WaitAsync(Wait);
        using JournalDirectory directory = Assert.IsType<JournalDirectory>(JournalDirectory.Bind(data.Root));
        long revision = 1;
        directory.FileChangeTime = _ => revision;
        directory.RemovalAvailable = path =>
        {
            if (path == note.Path && revision == 1)
            {
                revision = 2;
                return false;
            }
            return true;
        };
        using BoundNote link = new(note, directory);
        Assert.True(await link.Bind().WaitAsync(Wait));
        EditableNote opened = Assert.IsType<EditableNote>(await link.ReadForEdit().WaitAsync(Wait));
        Assert.NotEqual(ActionKind.Done, (await data.Actions!.RenameNote(link.Target, "Renamed", new Confirmation()).WaitAsync(Wait)).Kind);
        Assert.Equal(2, revision);
        Assert.Equal(opened.Text, (await link.ReadForEdit().WaitAsync(Wait))?.Text);
        Assert.Equal("Earlier selected", await data.State!.ReadVersion(link.Target, id).WaitAsync(Wait));
        Assert.Equal(ActionKind.Done, (await data.Actions.SaveNote(opened, "owner:: Updated").WaitAsync(Wait)).Kind);
        Assert.Equal("owner:: Updated", (await link.ReadForEdit().WaitAsync(Wait))?.Text);
    }

    [Fact]
    public async Task FirstNestedSave_RollbackBindsTheEditorAfterRemovingNewHistoryFolders()
    {
        NoteStore store = new(data.Root);
        store.Create("Meetings");
        NoteInfo note = store.CreateChild("Meetings", Name, "owner:: Original");
        await data.RefreshAsync().WaitAsync(Wait);
        using JournalDirectory directory = Assert.IsType<JournalDirectory>(JournalDirectory.Bind(data.Root));
        string history = Path.GetDirectoryName(NoteHistory.FolderFor(note.Path))!;
        bool created = false;
        directory.FolderChangeTime = _ =>
        {
            if (Directory.Exists(history))
            {
                created = true;
                return 2;
            }
            return created ? 3 : 1;
        };
        bool refuse = true;
        directory.RemovalAvailable = path => path != note.Path || !refuse;
        using BoundNote link = new(note, directory);
        Assert.True(await link.Bind().WaitAsync(Wait));
        EditableNote opened = Assert.IsType<EditableNote>(await link.ReadForEdit().WaitAsync(Wait));
        ActionResult result = await data.Actions!.SaveNote(opened, "owner:: Changed").WaitAsync(Wait);
        Assert.Equal(ActionKind.Failed, result.Kind);
        Assert.False(result.HasRecoveryDetails);
        Assert.True(created);
        Assert.False(Directory.Exists(history));
        Assert.Equal(opened.Text, (await link.ReadForEdit().WaitAsync(Wait))?.Text);
        Assert.Empty((await data.State!.History(link.Target).WaitAsync(Wait)).Versions);
        refuse = false;
        Assert.Equal(ActionKind.Done, (await data.Actions.SaveNote(opened, "owner:: Retried").WaitAsync(Wait)).Kind);
        Assert.Equal("owner:: Retried", (await link.ReadForEdit().WaitAsync(Wait))?.Text);
        NoteVersion prior = Assert.Single((await data.State.History(link.Target).WaitAsync(Wait)).Versions);
        Assert.Equal(opened.Text, await data.State.ReadVersion(link.Target, prior.Id).WaitAsync(Wait));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnavailableAttachmentFolder_ReportsTheOriginalImageInTheBoundStore(bool duringMove)
    {
        (NoteInfo note, string id) = Prepare(data, Body, "owner:: Earlier", 7);
        await data.RefreshAsync().WaitAsync(Wait);
        using JournalDirectory directory = Assert.IsType<JournalDirectory>(JournalDirectory.Bind(data.Root));
        string assets = NoteAttachments.Folder(note);
        bool unavailable = false;
        directory.EntryAvailable = path => !unavailable || path != assets;
        directory.RemovalAvailable = path => { unavailable |= !duringMove && path == note.Path; return true; };
        data.Actions!.Attachments.BeforeMoveStep = step => unavailable |= duringMove && step == "move";
        using BoundNote link = new(note, directory);
        Assert.True(await link.Bind().WaitAsync(Wait));
        EditableNote opened = Assert.IsType<EditableNote>(await link.ReadForEdit().WaitAsync(Wait));
        ActionResult result = duringMove ? await data.Actions.MoveNote(link.Target, "Destination").WaitAsync(Wait)
            : await data.Actions.SaveNote(opened, "owner:: Edited").WaitAsync(Wait);
        Assert.True(unavailable);
        Assert.Equal(ActionKind.Failed, result.Kind);
        Assert.Contains("Recovery is incomplete", result.Text);
        string recoveredImage = Assert.Single(result.RecoveryFiles, path => File.ReadAllBytes(path).SequenceEqual(Image(7)));
        Assert.Equal(Path.GetFileName(recoveredImage), Path.GetFileName(Assert.Single(Directory.GetFiles(data.Root, ".*.tmp"))));
        Assert.Contains(recoveredImage, result.Text);
        Assert.Equal(opened.Text, (await link.ReadForEdit().WaitAsync(Wait))?.Text);
        Assert.Equal("owner:: Earlier", await data.State!.ReadVersion(link.Target, id).WaitAsync(Wait));
        Assert.IsType<JournalDirectory>(link.Target.Source).RemovalAvailable = null;
        unavailable = false;
        await AssertSharedImage(link.Target, "recovered-image.html", 7, 1);
        Assert.Equal(ActionKind.Done, (await data.Actions.SaveNote(opened, "owner:: Available").WaitAsync(Wait)).Kind);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    [InlineData(true, false, true)]
    public async Task Utf16MoveAndRestore_PreserveBytesAndImageOwners(bool bigEndian, bool historyClash, bool reopen)
    {
        (NoteInfo note, string id) = Prepare(data, Body, "Earlier", 3, bigEndian ? ".MD" : ".md");
        string current = Body.Replace("Example", "Émilie 文", StringComparison.Ordinal);
        const string Earlier = "owner:: Änne\nstatus:: 待機\r\n![earlier](.attachments/earlier.png)\n";
        Encoding encoding = bigEndian ? Encoding.BigEndianUnicode : Encoding.Unicode;
        Encoding earlierEncoding = bigEndian ? Encoding.Unicode : Encoding.BigEndianUnicode;
        byte[] WithBom(string value, Encoding format) => [.. format.Preamble, .. format.GetBytes(value)];
        File.WriteAllBytes(note.Path, WithBom(current, encoding));
        byte[] earlier = WithBom(Earlier, earlierEncoding);
        File.WriteAllBytes(VersionPath(note, id), earlier);
        NoteStore store = new(data.Root);
        NoteInfo sibling = store.CreateWithText("Sibling", "Sibling");
        NoteInfo neighbor = Assert.Single(store.List(), n => n.Name == "Destination/Existing");
        File.WriteAllText(neighbor.Path, "![independent image](.attachments/photo.png)");
        File.WriteAllBytes(sibling.Path, WithBom("![sibling](.attachments/photo.png)", earlierEncoding));
        NoteHistory history = new(store, () => data.UtcNow);
        history.Keep(sibling.Path, WithBom("![prior](.attachments/earlier.png)", encoding));
        NoteAttachments assets = new(store);
        assets.Add(note.Reference, "earlier.png", Image(9));
        assets.Add("Destination/Existing", "photo.png", Image(4));
        if (historyClash)
        {
            assets.Add("Destination/Existing", "earlier.png", Image(7));
        }
        await data.RefreshAsync().WaitAsync(Wait);
        using JournalDirectory directory = Assert.IsType<JournalDirectory>(JournalDirectory.Bind(data.Root));
        using BoundNote link = new(note, directory);
        Assert.True(await link.Bind().WaitAsync(Wait));
        SortedDictionary<string, string> before = Files();
        ActionResult move = await data.Actions!.MoveNote(link.Target, "Destination").WaitAsync(Wait);
        if (historyClash)
        {
            Assert.NotEqual(ActionKind.Done, move.Kind);
            Assert.Equal(before, Files());
            Assert.Equal(Earlier.Replace("\r\n", "\n", StringComparison.Ordinal), await data.State!.ReadVersion(link.Target, id).WaitAsync(Wait));
            await AssertSharedImage(link.Target, "original.html", 3, 4);
            return;
        }
        Assert.Equal(ActionKind.Done, move.Kind);
        NoteInfo moved = Assert.IsType<NoteInfo>(move.RelocatedNote);
        using BoundNote relocated = link.Relocated(moved);
        Assert.True(await relocated.Bind().WaitAsync(Wait));
        EditableNote opened = Assert.IsType<EditableNote>(await relocated.ReadForEdit().WaitAsync(Wait));
        Assert.Contains("owner:: Émilie 文", opened.Text);
        byte[] rewritten = WithBom(current.Replace("photo.png", "photo-2.png", StringComparison.Ordinal), encoding);
        Assert.Equal(rewritten, File.ReadAllBytes(moved.Path));
        Assert.Equal(earlier, File.ReadAllBytes(VersionPath(moved, id)));
        await AssertSharedImage(relocated.Target, "moved.html", 3, 4);
        if (reopen)
        {
            relocated.Dispose();
            opened = Assert.IsType<EditableNote>(await data.State!.ReadForEdit(moved.Name, storedName: true).WaitAsync(Wait));
        }
        Assert.Equal(ActionKind.Done, (await data.Actions.RestoreVersion(moved.Name, id, opened, new Confirmation()).WaitAsync(Wait)).Kind);
        Assert.Equal(earlier, File.ReadAllBytes(moved.Path));
        Assert.Equal(rewritten, File.ReadAllBytes(VersionPath(moved, history.Versions(moved).First().Id)));
        await AssertSharedImage(opened.Target, "restored.html", 9, 4);
        await AssertSharedImage(sibling.Reference, "sibling.html", 3, 4);
        await AssertSharedImage(neighbor.Reference, "neighbor.html", 4, 3);
        Assert.Equal(Image(3), File.ReadAllBytes(Path.Combine(data.Root, ".attachments", "photo.png")));
        Assert.Equal(Image(9), File.ReadAllBytes(Path.Combine(data.Root, ".attachments", "earlier.png")));
        Assert.Equal(Image(4), File.ReadAllBytes(Path.Combine(data.Root, "Destination", ".attachments", "photo.png")));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task DestinationReferences_KeepUnresolvedImagesPrivate(bool historicalName, bool siblingVersion)
    {
        string prior = historicalName ? "![prior](.attachments/photo.png)" : "owner:: Earlier";
        (NoteInfo note, string id) = Prepare(data, Body, prior, 3);
        NoteInfo neighbor = Assert.Single(new NoteStore(data.Root).List(), item => item.Name == "Destination/Existing");
        const string Unresolved = "owner:: Renée\r\n![missing](.attachments/photo.png)\n";
        Encoding encoding = siblingVersion ? Encoding.BigEndianUnicode : Encoding.Unicode;
        byte[] reference = [.. encoding.Preamble, .. encoding.GetBytes(Unresolved)];
        NoteHistory history = new(new NoteStore(data.Root), () => data.UtcNow);
        string? siblingId = null;
        if (siblingVersion)
        {
            siblingId = Assert.IsType<string>(history.Keep(neighbor.Path, reference));
        }
        else
        {
            File.WriteAllBytes(neighbor.Path, reference);
        }
        await data.RefreshAsync().WaitAsync(Wait);
        using JournalDirectory directory = Assert.IsType<JournalDirectory>(JournalDirectory.Bind(data.Root));
        using BoundNote link = new(note, directory);
        Assert.True(await link.Bind().WaitAsync(Wait));
        SortedDictionary<string, string> before = Files();
        ActionResult move = await data.Actions!.MoveNote(link.Target, "Destination").WaitAsync(Wait);
        if (historicalName)
        {
            Assert.NotEqual(ActionKind.Done, move.Kind);
            Assert.Equal(before, Files());
            Assert.Equal(prior, await data.State!.ReadVersion(link.Target, id).WaitAsync(Wait));
            await AssertSharedImage(link.Target, "original.html", 3, 4);
        }
        else
        {
            Assert.Equal(ActionKind.Done, move.Kind);
            NoteInfo moved = Assert.IsType<NoteInfo>(move.RelocatedNote);
            Assert.Contains(".attachments/photo-2.png", File.ReadAllText(moved.Path));
            await AssertSharedImage(moved.Reference, "moved.html", 3, 4);
        }
        if (siblingId is not null)
        {
            EditableNote open = Assert.IsType<EditableNote>(await data.State!.ReadForEdit(neighbor.Name).WaitAsync(Wait));
            Assert.Equal(ActionKind.Done, (await data.Actions.RestoreVersion(neighbor.Name, siblingId, open, new Confirmation()).WaitAsync(Wait)).Kind);
        }
        Assert.Equal(reference, File.ReadAllBytes(neighbor.Path));
        Assert.False(File.Exists(Path.Combine(NoteAttachments.Folder(neighbor), "photo.png")));
        string shared = data.Outside("neighbor.html");
        Assert.Equal(ActionKind.Done, (await data.Actions.ShareNote(neighbor.Reference, shared, false).WaitAsync(Wait)).Kind);
        Assert.DoesNotContain(Convert.ToBase64String(Image(3)), File.ReadAllText(shared));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Restore_UsesVersionBytesForLimitAndForEncodingOnlyChanges(bool large, bool workspace)
    {
        (NoteInfo note, string id) = Prepare(data, Body, "Earlier", 3);
        string field = large ? new string('文', 1_800_000) : "Émilie";
        string prior = $"owner:: {field}\r\n![photo](.attachments/photo.png)\n";
        byte[] kept = [.. Encoding.BigEndianUnicode.Preamble, .. Encoding.BigEndianUnicode.GetBytes(prior)];
        byte[] current = [.. Encoding.Unicode.Preamble, .. Encoding.Unicode.GetBytes(large ? Body : prior.Replace("\r\n", "\n", StringComparison.Ordinal))];
        Assert.True(kept.Length <= NoteStore.MaxEditBytes);
        Assert.Equal(large, Encoding.UTF8.GetByteCount(prior) > NoteStore.MaxEditBytes);
        File.WriteAllBytes(note.Path, current);
        File.WriteAllBytes(VersionPath(note, id), kept);
        await data.RefreshAsync().WaitAsync(Wait);
        using JournalDirectory directory = Assert.IsType<JournalDirectory>(JournalDirectory.Bind(data.Root));
        using BoundNote link = new(note, directory);
        Assert.True(await link.Bind().WaitAsync(Wait));
        EditableNote opened = Assert.IsType<EditableNote>(workspace ? await data.State!.ReadForEdit(Name).WaitAsync(Wait) : await link.ReadForEdit().WaitAsync(Wait));
        ActionResult restored = await data.Actions!.RestoreVersion(Name, id, opened, new Confirmation()).WaitAsync(Wait);
        Assert.Equal((ActionKind.Done, ActionReason.None), (restored.Kind, restored.Reason));
        Assert.Equal(prior.Replace("\r\n", "\n", StringComparison.Ordinal), restored.Note!.Text);
        Assert.True(kept.AsSpan().SequenceEqual(File.ReadAllBytes(note.Path)));
        Assert.True(kept.AsSpan().SequenceEqual(File.ReadAllBytes(VersionPath(note, id))));
        NoteVersion latest = data.State!.HistoryStore.Versions(note).First();
        Assert.Equal(current, File.ReadAllBytes(VersionPath(note, latest.Id)));
        await AssertSharedImage(restored.Note.Target, "restored.html", 3, 4);
    }

    [Theory]
    [InlineData("save history")]
    [InlineData("save note")]
    [InlineData("rename")]
    [InlineData("move")]
    [InlineData("rename sustained")]
    [InlineData("move sustained")]
    public async Task FirstReadOfPublishedFileFails_RestoresOriginalFiles(string operation)
    {
        (NoteInfo note, string id) = Prepare(data, Body, "Earlier selected", 1);
        await data.RefreshAsync().WaitAsync(Wait);
        NoteInfo existing = Assert.Single(data.Notes!.List(), n => n.Name == "Destination/Existing");
        data.State!.HistoryStore.Keep(existing.Path, "Separate history"u8.ToArray());
        data.Actions!.Attachments.Add(existing.Reference, "photo.png", Image(2));
        using JournalDirectory directory = Assert.IsType<JournalDirectory>(JournalDirectory.Bind(data.Root));
        string publication = operation switch
        {
            "save history" => VersionPath(note, id + "-1"),
            "save note" => note.Path,
            "rename" or "rename sustained" => Path.Combine(data.Root, "Renamed.md"),
            _ => Path.Combine(data.Root, "Destination", Name + ".md"),
        };
        bool checkSave = false, refused = false;
        directory.EntryAvailable = path =>
        {
            if ((!refused || operation.EndsWith("sustained", StringComparison.Ordinal)) && path == publication && File.Exists(publication)
                && (operation != "save note" || (checkSave && PublishedEdit())))
            {
                refused = true;
                return false;
            }
            return true;
        };
        bool PublishedEdit()
        {
            using FileStream file = new(publication, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using StreamReader text = new(file);
            return text.ReadToEnd() == "Edited";
        }
        using BoundNote link = new(note, directory);
        Assert.True(await link.Bind().WaitAsync(Wait));
        EditableNote opened = Assert.IsType<EditableNote>(await link.ReadForEdit().WaitAsync(Wait));
        SortedDictionary<string, string> before = Files();
        checkSave = true;
        ActionResult result = operation switch
        {
            "rename" or "rename sustained" => await data.Actions.RenameNote(link.Target, "Renamed", new Confirmation()).WaitAsync(Wait),
            "move" or "move sustained" => await data.Actions.MoveNote(link.Target, "Destination").WaitAsync(Wait),
            _ => await data.Actions.SaveNote(opened, "Edited").WaitAsync(Wait),
        };
        Assert.True(refused);
        Assert.NotEqual(ActionKind.Done, result.Kind);
        Assert.Equal(before, Files());
        Assert.Equal(opened.Text, (await link.ReadForEdit().WaitAsync(Wait))?.Text);
        Assert.Equal("Earlier selected", await data.State.ReadVersion(link.Target, id).WaitAsync(Wait));
    }

    [Fact]
    public async Task LaterRemovalRefused_CollisionMoveReopensTheOriginalNoteHistoryAndImage()
    {
        (NoteInfo note, string id) = Prepare(data, Body, "Earlier selected", 3);
        await data.RefreshAsync().WaitAsync(Wait);
        Assert.Equal(AttachmentAddKind.Added, data.Actions!.Attachments.Add("Destination/Existing", "photo.png", Image(4)).Kind);
        using JournalDirectory directory = Assert.IsType<JournalDirectory>(JournalDirectory.Bind(data.Root));
        List<string> removals = [];
        directory.RemovalAvailable = path =>
        {
            removals.Add(path);
            return path != VersionPath(note, id);
        };
        using BoundNote link = new(note, directory);
        Assert.True(await link.Bind().WaitAsync(Wait));
        SortedDictionary<string, string> before = Files();
        Assert.NotEqual(ActionKind.Done, (await data.Actions.MoveNote(link.Target, "Destination").WaitAsync(Wait)).Kind);
        Assert.Equal([Path.Combine(data.Root, ".attachments", "photo.png"), VersionPath(note, id)], removals);
        Assert.Equal(before, Files());
        EditableNote opened = Assert.IsType<EditableNote>(await link.ReadForEdit().WaitAsync(Wait));
        Assert.True(opened.HadBom);
        Assert.Equal(Body.Replace("\r\n", "\n", StringComparison.Ordinal), opened.Text);
        Assert.Equal("Earlier selected", await data.State!.ReadVersion(link.Target, id).WaitAsync(Wait));
        await AssertSharedImage(link.Target, "original.html", 3, 4);
    }

    [Theory]
    [InlineData("delete")]
    [InlineData("rename")]
    [InlineData("move")]
    [InlineData("mark sensitive")]
    public async Task FirstSubpageDuringPublication_PreservesTheReachableNotesAndVersions(string operation)
    {
        data.Keys = FakeKeyStore.Ready();
        (NoteInfo note, string id) = Prepare(data, Body, "Earlier parent", 5);
        await data.RefreshAsync().WaitAsync(Wait);
        using JournalDirectory directory = Assert.IsType<JournalDirectory>(JournalDirectory.Bind(data.Root));
        using BoundNote link = new(note, directory);
        Assert.True(await link.Bind().WaitAsync(Wait));
        NoteStore otherEditor = new(data.Root);
        NoteHistory history = new(otherEditor, () => data.UtcNow);
        string? childId = null;
        void CreateFirstChild()
        {
            NoteInfo child = otherEditor.CreateChild(note.Reference, "First", "owner:: Child");
            childId = history.Keep(child.Path, "Earlier child"u8.ToArray());
        }
        data.Notes!.BeforeDeleteFiles = CreateFirstChild;
        data.Notes.BeforeEditPublish = CreateFirstChild;
        data.Actions!.AfterNoteSealed = CreateFirstChild;
        ActionResult result = operation switch
        {
            "delete" => await data.Actions.DeleteNote(link.Target, new Confirmation()).WaitAsync(Wait),
            "rename" => await data.Actions.RenameNote(link.Target, "Renamed", new Confirmation()).WaitAsync(Wait),
            "move" => await data.Actions.MoveNote(link.Target, "Destination").WaitAsync(Wait),
            _ => await data.Actions.MarkSensitive(link.Target, new Confirmation()).WaitAsync(Wait),
        };
        Assert.NotEqual(ActionKind.Done, result.Kind);
        Assert.Equal(Body.Replace("\r\n", "\n", StringComparison.Ordinal), (await link.ReadForEdit().WaitAsync(Wait))?.Text);
        Assert.Equal("Earlier parent", await data.State!.ReadVersion(link.Target, id).WaitAsync(Wait));
        Assert.Equal("# First\nowner:: Child", (await data.State.ReadForEdit(Name + "/First").WaitAsync(Wait))?.Text);
        Assert.Equal("Earlier child", await data.State.ReadVersion(Name + "/First", Assert.IsType<string>(childId)).WaitAsync(Wait));
        Assert.False(File.Exists(Path.ChangeExtension(note.Path, ".ctxs")));
        Assert.Equal([VersionPath(note, id)], Directory.GetFiles(NoteHistory.FolderFor(note.Path)));
        Assert.False(File.Exists(Path.Combine(data.Root, "Destination", Name + ".md")));
        Assert.False(File.Exists(Path.Combine(data.Root, "Renamed.md")));
    }

    [Fact]
    public async Task PlainVersionAtReaderLimit_RefusesAnUnreadableSealedPublication()
    {
        data.Keys = FakeKeyStore.Ready();
        (NoteInfo note, string first) = Prepare(data, Body, "Earlier", 8);
        await data.RefreshAsync().WaitAsync(Wait);
        string large = new('a', (int)NoteHistory.MaxVersionBytes);
        string id = Assert.IsType<string>(data.State!.HistoryStore.Keep(note.Path, Encoding.UTF8.GetBytes(large)));
        using JournalDirectory directory = Assert.IsType<JournalDirectory>(JournalDirectory.Bind(data.Root));
        using BoundNote link = new(note, directory);
        Assert.True(await link.Bind().WaitAsync(Wait));
        Assert.Equal(large.Length, (await data.State.ReadVersion(link.Target, id).WaitAsync(Wait))?.Length);
        SortedDictionary<string, string> before = Files();
        ActionResult marked = await data.Actions!.MarkSensitive(link.Target, new Confirmation()).WaitAsync(Wait);
        Assert.Equal(ActionKind.Failed, marked.Kind);
        Assert.Equal(before, Files());
        Assert.Equal(Body.Replace("\r\n", "\n", StringComparison.Ordinal), (await link.ReadForEdit().WaitAsync(Wait))?.Text);
        Assert.Equal("Earlier", await data.State.ReadVersion(link.Target, first).WaitAsync(Wait));
        Assert.True(large == await data.State.ReadVersion(link.Target, id).WaitAsync(Wait));
    }

    private SortedDictionary<string, string> Files() => FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName);

    [Fact]
    public async Task DuplicateExtensionOwners_RefuseHistoryAndPreserveBothNotes()
    {
        (NoteInfo note, string id) = Prepare(data, Body, "Version from before the second note", 6);
        string sibling = Path.ChangeExtension(note.Path, ".MD");
        bool simulated = File.Exists(sibling);
        if (simulated)
        {
            sibling = Path.Combine(other.Root, Path.GetFileName(sibling));
            Directory.CreateDirectory(other.Root);
        }
        File.WriteAllText(sibling, "Independent body");
        await data.RefreshAsync().WaitAsync(Wait);
        using JournalDirectory directory = Assert.IsType<JournalDirectory>(JournalDirectory.Bind(data.Root));
        using BoundNote link = new(note, directory);
        Assert.True(await link.Bind().WaitAsync(Wait));
        NoteReference target = simulated ? NoteReference.Bound(note, new AdditionalListing(directory, data.Root, new FileInfo(sibling))) : link.Target;
        SortedDictionary<string, string> before = Files();
        Assert.Equal(HistoryKind.Unreadable, (await data.State!.History(target).WaitAsync(Wait)).Kind);
        Assert.Null(await data.State.ReadVersion(target, id).WaitAsync(Wait));
        EditableNote opened = NoteStore.ReadSelectedForEdit(note, target);
        Assert.NotEqual(ActionKind.Done, (await data.Actions!.SaveNote(opened, "Edited").WaitAsync(Wait)).Kind);
        Assert.NotEqual(ActionKind.Done, (await data.Actions.DeleteNote(target, new Confirmation()).WaitAsync(Wait)).Kind);
        Assert.NotEqual(ActionKind.Done, (await data.Actions.RenameNote(target, "Renamed", new Confirmation()).WaitAsync(Wait)).Kind);
        Assert.NotEqual(ActionKind.Done, (await data.Actions.MoveNote(target, "Destination").WaitAsync(Wait)).Kind);
        Assert.Equal(before, Files());
        Assert.Equal("Independent body", File.ReadAllText(sibling));
        Assert.Equal("Version from before the second note", File.ReadAllText(VersionPath(note, id)));
    }

    // Case-insensitive directories use the independent fixture's real file as one additional
    // directory entry. All file reads, writes, verification and undo still use the ordinary edit.
    private sealed class AdditionalListing : INoteFileSource
    {
        private readonly JournalDirectory directory;
        private readonly string level;
        private readonly NoteFileEntry extra;

        public AdditionalListing(JournalDirectory directory, string level, FileInfo extra)
        {
            this.directory = directory;
            this.level = level;
            this.extra = new NoteFileEntry(extra.Name, false, extra.Length);
        }

        public FileStream OpenNote(NoteInfo note) => directory.OpenNote(note);
        public NoteFileEdit BeginEdit(NoteInfo note) => new ListedEdit(directory.BeginEdit(note), level, extra);

        private sealed class ListedEdit : NoteFileEdit
        {
            private readonly NoteFileEdit files;
            private readonly string level;
            private readonly NoteFileEntry extra;

            public ListedEdit(NoteFileEdit files, string level, NoteFileEntry extra)
            {
                this.files = files;
                this.level = level;
                this.extra = extra;
            }

            public override IReadOnlyList<NoteFileEntry> List(string folder) =>
                folder == level ? [.. files.List(folder), extra] : files.List(folder);
            public override void Expect(string path, bool directory = false) => files.Expect(path, directory);
            public override byte[] Read(string path, long limit) => files.Read(path, limit);
            public override byte[] ReadOriginal(string path, long limit, string? ownerPath = null) => files.ReadOriginal(path, limit, ownerPath);
            public override void RequireResolvedHistory(string folder) => files.RequireResolvedHistory(folder);
            public override void EnsureFolder(string path) => files.EnsureFolder(path);
            public override void WriteNew(string path, byte[] bytes) => files.WriteNew(path, bytes);
            public override void Reserve(string path) => files.Reserve(path);
            public override void PublishNote(string from, string to, byte[]? rewritten) => files.PublishNote(from, to, rewritten);
            public override void Relocate(string from, string to, bool directory = false) => files.Relocate(from, to, directory);
            public override void Discard(string path) => files.Discard(path);
            public override void Verify() => files.Verify();
            public override void Commit()
            {
                PrepareCommit();
                files.AfterRetirement(VerifyFinalState);
                files.OnRollback(VerifyOriginalHistory);
                files.Commit();
            }
            public override void RemoveEmpty(string folder) => files.RemoveEmpty(folder);
            public override void Dispose() => files.Dispose();
        }
    }

    [Theory]
    [InlineData("rename")]
    [InlineData("move")]
    public async Task VersionKeptDuringRelocation_BothVersionsStayAtTheOriginalNote(string operation)
    {
        (NoteInfo note, string id) = Prepare(data, Body, "Earlier selected", 1);
        await data.RefreshAsync().WaitAsync(Wait);
        using JournalDirectory directory = Assert.IsType<JournalDirectory>(JournalDirectory.Bind(data.Root));
        using BoundNote link = new(note, directory);
        Assert.True(await link.Bind().WaitAsync(Wait));
        byte[] before = File.ReadAllBytes(note.Path);
        NoteHistory otherEditor = new(new NoteStore(data.Root), () => data.UtcNow);
        string? later = null;
        data.Notes!.BeforeEditPublish = () => later = otherEditor.Keep(note.Path, "Also kept"u8.ToArray());
        ActionResult result = operation == "rename"
            ? await data.Actions!.RenameNote(link.Target, "Renamed", new Confirmation()).WaitAsync(Wait)
            : await data.Actions!.MoveNote(link.Target, "Destination").WaitAsync(Wait);
        Assert.NotEqual(ActionKind.Done, result.Kind);
        Assert.Equal(before, File.ReadAllBytes(note.Path));
        Assert.Equal("Earlier selected", await data.State!.ReadVersion(link.Target, id).WaitAsync(Wait));
        Assert.Equal("Also kept", await data.State.ReadVersion(link.Target, Assert.IsType<string>(later)).WaitAsync(Wait));
        Assert.Equal(2, otherEditor.Versions(note).Count);
        string target = operation == "rename" ? Path.Combine(data.Root, "Renamed.md") : Path.Combine(data.Root, "Destination", Name + ".md");
        Assert.False(File.Exists(target));
        Assert.False(Directory.Exists(NoteHistory.FolderFor(target)));
        await AssertSharedImage(link.Target, "original.html", 1, 2);
    }

    [Theory]
    [InlineData("delete")]
    [InlineData("rename")]
    [InlineData("move")]
    public async Task PlainEditorChangesOnlyItsOwnKindOfHistory(string operation)
    {
        data.Keys = FakeKeyStore.Ready();
        (NoteInfo note, string plainId) = Prepare(data, Body, "Plain version", 1);
        data.WriteSensitive(Name, "Independent sealed version");
        string sealedPath = Path.ChangeExtension(note.Path, NoteStore.SensitiveExtension);
        NoteHistory history = new(new NoteStore(data.Root), () => data.UtcNow);
        string sealedId = Assert.IsType<string>(history.Keep(sealedPath, File.ReadAllBytes(sealedPath), Name));
        data.WriteSensitive(Name, "Independent sealed note");
        await data.RefreshAsync().WaitAsync(Wait);
        using JournalDirectory directory = Assert.IsType<JournalDirectory>(JournalDirectory.Bind(data.Root));
        using BoundNote link = new(note, directory);
        Assert.True(await link.Bind().WaitAsync(Wait));
        ActionResult result = operation switch
        {
            "delete" => await data.Actions!.DeleteNote(link.Target, new Confirmation()).WaitAsync(Wait),
            "rename" => await data.Actions!.RenameNote(link.Target, "Renamed", new Confirmation()).WaitAsync(Wait),
            _ => await data.Actions!.MoveNote(link.Target, "Destination").WaitAsync(Wait),
        };
        Assert.Equal(ActionKind.Done, result.Kind);
        Assert.False(File.Exists(note.Path));
        Assert.False(File.Exists(VersionPath(note, plainId)));
        if (operation != "delete")
        {
            NoteInfo moved = Assert.IsType<NoteInfo>(result.RelocatedNote);
            Assert.Equal("Plain version", File.ReadAllText(VersionPath(moved, plainId)));
            Assert.Equal(operation == "rename" ? Body.Replace("# " + Name, "# Renamed", StringComparison.Ordinal) : Body,
                File.ReadAllText(moved.Path));
        }
        byte[] machine = data.Keys.MachinePublicKey()!;
        Assert.Equal("Independent sealed note", SealedNote.Open(Name, File.ReadAllBytes(sealedPath), machine, data.Keys.Agree));
        Assert.True(data.Notes!.TryFindSensitive(NoteReference.Stored(Name, true), out NoteInfo? sealedNote));
        Assert.True(history.TryRead(sealedNote!, sealedId, out byte[]? bytes));
        Assert.Equal("Independent sealed version", SealedNote.Open(Name, bytes!, machine, data.Keys.Agree));
    }

    [Theory]
    [InlineData("exact parent")]
    [InlineData("image unavailable")]
    [InlineData("version image clash")]
    [InlineData("rewritten size")]
    public async Task RefusedMove_PreservesSelectedAndDestinationData(string reason)
    {
        string body = reason == "rewritten size"
            ? Body + new string('x', (int)NoteStore.MaxEditBytes - 3 - Encoding.UTF8.GetByteCount(Body)) : Body;
        (NoteInfo note, string id) = Prepare(data, body, reason == "version image clash" ? Body : "Earlier", 1);
        data.WriteNote("Destination ", "Exact legacy parent");
        await data.RefreshAsync().WaitAsync(Wait);
        NoteAttachments attachments = data.Actions!.Attachments;
        Assert.Equal(AttachmentAddKind.Added, attachments.Add("Destination/Existing", "photo.png", Image(2)).Kind);
        using JournalDirectory directory = Assert.IsType<JournalDirectory>(JournalDirectory.Bind(data.Root));
        string image = Path.Combine(data.Root, ".attachments", "photo.png");
        bool refusedRead = false;
        directory.EntryAvailable = path =>
        {
            if (reason == "image unavailable" && path == image)
            {
                refusedRead = true;
                return false;
            }
            return true;
        };
        using BoundNote link = new(note, directory);
        Assert.True(await link.Bind().WaitAsync(Wait));
        SortedDictionary<string, string> before = Files();
        ActionResult result = await data.Actions.MoveNote(link.Target, reason == "exact parent" ? "Destination .md" : "Destination").WaitAsync(Wait);
        Assert.NotEqual(ActionKind.Done, result.Kind);
        Assert.Equal(reason == "image unavailable", refusedRead);
        Assert.Equal(before, Files());
        Assert.Equal(reason == "version image clash" ? Body : "Earlier", File.ReadAllText(VersionPath(note, id)));
        if (reason == "exact parent")
        {
            Assert.Equal(ActionReason.Invalid, result.Reason);
        }
        if (reason == "rewritten size")
        {
            Assert.Equal(NoteStore.MaxEditBytes, new FileInfo(note.Path).Length);
            Assert.Equal(body.Replace("\r\n", "\n", StringComparison.Ordinal), (await link.ReadForEdit().WaitAsync(Wait))?.Text);
        }
    }

    [Fact]
    public async Task CollisionRewriteAtEditorLimit_ReopensWithTheSelectedImage()
    {
        // The BOM takes three bytes and "photo-2.png" takes two more than "photo.png".
        string body = Body + new string('x', (int)NoteStore.MaxEditBytes - 5 - Encoding.UTF8.GetByteCount(Body));
        (NoteInfo note, string id) = Prepare(data, body, "Earlier", 1);
        await data.RefreshAsync().WaitAsync(Wait);
        Assert.Equal(AttachmentAddKind.Added, data.Actions!.Attachments.Add("Destination/Existing", "photo.png", Image(2)).Kind);
        using JournalDirectory directory = Assert.IsType<JournalDirectory>(JournalDirectory.Bind(data.Root));
        using BoundNote link = new(note, directory);
        Assert.True(await link.Bind().WaitAsync(Wait));
        ActionResult result = await data.Actions.MoveNote(link.Target, "Destination").WaitAsync(Wait);
        Assert.Equal(ActionKind.Done, result.Kind);
        NoteInfo moved = Assert.IsType<NoteInfo>(result.RelocatedNote);
        Assert.Equal(NoteStore.MaxEditBytes, new FileInfo(moved.Path).Length);
        Assert.Equal("Earlier", File.ReadAllText(VersionPath(moved, id)));
        using BoundNote relocated = link.Relocated(moved);
        Assert.True(await relocated.Bind().WaitAsync(Wait));
        EditableNote opened = Assert.IsType<EditableNote>(await relocated.ReadForEdit().WaitAsync(Wait));
        InlineImage image = Assert.Single(await data.State!.InlineImages(opened.Target, opened.Text).WaitAsync(Wait));
        Assert.Equal(Convert.ToBase64String(Image(1)), image.Base64);
        Assert.Equal(Image(2), File.ReadAllBytes(Path.Combine(data.Root, "Destination", ".attachments", "photo.png")));
    }

    [Theory]
    [InlineData("move", "current")]
    [InlineData("delete", "current")]
    [InlineData("move", "unreadable")]
    [InlineData("delete", "version")]
    public async Task SiblingCreatedDuringCleanup_StillDisplaysTheOriginalImage(string operation, string reference)
    {
        (NoteInfo note, _) = Prepare(data, Body, "Earlier", 5);
        await data.RefreshAsync().WaitAsync(Wait);
        using JournalDirectory directory = Assert.IsType<JournalDirectory>(JournalDirectory.Bind(data.Root));
        directory.EntryAvailable = path => reference != "unreadable" || path != Path.Combine(data.Root, "Sibling.md");
        using BoundNote link = new(note, directory);
        Assert.True(await link.Bind().WaitAsync(Wait));
        const string Shared = "![Shared](.attachments/photo.png)";
        NoteStore otherEditor = new(data.Root);
        string? kept = null;
        void CreateSibling()
        {
            NoteInfo created = otherEditor.CreateWithText("Sibling", reference == "version" ? "Current field" : Shared);
            if (reference == "version")
            {
                kept = data.State!.HistoryStore.Keep(created.Path, Encoding.UTF8.GetBytes(Shared));
            }
        }
        data.Notes!.BeforeDeleteFiles = CreateSibling;
        data.Actions!.Attachments.BeforeMoveStep = step =>
        {
            if (step == "cleanup")
            {
                CreateSibling();
            }
        };
        ActionResult result = operation == "move"
            ? await data.Actions.MoveNote(link.Target, "Destination").WaitAsync(Wait)
            : await data.Actions.DeleteNote(link.Target, new Confirmation()).WaitAsync(Wait);
        Assert.Equal(ActionKind.Done, result.Kind);
        Assert.False(File.Exists(note.Path));
        EditableNote sibling = Assert.IsType<EditableNote>(await data.State!.ReadForEdit("Sibling").WaitAsync(Wait));
        if (reference == "version")
        {
            ActionResult restored = await data.Actions.RestoreVersion(sibling.Name, Assert.IsType<string>(kept), sibling, new Confirmation()).WaitAsync(Wait);
            Assert.Equal(ActionKind.Done, restored.Kind);
            sibling = Assert.IsType<EditableNote>(restored.Note);
        }
        Assert.Equal(Shared, sibling.Text);
        Assert.Equal(Convert.ToBase64String(Image(5)), Assert.Single(await data.State.InlineImages(sibling.Target, sibling.Text).WaitAsync(Wait)).Base64);
    }

    [Fact]
    public async Task NewSubpageDuringConfirmedDelete_KeepsBothPagesAndTheirImage()
    {
        (NoteInfo note, string id) = Prepare(data, Body, "Earlier", 5);
        NoteStore otherEditor = new(data.Root);
        const string Shared = "![Shared](.attachments/shared.png)";
        NoteInfo first = otherEditor.CreateChild(note.Reference, "First", Shared);
        Assert.Equal(AttachmentAddKind.Added, new NoteAttachments(otherEditor).Add(first.Reference, "shared.png", Image(6)).Kind);
        await data.RefreshAsync().WaitAsync(Wait);
        using JournalDirectory directory = Assert.IsType<JournalDirectory>(JournalDirectory.Bind(data.Root));
        using BoundNote link = new(note, directory);
        Assert.True(await link.Bind().WaitAsync(Wait));
        data.Notes!.BeforeDeleteFiles = () => otherEditor.CreateChild(note.Reference, "Second", Shared);
        Assert.NotEqual(ActionKind.Done, (await data.Actions!.DeleteNote(link.Target, new Confirmation()).WaitAsync(Wait)).Kind);
        Assert.Equal("Earlier", await data.State!.ReadVersion(link.Target, id).WaitAsync(Wait));
        foreach (string page in new[] { Name + "/First", Name + "/Second" })
        {
            EditableNote opened = Assert.IsType<EditableNote>(await data.State.ReadForEdit(page).WaitAsync(Wait));
            Assert.Equal(Convert.ToBase64String(Image(6)), Assert.Single(await data.State.InlineImages(opened.Target, opened.Text).WaitAsync(Wait)).Base64);
        }
    }

    [Fact]
    public async Task ConfirmedDelete_PreservesAnotherEditorsSaveAndItsHistory()
    {
        (NoteInfo note, string id) = Prepare(data, Body, "Earlier", 5);
        await data.RefreshAsync().WaitAsync(Wait);
        using JournalDirectory directory = Assert.IsType<JournalDirectory>(JournalDirectory.Bind(data.Root));
        using BoundNote link = new(note, directory);
        Assert.True(await link.Bind().WaitAsync(Wait));
        NoteStore secondEditor = new(data.Root);
        NoteHistory history = new(secondEditor, () => data.UtcNow);
        NoteSaveResult? concurrentSave = null;
        data.Notes!.BeforeDeleteFiles = () => concurrentSave = secondEditor.SaveIfUnchanged(
            secondEditor.ReadForEdit(note), "Saved by second editor", out _, history);
        ActionResult result = await data.Actions!.DeleteNote(link.Target, new Confirmation()).WaitAsync(Wait);
        Assert.Equal(NoteSaveResult.Saved, concurrentSave);
        Assert.NotEqual(ActionKind.Done, result.Kind);
        Assert.Equal("Saved by second editor", File.ReadAllText(note.Path));
        Assert.Equal("Earlier", File.ReadAllText(VersionPath(note, id)));
        Assert.Equal(Body, File.ReadAllText(VersionPath(note, history.Versions(note).First().Id)));
        Assert.Equal(2, history.Versions(note).Count);
        Assert.Equal(Image(5), File.ReadAllBytes(Path.Combine(data.Root, ".attachments", "photo.png")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConfirmedDelete_VerifiesTheVersionSetAndPreservesSharedImages(bool newerVersion)
    {
        (NoteInfo note, string id) = Prepare(data, Body, "Earlier", 5);
        data.WriteNote("Sibling", "![Shared](.attachments/photo.png)");
        await data.RefreshAsync().WaitAsync(Wait);
        using JournalDirectory directory = Assert.IsType<JournalDirectory>(JournalDirectory.Bind(data.Root));
        using BoundNote link = new(note, directory);
        Assert.True(await link.Bind().WaitAsync(Wait));
        string? later = null;
        if (newerVersion)
        {
            data.Notes!.BeforeDeleteFiles = () => later = data.State!.HistoryStore.Keep(note.Path, "Also kept"u8.ToArray());
        }
        ActionResult result = await data.Actions!.DeleteNote(link.Target, new Confirmation()).WaitAsync(Wait);
        Assert.Equal(!newerVersion, result.Kind == ActionKind.Done);
        if (newerVersion)
        {
            Assert.Equal(Body, File.ReadAllText(note.Path));
            Assert.Equal("Earlier", File.ReadAllText(VersionPath(note, id)));
            Assert.Equal("Also kept", File.ReadAllText(VersionPath(note, Assert.IsType<string>(later))));
        }
        else
        {
            Assert.False(File.Exists(note.Path));
            Assert.False(Directory.Exists(NoteHistory.FolderFor(note.Path)));
        }
        Assert.Equal("![Shared](.attachments/photo.png)", File.ReadAllText(Path.Combine(data.Root, "Sibling.md")));
        Assert.Equal(Image(5), File.ReadAllBytes(Path.Combine(data.Root, ".attachments", "photo.png")));
    }

    // PR #7 review: an attachment added by hand can be larger than NoteAttachments.MaxBytes. When the confirmed delete
    // has already removed it and a later removal is refused, the rollback copies it back whole from the retained file.
    [Fact]
    public async Task RefusedDeleteAfterRemovingAnOverLimitAttachment_RestoresItWhole()
    {
        (NoteInfo note, string id) = Prepare(data, Body, "Earlier", 6);
        string photo = Path.Combine(data.Root, ".attachments", "photo.png");
        byte[] large = new byte[NoteAttachments.MaxBytes + 1];
        Image(6).CopyTo(large, 0);
        large[^1] = 0x5a;
        File.WriteAllBytes(photo, large);
        await data.RefreshAsync().WaitAsync(Wait);
        using JournalDirectory directory = Assert.IsType<JournalDirectory>(JournalDirectory.Bind(data.Root));
        bool attachmentRemoved = false;
        directory.RemovalAvailable = path =>
        {
            attachmentRemoved |= Path.GetFileName(path) == "photo.png";
            return path != note.Path;
        };
        using BoundNote link = new(note, directory);
        Assert.True(await link.Bind().WaitAsync(Wait));

        ActionResult result = await data.Actions!.DeleteNote(link.Target, new Confirmation()).WaitAsync(Wait);

        Assert.True(attachmentRemoved);
        Assert.NotEqual(ActionKind.Done, result.Kind);
        Assert.Equal(large, File.ReadAllBytes(photo));
        Assert.Equal(Body, File.ReadAllText(note.Path));
        Assert.Equal("Earlier", File.ReadAllText(VersionPath(note, id)));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(photo)!, ".recovery-*"));
    }

    // PR #7 review: when that over-limit attachment can't come back under its own name (the restore is refused, or the
    // retained file grew after removal), the last copy still takes every byte it had when removed and is reported.
    // If the attachments folder can't take a verified copy, the copy goes to the top of the notes folder.
    [Theory]
    [InlineData("refused")]
    [InlineData("grown")]
    [InlineData("folder unavailable")]
    public async Task RefusedRestoreOfAnOverLimitAttachment_KeepsAWholeRecoveryCopy(string mode)
    {
        (NoteInfo note, string id) = Prepare(data, Body, "Earlier", 6);
        string attachments = Path.Combine(data.Root, ".attachments");
        string photo = Path.Combine(attachments, "photo.png");
        byte[] large = new byte[NoteAttachments.MaxBytes + 1];
        Image(6).CopyTo(large, 0);
        large[^1] = 0x5a;
        File.WriteAllBytes(photo, large);
        await data.RefreshAsync().WaitAsync(Wait);
        using JournalDirectory directory = Assert.IsType<JournalDirectory>(JournalDirectory.Bind(data.Root));
        bool attachmentRemoved = false, noteRefused = false;
        FileStream? writer = null;
        directory.RemovalAvailable = path =>
        {
            if (Path.GetFileName(path) == "photo.png")
            {
                attachmentRemoved = true;
                if (mode == "grown")
                {
                    // Another process holds the staged file open for writing and keeps writing after it is removed.
                    writer = new(Assert.Single(Directory.GetFiles(attachments, ".recovery-*")), FileMode.Open, FileAccess.Write,
                        FileShare.ReadWrite | FileShare.Delete);
                }
            }
            if (path == note.Path)
            {
                noteRefused = true;
                if (writer is not null)
                {
                    writer.Seek(0, SeekOrigin.End);
                    writer.Write([1, 2, 3]);
                    writer.Flush();
                }
            }
            return path != note.Path;
        };
        if (mode != "grown")
        {
            directory.RecoveryAvailable = path => Path.GetFileName(path) != "photo.png";
        }
        if (mode == "folder unavailable")
        {
            directory.EntryAvailable = path => !(noteRefused && Path.GetDirectoryName(path) == attachments
                && Path.GetFileName(path).StartsWith(".recovery-", StringComparison.Ordinal));
        }
        using BoundNote link = new(note, directory);
        Assert.True(await link.Bind().WaitAsync(Wait));

        ActionResult result;
        try
        {
            result = await data.Actions!.DeleteNote(link.Target, new Confirmation()).WaitAsync(Wait);
        }
        finally
        {
            writer?.Dispose();
        }

        Assert.True(attachmentRemoved);
        Assert.NotEqual(ActionKind.Done, result.Kind);
        Assert.Contains("Recovery is incomplete", result.Text);
        string copy = Assert.Single(result.RecoveryFiles, path => Path.GetFileName(path).StartsWith(".recovery-", StringComparison.Ordinal));
        Assert.EndsWith(".tmp", copy, StringComparison.Ordinal);
        // Recovery paths can carry the Windows \\?\ prefix, so the containing folder is compared by name.
        Assert.Equal(Path.GetFileName(mode == "folder unavailable" ? Path.TrimEndingDirectorySeparator(data.Root) : attachments),
            Path.GetFileName(Path.GetDirectoryName(copy)));
        Assert.Equal(large, File.ReadAllBytes(copy));
        Assert.Contains(copy, result.Text);
        if (mode == "folder unavailable")
        {
            // 1148 AC-14: the first copy, which could not be reopened, stays on disk and is listed as not checked.
            string first = Assert.Single(result.NotCheckedFiles,
                path => Path.GetFileName(Path.GetDirectoryName(path)) == ".attachments");
            Assert.True(File.Exists(first));
            Assert.DoesNotContain(first, result.RecoveryFiles);
            Assert.DoesNotContain(first, result.Text);
            Assert.Contains("Some files couldn't be checked.", result.Text);
        }
        Assert.False(File.Exists(photo));
        Assert.Equal(Body, File.ReadAllText(note.Path));
        Assert.Equal("Earlier", File.ReadAllText(VersionPath(note, id)));
        if (mode != "refused")
        {
            return;
        }

        // A later move finds the kept copy and lists it as readable, although it exceeds every kind limit.
        directory.RemovalAvailable = directory.RecoveryAvailable = null;
        ActionResult pending = await data.Actions.MoveNote(link.Target, "Destination").WaitAsync(Wait);
        Assert.Equal(ActionKind.Failed, pending.Kind);
        Assert.Contains("An earlier history recovery is still pending.", pending.Text);
        Assert.Equal([copy], pending.RecoveryFiles);
        Assert.Equal(large, File.ReadAllBytes(copy));
    }

    // 1148 AC-4, AC-11: a recovery file found on disk is checked up to exactly 64 MB; a larger one is listed as not checked
    // without being read. The operation that found either still refuses.
    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public async Task PendingRecoveryFile_AtThe64MegabyteLimit(int extra, bool isChecked)
    {
        (NoteInfo note, string id) = Prepare(data, Body, "Earlier", 6);
        string history = Path.GetDirectoryName(VersionPath(note, id))!;
        string file = RecoveryFile(history);
        long length = 64L * 1024 * 1024 + extra;
        using (FileStream sparse = new(file, FileMode.CreateNew, FileAccess.Write))
        {
            sparse.SetLength(length);
        }
        await data.RefreshAsync().WaitAsync(Wait);
        using JournalDirectory directory = Assert.IsType<JournalDirectory>(JournalDirectory.Bind(data.Root));
        List<string> read = [];
        directory.BeforeRecoveryRead = path => read.Add(Path.GetFileName(path));
        using BoundNote link = new(note, directory);
        Assert.True(await link.Bind().WaitAsync(Wait));

        ActionResult result = await data.Actions!.MoveNote(link.Target, "Destination").WaitAsync(Wait);

        Assert.Equal(ActionKind.Failed, result.Kind);
        Assert.Contains("An earlier history recovery is still pending.", result.Text);
        string name = Path.GetFileName(file);
        Assert.Equal(isChecked ? [name] : [], read.Distinct());
        Assert.Equal(isChecked ? [name] : [], result.RecoveryFiles.Select(path => Path.GetFileName(path)));
        Assert.Equal(isChecked ? [] : [name], result.NotCheckedFiles.Select(path => Path.GetFileName(path)));
        Assert.DoesNotContain("No recovery location could be verified", result.Text);
        Assert.Equal(length, new FileInfo(file).Length);
        Assert.Equal(Body, File.ReadAllText(note.Path));
    }

    // 1148 AC-4: a recovery file that can't be opened is listed as not checked, next to a readable one, by an operation
    // that refuses and by marking the note sensitive, which finds the files only after the note is sealed.
    [Theory]
    [InlineData("move")]
    [InlineData("rename")]
    [InlineData("mark sensitive")]
    public async Task PendingRecoveryFile_ThatCannotBeOpened_IsListedAsNotChecked(string operation)
    {
        if (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess)
        {
            return; // Unix permissions only, and root reads everything.
        }
        data.Keys = FakeKeyStore.Ready();
        (NoteInfo note, string id) = Prepare(data, Body, "Earlier", 6);
        string history = Path.GetDirectoryName(VersionPath(note, id))!;
        string locked = RecoveryFile(history), readable = RecoveryFile(history);
        File.WriteAllText(locked, "Locked");
        File.WriteAllText(readable, "Readable");
        File.SetUnixFileMode(locked, UnixFileMode.None);
        await data.RefreshAsync().WaitAsync(Wait);
        using JournalDirectory directory = Assert.IsType<JournalDirectory>(JournalDirectory.Bind(data.Root));
        using BoundNote link = new(note, directory);
        Assert.True(await link.Bind().WaitAsync(Wait));

        ActionResult result = await (operation switch
        {
            "move" => data.Actions!.MoveNote(link.Target, "Destination"),
            "rename" => data.Actions!.RenameNote(link.Target, "Renamed", new Confirmation()),
            _ => data.Actions!.MarkSensitive(link.Target, new Confirmation()),
        }).WaitAsync(Wait);

        Assert.Equal([Path.GetFileName(readable)], result.RecoveryFiles.Select(path => Path.GetFileName(path)));
        Assert.Equal([Path.GetFileName(locked)], result.NotCheckedFiles.Select(path => Path.GetFileName(path)));
        Assert.True(File.Exists(locked));
        Assert.Equal("Readable", File.ReadAllText(readable));
        if (operation == "mark sensitive")
        {
            Assert.Equal((ActionKind.Done, ActionReason.PlainHistoryLeft), (result.Kind, result.Reason));
            Assert.False(File.Exists(note.Path));
        }
        else
        {
            Assert.Equal(ActionKind.Failed, result.Kind);
            Assert.Contains("An earlier history recovery is still pending.", result.Text);
            Assert.Contains("Some files couldn't be checked.", result.Text);
            Assert.Equal(Body, File.ReadAllText(note.Path));
        }
    }

    // A new recovery file name that belongs to the note with this history folder.
    private string RecoveryFile(string history)
    {
        string owner = EditableNote.Hash(Encoding.UTF8.GetBytes(
            Path.GetRelativePath(data.Root, history).Replace(Path.DirectorySeparatorChar, '/')));
        return Path.Combine(history, $".recovery-{owner}-{Guid.NewGuid():N}.tmp");
    }

    // Job 878: a note delete reads no attachment, so this source reads each discarded attachment within its limit first,
    // which marks it verified as an image delete or a move's cleanup does. Everything else goes to the ordinary edit.
    private sealed class VerifiedAttachments : INoteFileSource
    {
        private readonly JournalDirectory directory;

        public VerifiedAttachments(JournalDirectory directory)
        {
            this.directory = directory;
        }

        public FileStream OpenNote(NoteInfo note) => directory.OpenNote(note);
        public NoteFileEdit BeginEdit(NoteInfo note) => new ReadingEdit(directory.BeginEdit(note));

        private sealed class ReadingEdit : NoteFileEdit
        {
            private readonly NoteFileEdit files;

            public ReadingEdit(NoteFileEdit files)
            {
                this.files = files;
            }

            public override IReadOnlyList<NoteFileEntry> List(string folder) => files.List(folder);
            public override void Expect(string path, bool directory = false) => files.Expect(path, directory);
            public override byte[] Read(string path, long limit) => files.Read(path, limit);
            public override byte[] ReadOriginal(string path, long limit, string? ownerPath = null) => files.ReadOriginal(path, limit, ownerPath);
            public override void RequireResolvedHistory(string folder) => files.RequireResolvedHistory(folder);
            public override void EnsureFolder(string path) => files.EnsureFolder(path);
            public override void WriteNew(string path, byte[] bytes) => files.WriteNew(path, bytes);
            public override void Reserve(string path) => files.Reserve(path);
            public override void PublishNote(string from, string to, byte[]? rewritten) => files.PublishNote(from, to, rewritten);
            public override void Relocate(string from, string to, bool directory = false) => files.Relocate(from, to, directory);
            public override void Discard(string path)
            {
                if (Path.GetFileName(Path.GetDirectoryName(path)) == NoteAttachments.FolderName)
                {
                    files.Expect(path);
                    _ = files.Read(path, NoteAttachments.MaxBytes);
                }
                files.Discard(path);
            }
            public override void Verify() => files.Verify();
            public override void Commit()
            {
                PrepareCommit();
                files.AfterRetirement(VerifyFinalState);
                files.OnRollback(VerifyOriginalHistory);
                files.Commit();
            }
            public override void RemoveEmpty(string folder) => files.RemoveEmpty(folder);
            public override void Dispose() => files.Dispose();
        }
    }

    // Another process holds the staged file open and appends to it between the delete's check and its length read.
    private static void Append(string folder, byte[] bytes)
    {
        using FileStream writer = new(Assert.Single(Directory.GetFiles(folder, ".recovery-*")), FileMode.Open, FileAccess.Write,
            FileShare.ReadWrite | FileShare.Delete);
        writer.Seek(0, SeekOrigin.End);
        writer.Write(bytes);
        writer.Flush();
    }

    // Job 878: a verified attachment that grows past its read limit after the check refuses the delete before anything is
    // removed, so the undo moves the whole staged file back, never cut to the limit.
    [Fact]
    public async Task VerifiedAttachmentGrownPastItsLimit_RefusesTheDeleteAndRestoresItWhole()
    {
        (NoteInfo note, string id, string attachments, string photo, byte[] original, ActionResult result) =
            await DeleteWithGrownAttachment(0);

        Assert.Equal(ActionKind.Failed, result.Kind);
        Assert.Equal(ActionReason.WriteFailed, result.Reason);
        Assert.Equal($"Can't delete {Name}: an attachment changed while deleting. Nothing was removed.", result.Text);
        Assert.Equal(DesktopActions.AttachmentChangedDeleteText(Name), result.Text);
        Assert.Equal([.. original, 1, 2, 3], File.ReadAllBytes(photo));
        Assert.Equal("Earlier", File.ReadAllText(VersionPath(note, id)));
        Assert.Empty(Directory.GetFiles(attachments, ".recovery-*"));
        Assert.Empty(Directory.GetFiles(data.Root, ".recovery-*"));
        Assert.Empty(Directory.GetFiles(NoteHistory.FolderFor(note.Path), ".recovery-*"));
    }

    // Job 878: within the limit the guard doesn't refuse: the removal goes ahead and the existing check after it finds the
    // changed bytes, as before this job. The attachment still comes back with every byte, never cut.
    [Fact]
    public async Task VerifiedAttachmentGrownWithinItsLimit_KeepsTodaysFailureAndRestoresItWhole()
    {
        (NoteInfo note, string id, _, string photo, byte[] original, ActionResult result) = await DeleteWithGrownAttachment(3);

        Assert.Equal(ActionKind.Failed, result.Kind);
        Assert.NotEqual(DesktopActions.AttachmentChangedDeleteText(Name), result.Text);
        Assert.Contains("Recovery is incomplete", result.Text);
        Assert.Equal([.. original, 1, 2, 3], File.ReadAllBytes(photo));
        Assert.Equal("Earlier", File.ReadAllText(VersionPath(note, id)));
    }

    // Deletes a note whose verified attachment, `under` bytes below its limit, grows by 3 bytes before its length is read.
    private async Task<(NoteInfo Note, string Id, string Attachments, string Photo, byte[] Original, ActionResult Result)>
        DeleteWithGrownAttachment(long under)
    {
        (NoteInfo note, string id) = Prepare(data, Body, "Earlier", 6);
        string attachments = Path.Combine(data.Root, ".attachments");
        string photo = Path.Combine(attachments, "photo.png");
        byte[] original = new byte[NoteAttachments.MaxBytes - under];
        Image(6).CopyTo(original, 0);
        original[^1] = 0x5a;
        File.WriteAllBytes(photo, original);
        byte[] noteBytes = File.ReadAllBytes(note.Path);
        await data.RefreshAsync().WaitAsync(Wait);
        using JournalDirectory directory = Assert.IsType<JournalDirectory>(JournalDirectory.Bind(data.Root));
        bool grown = false;
        directory.BeforeRemovedLength = path =>
        {
            if (Path.GetFileName(path) == "photo.png")
            {
                grown = true;
                Append(attachments, [1, 2, 3]);
            }
        };

        ActionResult result = await data.Actions!.DeleteNote(NoteReference.Bound(note, new VerifiedAttachments(directory)),
            new Confirmation()).WaitAsync(Wait);

        Assert.True(grown);
        Assert.Equal(noteBytes, File.ReadAllBytes(note.Path));
        return (note, id, attachments, photo, original, result);
    }

    // Job 878: a verified note grown past its read limit the same way is refused before it is removed, but never with the
    // attachment text. The note moves back whole, and since it no longer holds what the delete read, the rollback keeps
    // the captured original as a recovery copy and reports it, as it does for any note changed during a delete.
    [Fact]
    public async Task VerifiedNoteGrownPastItsLimit_FailsTheDeleteAndRestoresIt()
    {
        string body = Body + new string('x', (int)(NoteStore.MaxEditBytes - 3 - Encoding.UTF8.GetByteCount(Body)));
        (NoteInfo note, string id) = Prepare(data, body, "Earlier", 6);
        byte[] noteBytes = File.ReadAllBytes(note.Path);
        Assert.Equal(NoteStore.MaxEditBytes, noteBytes.Length);
        byte[] image = File.ReadAllBytes(Path.Combine(data.Root, ".attachments", "photo.png"));
        await data.RefreshAsync().WaitAsync(Wait);
        using JournalDirectory directory = Assert.IsType<JournalDirectory>(JournalDirectory.Bind(data.Root));
        FileStream? held = null;
        directory.BeforeRemovedLength = path =>
        {
            if (path == note.Path)
            {
                // Kept open: a write through it after the delete shows in the note only if the staged file itself was
                // moved back, not copied.
                held = new(Assert.Single(Directory.GetFiles(data.Root, ".recovery-*")), FileMode.Open, FileAccess.Write,
                    FileShare.ReadWrite | FileShare.Delete);
                held.Seek(0, SeekOrigin.End);
                held.Write([1, 2, 3]);
                held.Flush();
            }
        };
        using BoundNote link = new(note, directory);
        Assert.True(await link.Bind().WaitAsync(Wait));

        try
        {
            ActionResult result = await data.Actions!.DeleteNote(link.Target, new Confirmation()).WaitAsync(Wait);

            Assert.NotNull(held);
            Assert.Equal(ActionKind.Failed, result.Kind);
            Assert.Equal(ActionReason.WriteFailed, result.Reason);
            Assert.NotEqual(DesktopActions.AttachmentChangedDeleteText(Name), result.Text);
            Assert.Contains("Recovery is incomplete", result.Text);
            Assert.Equal([.. noteBytes, 1, 2, 3], File.ReadAllBytes(note.Path));
            string copy = Assert.Single(Directory.GetFiles(data.Root, ".recovery-*"));
            Assert.Equal(noteBytes, File.ReadAllBytes(copy));
            Assert.Equal(image, File.ReadAllBytes(Path.Combine(data.Root, ".attachments", "photo.png")));
            Assert.Equal("Earlier", File.ReadAllText(VersionPath(note, id)));
            // Refused before removal, so the undo moved the very file the hook holds back into place.
            held.Write([9]);
            held.Flush();
            Assert.Equal([.. noteBytes, 1, 2, 3, 9], File.ReadAllBytes(note.Path));
        }
        finally
        {
            held?.Dispose();
        }
    }

    // PR #7 review: a version changed through a handle held elsewhere after the delete removed it comes back with what
    // it holds now; the recovery then counts as incomplete and names the restored file, so it isn't taken as the original,
    // and still keeps a recovery copy of the original bytes the delete read (round 7). With its restore refused, the
    // snapshot of what it holds now is reported the same way and doesn't stand in for the original either.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RefusedDeleteAfterAVersionChangedOnceRemoved_ReportsTheRestoredCopy(bool restoreRefused)
    {
        (NoteInfo note, string id) = Prepare(data, Body, "Earlier", 6);
        string version = VersionPath(note, id);
        await data.RefreshAsync().WaitAsync(Wait);
        using JournalDirectory directory = Assert.IsType<JournalDirectory>(JournalDirectory.Bind(data.Root));
        FileStream? writer = null;
        directory.RemovalAvailable = path =>
        {
            if (path == version)
            {
                writer = new(Assert.Single(Directory.GetFiles(Path.GetDirectoryName(version)!, ".recovery-*")), FileMode.Open,
                    FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            }
            if (path == note.Path && writer is not null)
            {
                writer.Write("L"u8);
                writer.Flush();
            }
            return path != note.Path;
        };
        if (restoreRefused)
        {
            directory.RecoveryAvailable = path => path != version;
        }
        using BoundNote link = new(note, directory);
        Assert.True(await link.Bind().WaitAsync(Wait));

        ActionResult result;
        try
        {
            result = await data.Actions!.DeleteNote(link.Target, new Confirmation()).WaitAsync(Wait);
        }
        finally
        {
            writer?.Dispose();
        }

        Assert.NotNull(writer);
        Assert.NotEqual(ActionKind.Done, result.Kind);
        Assert.Contains("Recovery is incomplete", result.Text);
        if (restoreRefused)
        {
            Assert.False(File.Exists(version));
            Assert.Contains(result.RecoveryFiles,
                path => Path.GetFileName(path) != id + ".md" && File.Exists(path) && File.ReadAllText(path) == "Larlier");
        }
        else
        {
            Assert.Equal("Larlier", File.ReadAllText(version));
            Assert.Contains(result.RecoveryFiles, path => Path.GetFileName(path) == id + ".md" && File.ReadAllText(path) == "Larlier");
        }
        string original = Assert.Single(result.RecoveryFiles, path => File.Exists(path) && File.ReadAllText(path) == "Earlier");
        Assert.StartsWith(".recovery-", Path.GetFileName(original), StringComparison.Ordinal);
        Assert.EndsWith(".tmp", original, StringComparison.Ordinal);
        Assert.Equal(Path.GetFileName(Path.GetDirectoryName(version)), Path.GetFileName(Path.GetDirectoryName(original)));
        // 1148 AC-4: the sentence names exactly the file that holds the later bytes.
        string differing = Assert.Single(result.ChangedFiles);
        Assert.Equal("Larlier", File.ReadAllText(differing));
        Assert.Contains(differing, result.RecoveryFiles);
        Assert.Contains($"May differ from the original: {differing}. Compare before deleting.", result.Text);
        Assert.Equal(Body, File.ReadAllText(note.Path));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ShareAndHistory_ReadOnlyTheSelectedSource(bool stale)
    {
        (NoteInfo note, string id) = Prepare(data, Body, "Selected version", 6);
        Prepare(other, "Other body", "Other version", 7);
        await data.RefreshAsync().WaitAsync(Wait);
        using JournalDirectory directory = Assert.IsType<JournalDirectory>(JournalDirectory.Bind(data.Root));
        string owner = data.Root, secondary = VersionPath(note, id);
        directory.EntryAvailable = path =>
        {
            if (stale && path == secondary)
            {
                owner = other.Root;
            }
            return owner == data.Root;
        };
        using BoundNote link = new(note, directory);
        Assert.True(await link.Bind().WaitAsync(Wait));
        string? version = await data.State!.ReadVersion(link.Target, id).WaitAsync(Wait);
        Assert.Equal(stale ? null : "Selected version", version);
        Assert.Equal(stale ? other.Root : data.Root, owner);
        owner = data.Root;
        secondary = Path.Combine(data.Root, ".attachments", "photo.png");
        string shared = data.Outside("shared.html");
        ActionResult result = await data.Actions!.ShareNote(link.Target, shared, false).WaitAsync(Wait);
        Assert.Equal(stale ? other.Root : data.Root, owner);
        if (stale)
        {
            Assert.NotEqual(ActionKind.Done, result.Kind);
            Assert.False(File.Exists(shared));
        }
        else
        {
            Assert.Equal(ActionKind.Done, result.Kind);
            string html = File.ReadAllText(shared);
            Assert.Contains(Convert.ToBase64String(Image(6)), html);
            Assert.DoesNotContain(Convert.ToBase64String(Image(7)), html);
        }
    }

    [Theory]
    [InlineData("sealed note")]
    [InlineData("sealed note at final removal")]
    [InlineData("sealed version")]
    [InlineData("plain history")]
    [InlineData("new version")]
    public async Task Conversion_VerifiesPublicationAndPlainHistoryCleanup(string change)
    {
        data.Keys = FakeKeyStore.Ready();
        (NoteInfo note, string id) = Prepare(data, Body, "Readable version", 8);
        await data.RefreshAsync().WaitAsync(Wait);
        using JournalDirectory directory = Assert.IsType<JournalDirectory>(JournalDirectory.Bind(data.Root));
        string plain = VersionPath(note, id);
        string sealedNote = Path.ChangeExtension(note.Path, NoteStore.SensitiveExtension);
        string sealedVersion = Path.Combine(NoteHistory.FolderFor(note.Path), NoteHistory.FileName(new NoteVersion(id, default, 0, Name)));
        string? unavailable = null, later = null;
        directory.EntryAvailable = path => path != unavailable;
        directory.RemovalAvailable = path =>
        {
            if (change == "sealed note at final removal" && path == note.Path)
            {
                unavailable = sealedNote;
            }
            return true;
        };
        using BoundNote link = new(note, directory);
        Assert.True(await link.Bind().WaitAsync(Wait));
        bool cleanupEntered = false;
        data.Actions!.BeforePlainHistoryCleanup = () =>
        {
            cleanupEntered = true;
            Assert.False(File.Exists(note.Path));
            unavailable = change switch { "sealed note" => sealedNote, "sealed version" => sealedVersion, "plain history" => plain, _ => null };
            if (change == "new version")
            {
                later = data.State!.HistoryStore.Keep(note.Path, "Later version"u8.ToArray());
            }
        };
        ActionResult result = await data.Actions.MarkSensitive(link.Target, new Confirmation()).WaitAsync(Wait);
        Assert.True(cleanupEntered);
        if (change.StartsWith("sealed", StringComparison.Ordinal))
        {
            Assert.NotEqual(ActionKind.Done, result.Kind);
            Assert.Equal(Body, File.ReadAllText(note.Path));
            Assert.Equal("Readable version", File.ReadAllText(plain));
            Assert.Equal("Readable version", await data.State!.ReadVersion(note.Reference, id).WaitAsync(Wait));
            Assert.False(File.Exists(sealedNote));
            Assert.False(File.Exists(sealedVersion));
        }
        else
        {
            Assert.Equal((ActionKind.Done, ActionReason.PlainHistoryLeft), (result.Kind, result.Reason));
            Assert.False(File.Exists(note.Path));
            Assert.Equal(change == "plain history", File.Exists(plain));
            Assert.Equal(change == "new version" ? "Later version" : "Readable version", File.ReadAllText(VersionPath(note, later ?? id)));
            byte[] machine = data.Keys.MachinePublicKey()!;
            Assert.Equal("\uFEFF" + Body, SealedNote.Open(Name, File.ReadAllBytes(sealedNote), machine, data.Keys.Agree));
            Assert.Equal("Readable version", SealedNote.Open(Name, File.ReadAllBytes(sealedVersion), machine, data.Keys.Agree));
        }
    }

    [Fact]
    public async Task Conversion_CleansTheOriginalHistoryWhenTheConfiguredStoreChanges()
    {
        data.Keys = FakeKeyStore.Ready();
        (NoteInfo note, string id) = Prepare(data, Body, "Selected history", 1);
        (NoteInfo second, string otherId) = Prepare(other, "Independent body", "Independent history", 2);
        await data.RefreshAsync().WaitAsync(Wait);
        using JournalDirectory directory = Assert.IsType<JournalDirectory>(JournalDirectory.Bind(data.Root));
        string configured = data.Root;
        directory.EntryAvailable = path => path != data.Root || configured == data.Root;
        using BoundNote link = new(note, directory);
        Assert.True(await link.Bind().WaitAsync(Wait));
        data.Actions!.BeforePlainHistoryCleanup = () => configured = other.Root;
        ActionResult result = await data.Actions.MarkSensitive(link.Target, new Confirmation()).WaitAsync(Wait);
        Assert.Equal(other.Root, configured);
        Assert.Equal((ActionKind.Done, ActionReason.None), (result.Kind, result.Reason));
        Assert.False(File.Exists(note.Path));
        Assert.False(File.Exists(VersionPath(note, id)));
        byte[] machine = data.Keys.MachinePublicKey()!;
        string sealedVersion = Path.Combine(NoteHistory.FolderFor(note.Path), NoteHistory.FileName(new NoteVersion(id, default, 0, Name)));
        Assert.Equal("Selected history", SealedNote.Open(Name, File.ReadAllBytes(sealedVersion), machine, data.Keys.Agree));
        Assert.Equal("\uFEFF" + Body, SealedNote.Open(Name, File.ReadAllBytes(Path.ChangeExtension(note.Path, ".ctxs")), machine, data.Keys.Agree));
        Assert.Equal("Independent body", File.ReadAllText(second.Path));
        Assert.Equal("Independent history", File.ReadAllText(VersionPath(second, otherId)));
    }

    // 1085 AC-4: a journal-bound note with 50 protected and 50 other versions can be saved, renamed, moved and deleted;
    // the protection and the names go along, and a version can be protected through the binding.
    [Fact]
    public async Task FullHistory_BoundNote_KeepsProtectionAndNames()
    {
        (NoteInfo note, string id) = Prepare(data, Body, "Newest", 1);
        string folder = NoteHistory.FolderFor(note.Path);
        for (int i = 0; i < 50; i++)
        {
            File.WriteAllText(Path.Combine(folder, $"20260101T0000{i:00}000Z!Draft {i}%3F.md"), "kept " + i);
        }
        for (int i = 0; i < 49; i++)
        {
            File.WriteAllText(Path.Combine(folder, $"20260201T0000{i:00}000Z.md"), "other " + i);
        }
        string[] marked = Marked(note);
        await data.RefreshAsync().WaitAsync(Wait);
        using JournalDirectory directory = Assert.IsType<JournalDirectory>(JournalDirectory.Bind(data.Root));
        using BoundNote link = new(note, directory);
        Assert.True(await link.Bind().WaitAsync(Wait));

        ActionResult limit = await data.Actions!.ProtectVersion(link.Target, id, null).WaitAsync(Wait);
        Assert.Equal(DesktopActions.ProtectedLimitText(Name), limit.Text);
        Assert.Equal(ActionKind.Done, (await data.Actions.UnprotectVersion(link.Target, "20260101T000007000Z").WaitAsync(Wait)).Kind);
        Assert.Equal(49, Marked(note).Length);
        Assert.Equal(ActionKind.Done,
            (await data.Actions.ProtectVersion(link.Target, "20260101T000007000Z", "Draft 7?").WaitAsync(Wait)).Kind);
        Assert.Equal(marked, Marked(note));

        EditableNote opened = Assert.IsType<EditableNote>(await link.ReadForEdit().WaitAsync(Wait));
        Assert.Equal(ActionKind.Done, (await data.Actions.SaveNote(opened, "owner:: Edited").WaitAsync(Wait)).Kind);
        Assert.Equal((100, 50), (Directory.GetFiles(folder).Length, Marked(note).Length));

        Assert.Equal(ActionKind.Done, (await data.Actions.RenameNote(link.Target, "Renamed", new Confirmation()).WaitAsync(Wait)).Kind);
        NoteInfo renamed = Assert.Single(data.Notes!.List(), n => n.Name == "Renamed");
        Assert.Equal(marked, Marked(renamed));
        using BoundNote second = new(renamed, directory);
        Assert.True(await second.Bind().WaitAsync(Wait));
        Assert.Equal(ActionKind.Done, (await data.Actions.MoveNote(second.Target, "Destination").WaitAsync(Wait)).Kind);
        NoteInfo moved = Assert.Single(data.Notes.List(), n => n.Name == "Destination/Renamed");
        Assert.Equal(marked, Marked(moved));

        using BoundNote third = new(moved, directory);
        Assert.True(await third.Bind().WaitAsync(Wait));
        Assert.Equal(ActionKind.Done, (await data.Actions.DeleteNote(third.Target, new Confirmation()).WaitAsync(Wait)).Kind);
        Assert.False(Directory.Exists(NoteHistory.FolderFor(moved.Path)));
    }

    // 1085 AC-10: a conversion that fails and is rolled back leaves a named version as it was.
    [Fact]
    public async Task Conversion_RolledBack_KeepsAProtectedVersionAndItsName()
    {
        data.Keys = FakeKeyStore.Ready();
        (NoteInfo note, string id) = Prepare(data, Body, "Readable version", 8);
        string named = NameVersion(note, id);
        await data.RefreshAsync().WaitAsync(Wait);
        using JournalDirectory directory = Assert.IsType<JournalDirectory>(JournalDirectory.Bind(data.Root));
        string sealedVersion = Path.Combine(NoteHistory.FolderFor(note.Path), id + "!~" + Name + ".ctxs");
        string? unavailable = null;
        directory.EntryAvailable = path => path != unavailable;
        using BoundNote link = new(note, directory);
        Assert.True(await link.Bind().WaitAsync(Wait));
        data.Actions!.BeforePlainHistoryCleanup = () =>
        {
            Assert.True(File.Exists(sealedVersion));
            unavailable = sealedVersion;
        };

        ActionResult result = await data.Actions.MarkSensitive(link.Target, new Confirmation()).WaitAsync(Wait);

        Assert.NotNull(unavailable);
        Assert.NotEqual(ActionKind.Done, result.Kind);
        Assert.Equal(Body, File.ReadAllText(note.Path));
        Assert.Equal("Readable version", File.ReadAllText(named));
        Assert.False(File.Exists(sealedVersion));
        NoteVersion kept = Assert.Single((await data.State!.History(link.Target).WaitAsync(Wait)).Versions);
        Assert.Equal((id, true, "Review marker"), (kept.Id, kept.Protected, kept.Name));
    }

    // 1085 AC-10: a failed rename whose copy of a named version can't be removed leaves a .location record that holds the
    // version's name. Sealing removes it when that copy is gone (with or without its folder); while the copy is still
    // there it is reported as before.
    [Theory]
    [InlineData("file gone")]
    [InlineData("folder gone")]
    [InlineData("still there")]
    public async Task Conversion_RemovesAStaleLocationRecordOfANamedVersion(string copy)
    {
        data.Keys = FakeKeyStore.Ready();
        (NoteInfo note, string id) = Prepare(data, Body, "Readable version", 8);
        string named = NameVersion(note, id);
        await data.RefreshAsync().WaitAsync(Wait);
        using JournalDirectory directory = Assert.IsType<JournalDirectory>(JournalDirectory.Bind(data.Root));
        (string left, string record) = await LeaveLocationRecord(directory, note, named);
        CleanUp(left, named, copy);

        using BoundNote again = new(note, directory);
        Assert.True(await again.Bind().WaitAsync(Wait));
        ActionResult result = await data.Actions!.MarkSensitive(again.Target, new Confirmation()).WaitAsync(Wait);

        Assert.Equal(ActionKind.Done, result.Kind);
        Assert.Equal(copy == "still there" ? ActionReason.PlainHistoryLeft : ActionReason.None, result.Reason);
        Assert.Equal(copy == "still there" ? [record] : [], Directory.GetFiles(data.Root, "*.location"));
        Assert.Equal(copy == "still there", File.Exists(left));
        if (copy != "still there")
        {
            AssertNoVersionLeft();
        }
    }

    // 1085 AC-10: the same record, but the note is renamed or moved, itself or with its parent, before it is marked
    // sensitive. The record is found by the old name, so the rename or move already removes it.
    [Theory]
    [InlineData("rename")]
    [InlineData("rename to the same name")]
    [InlineData("move")]
    [InlineData("move with its parent")]
    public async Task Relocation_RemovesAStaleLocationRecord_BeforeALaterConversion(string step)
    {
        data.Keys = FakeKeyStore.Ready();
        (NoteInfo note, string id) = Prepare(data, Body, "Readable version", 8);
        if (step == "move with its parent")
        {
            await data.RefreshAsync().WaitAsync(Wait);
            Assert.Equal(ActionKind.Done, (await data.Actions!.MoveNote(Name, "Destination").WaitAsync(Wait)).Kind);
            note = Assert.Single(data.Notes!.List(), n => n.Name == "Destination/" + Name);
        }
        string named = NameVersion(note, id);
        await data.RefreshAsync().WaitAsync(Wait);
        using (JournalDirectory directory = Assert.IsType<JournalDirectory>(JournalDirectory.Bind(data.Root)))
        {
            (string left, _) = await LeaveLocationRecord(directory, note, named);
            CleanUp(left, named, "folder gone");
        }

        ActionResult relocated = await (step switch
        {
            "rename" => data.Actions!.RenameNote(note.Name, "Other", new Confirmation()),
            "rename to the same name" => data.Actions!.RenameNote(note.Name, "Renamed", new Confirmation()),
            "move" => data.Actions!.MoveNote(note.Name, "Destination"),
            _ => data.Actions!.RenameNote("Destination", "Elsewhere", new Confirmation()),
        }).WaitAsync(Wait);
        string name = step switch
        {
            "rename" => "Other",
            "rename to the same name" => "Renamed",
            "move" => "Destination/" + Name,
            _ => "Elsewhere/" + Name,
        };

        Assert.Equal(ActionKind.Done, relocated.Kind);
        Assert.Empty(Directory.GetFiles(data.Root, "*.location"));
        NoteInfo now = Assert.Single(data.Notes!.List(), n => n.Name == name);
        Assert.True(File.Exists(Path.Combine(NoteHistory.FolderFor(now.Path), Path.GetFileName(named))));
        if (now.Parent is not null)
        {
            // Only a top-level note can be marked sensitive.
            Assert.Equal(ActionKind.Done, (await data.Actions!.MoveNote(name, string.Empty).WaitAsync(Wait)).Kind);
            name = Name;
        }

        ActionResult result = await data.Actions!.MarkSensitive(name, new Confirmation()).WaitAsync(Wait);

        Assert.Equal((ActionKind.Done, ActionReason.None), (result.Kind, result.Reason));
        AssertNoVersionLeft();
    }

    // Fails a rename to Renamed so that a copy of the named version stays there with its .location record.
    private async Task<(string Left, string Record)> LeaveLocationRecord(JournalDirectory directory, NoteInfo note, string named)
    {
        string left = Path.Combine(NoteHistory.FolderFor(Path.Combine(Path.GetDirectoryName(note.Path)!, "Renamed.md")), Path.GetFileName(named));
        // The note can't be removed, and the version already taken away can't come back under its own name.
        directory.RemovalAvailable = path => path != note.Path;
        directory.RecoveryAvailable = path => path != named;
        using (BoundNote link = new(note, directory))
        {
            Assert.True(await link.Bind().WaitAsync(Wait));
            ActionResult failed = await data.Actions!.RenameNote(link.Target, "Renamed", new Confirmation()).WaitAsync(Wait);
            Assert.NotEqual(ActionKind.Done, failed.Kind);
        }
        string record = Assert.Single(Directory.GetFiles(data.Root, "*.location"),
            p => File.ReadAllText(p).Contains("Review marker", StringComparison.Ordinal));
        Assert.True(File.Exists(left));
        directory.RemovalAvailable = directory.RecoveryAvailable = null;
        return (left, record);
    }

    // Clears what the failed rename left; copy says what happens to the version it left behind.
    private void CleanUp(string left, string named, string copy)
    {
        // The user copies the version back and removes the kept files, as the red line says.
        File.Copy(left, named, overwrite: true);
        foreach (string kept in Directory.GetFiles(data.Root, ".*.tmp*", SearchOption.AllDirectories))
        {
            File.Delete(kept);
        }
        File.Delete(Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(left)!)!)!, "Renamed.md"));
        if (copy != "still there")
        {
            File.Delete(left);
        }
        if (copy == "folder gone")
        {
            Directory.Delete(Path.GetDirectoryName(left)!);
        }
    }

    // Neither the version's name nor its text is readable anywhere in the data folder.
    private void AssertNoVersionLeft()
    {
        foreach (string path in Directory.EnumerateFiles(data.Root, "*", SearchOption.AllDirectories))
        {
            Assert.DoesNotContain("Review marker", path, StringComparison.Ordinal);
            Assert.True(File.ReadAllBytes(path).AsSpan().IndexOf("Review marker"u8) < 0, path);
            Assert.True(File.ReadAllBytes(path).AsSpan().IndexOf("Readable version"u8) < 0, path);
        }
    }

    // Protects the version and names it, as the History panel does; returns its new path.
    private static string NameVersion(NoteInfo note, string id)
    {
        string named = Path.Combine(NoteHistory.FolderFor(note.Path), id + "!Review marker.md");
        File.Move(VersionPath(note, id), named);
        return named;
    }

    private static string[] Marked(NoteInfo note) => Directory.GetFiles(NoteHistory.FolderFor(note.Path))
        .Select(p => Path.GetFileName(p)).Where(n => n.Contains('!', StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToArray();
}
