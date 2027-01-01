using System.Text;

namespace Context;

/// <summary>
/// A note file in the store: its name, last-write time and path. A top-level note's name is its file name without
/// <c>.md</c>; a subpage's name is its parent's name, <c>/</c> and its own title (<c>Meetings/Meeting 1</c>).
/// </summary>
internal sealed record NoteInfo
{
    public NoteInfo(string name, DateTime modified, string path)
    {
        Name = name;
        Modified = modified;
        Path = path;
        int slash = name.LastIndexOf('/');
        Title = slash < 0 ? name : name[(slash + 1)..];
        Parent = slash < 0 ? null : name[..slash];
    }

    /// <summary>The full name: the titles from the top level down, joined with <c>/</c> on every OS.</summary>
    public string Name { get; }

    /// <summary>The last segment of <see cref="Name"/>: the file name without <c>.md</c>.</summary>
    public string Title { get; }

    /// <summary>The parent's full name, or <c>null</c> for a top-level note.</summary>
    public string? Parent { get; }

    /// <summary>The file's last-write time, local time.</summary>
    public DateTime Modified { get; }

    /// <summary>The full path of the file: directly inside the store's root, or inside its parent's child folder.</summary>
    public string Path { get; }

    public NoteReference Reference => NoteReference.ForFile(Name, Path);
}

/// <summary>An opened note: its name and the file's text.</summary>
internal sealed record Note
{
    public Note(string name, string text)
    {
        Name = name;
        Text = text;
    }

    public string Name { get; }

    public string Text { get; }
}

/// <summary>Thrown by <see cref="NoteStore.Create"/> when a note with the same name (ignoring case) exists.</summary>
internal sealed class NoteExistsException : IOException
{
    public NoteExistsException(string name)
        : base($"Note {name} already exists.")
    {
        Name = name;
    }

    public string Name { get; }
}

/// <summary>
/// Thrown by <see cref="NoteStore.Save"/> in create-only mode when a plain note with that name (ignoring case)
/// exists, also one that appeared between the check and the move. <see cref="Name"/> is that note's name.
/// </summary>
internal sealed class NoteTakenException : IOException
{
    public NoteTakenException(string name)
        : base($"Note {name} already exists.")
    {
        Name = name;
    }

    public string Name { get; }
}

/// <summary>
/// Thrown by <see cref="NoteStore.CreateChild(string, string)"/>, <see cref="NoteStore.Rename"/>,
/// <see cref="NoteStore.Move(NoteReference, NoteReference?)"/> and <see cref="NoteStore.Delete(NoteReference, bool, bool)"/>
/// (without a journal edit) when the re-check right before a write, move or delete finds that a folder on the way or
/// the note's file changed since the check: a link, a file or nothing where a real folder or a plain file was. Whatever
/// was moved or created before is put back first. <see cref="Name"/> is the note's name.
/// </summary>
internal sealed class NoteChangedException : IOException
{
    public NoteChangedException(string name)
        : base($"{name} changed on disk.")
    {
        Name = name;
    }

    public string Name { get; }
}

/// <summary>
/// Thrown by <see cref="NoteStore.ReadImport"/> when the source is empty or not a regular file (a FIFO, a device, a link
/// (job 927)).
/// Not an <see cref="IOException"/>, so it is never taken for an ordinary read error. The message is fixed.
/// </summary>
internal sealed class SpecialImportFileException : Exception
{
    public SpecialImportFileException()
        : base("Empty or special file.")
    {
    }
}

/// <summary>
/// Markdown notes kept as <c>*.md</c> files in one root folder. A note's title is its file name without
/// <c>.md</c>. The subpages of <c>X.md</c> are the <c>*.md</c> files in the folder <c>X/</c> next to it, to any
/// depth. The files are the source of truth; nothing else is stored.
/// </summary>
internal sealed class NoteStore
{
    /// <summary>The longest title <see cref="Create"/> accepts.</summary>
    public const int MaxTitleLength = 100;

    /// <summary>The longest full name (<c>Parent/Title</c>) a subpage can have; a longer one is not listed.</summary>
    public const int MaxNameLength = 400;

    private const string Extension = ".md";

    /// <summary>The extension of a sensitive note's sealed file (<c>&lt;Title&gt;.ctxs</c>).</summary>
    public const string SensitiveExtension = ".ctxs";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly byte[] Utf8Bom = [0xEF, 0xBB, 0xBF];

    private readonly string root;

    /// <param name="root">The folder notes live in.</param>
    public NoteStore(string root)
    {
        this.root = Path.GetFullPath(root);
        IgnoresCase = ProbeIgnoresCase;
        IgnoresNormalization = OperatingSystem.IsMacOS;
        SameEntry = DefaultSameEntry;
    }

    /// <summary>The folder notes live in.</summary>
    public string Root => root;

    /// <summary>The <c>Context</c> folder in the user's app data folder.</summary>
    public static string DefaultFolder() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Context");

    /// <summary>
    /// Trims <paramref name="title"/>, then keeps removing a trailing <c>.md</c> (ignoring case) and
    /// trimming again until it no longer ends in <c>.md</c>. Only ever removes characters, so the
    /// result must still go through <see cref="ValidateTitle"/>.
    /// </summary>
    public static string NormalizeTitle(string title)
    {
        string normalized = title.Trim();
        while (normalized.EndsWith(Extension, StringComparison.OrdinalIgnoreCase))
        {
            normalized = normalized[..^Extension.Length].Trim();
        }

        return normalized;
    }

    /// <summary>
    /// Checks a note title. Returns <c>null</c> if it is valid, otherwise a short plain-text reason
    /// (not markup). A valid title is non-blank, at most <see cref="MaxTitleLength"/> characters,
    /// does not start with <c>.</c>, and has no <c>/</c>, <c>\</c>, <c>:</c>, control character
    /// or <see cref="Path.GetInvalidFileNameChars"/> character, so it is always a single file name
    /// inside the root. On every OS, so notes stay usable on Windows too, it also must not end with
    /// <c>.</c> or a space, and the part before its first <c>.</c> (trailing spaces removed) must not
    /// be a name Windows reserves (<c>CON</c>, <c>PRN</c>, <c>AUX</c>, <c>NUL</c>, <c>COM1</c>-<c>COM9</c>,
    /// <c>LPT1</c>-<c>LPT9</c>, also with superscript digits), ignoring case. The checks run in that
    /// order and the first failing one gives the message. Right after the control-character check, a title with an
    /// invisible character (<see cref="SafeText.IsInvisible"/>) is refused too, so a new name can't look like another.
    /// </summary>
    public static string? ValidateTitle(string title) => CheckTitle(title, refuseInvisible: true);

    /// <summary>
    /// The checks of <see cref="ValidateTitle"/> without the invisible-character check: for a name that is
    /// already on disk and is only read or kept (listings, an existing note that is saved, moved or gets subpages), so
    /// notes made before that check still open. Every new name and every rename goes through
    /// <see cref="ValidateTitle"/>.
    /// </summary>
    public static string? ValidateStoredTitle(string title) => CheckTitle(title, refuseInvisible: false);

    private static string? CheckTitle(string title, bool refuseInvisible)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return "A note needs a title.";
        }

        if (title.Length > MaxTitleLength)
        {
            return $"A note title can be at most {MaxTitleLength} characters.";
        }

        if (title.StartsWith('.'))
        {
            return "A note title can't start with a dot.";
        }

        char[] invalid = Path.GetInvalidFileNameChars();
        foreach (char c in title)
        {
            if (c is '/' or '\\' or ':' || char.IsControl(c) || Array.IndexOf(invalid, c) >= 0)
            {
                return "A note title can't contain / \\ : or control characters.";
            }
        }

        if (refuseInvisible && SafeText.HasInvisible(title))
        {
            return "A note title can't contain invisible characters.";
        }

        if (title.EndsWith('.') || title.EndsWith(' '))
        {
            return "A note title can't end with a dot or a space.";
        }

        int dot = title.IndexOf('.');
        string stem = (dot < 0 ? title : title[..dot]).TrimEnd(' ');
        if (DeviceNames.Reserved.Contains(stem))
        {
            return "A note title can't be a name Windows reserves (CON, PRN, AUX, NUL, COM1-9, LPT1-9).";
        }

        return null;
    }

    /// <summary>
    /// Creates <c>&lt;root&gt;/&lt;title&gt;.md</c> containing <c># &lt;title&gt;\n</c> (UTF-8, no BOM),
    /// creating the root folder if needed. Never overwrites: throws <see cref="ArgumentException"/>
    /// for an invalid title and <see cref="NoteExistsException"/> if the note exists (ignoring case).
    /// The title is normalized first (<see cref="NormalizeTitle"/>), so <c>x.md</c> creates <c>x.md</c>.
    /// </summary>
    public NoteInfo Create(string title)
    {
        title = NormalizeTitle(title);
        string? error = ValidateTitle(title);
        if (error is not null)
        {
            throw new ArgumentException(error, nameof(title));
        }

        if (List().Any(n => string.Equals(n.Name, title, StringComparison.OrdinalIgnoreCase)) || IsSensitiveName(title))
        {
            throw new NoteExistsException(title);
        }

        PrivateFile.CreateFolder(root);
        string path = Path.Combine(root, title + Extension);
        byte[] content = Utf8NoBom.GetBytes($"# {title}\n");
        try
        {
            using FileStream stream = PrivateFile.OpenNew(path);
            stream.Write(content);
        }
        catch (IOException) when (File.Exists(path))
        {
            // Created by someone else between the check and CreateNew.
            throw new NoteExistsException(title);
        }

        return new NoteInfo(title, File.GetLastWriteTime(path), path);
    }

    /// <summary>
    /// Creates the subpage <paramref name="title"/> of the note <paramref name="parent"/> (found like
    /// <see cref="TryFind"/>, never used as a path): <c>&lt;parent folder&gt;/&lt;title&gt;.md</c> containing
    /// <c># &lt;title&gt;\n</c> (UTF-8, no BOM, <see cref="FileMode.CreateNew"/>), creating the parent's child folder
    /// if needed. The title is normalized and validated like <see cref="Create"/>, so a <c>/</c> is refused. Throws
    /// <see cref="NoteExistsException"/> when a sibling has that title (ignoring case) and
    /// <see cref="ArgumentException"/> for an invalid title, a full name over <see cref="MaxNameLength"/>, a parent
    /// below the top-level <c>calendar</c> note, or a missing parent.
    /// </summary>
    public NoteInfo CreateChild(string parent, string title) => CreateChild(parent, title, string.Empty);

    /// <summary>
    /// Like <see cref="CreateChild(string, string)"/>, with <paramref name="body"/> written right after the
    /// <c># &lt;title&gt;\n</c> line (an empty body gives the plain heading).
    /// </summary>
    public NoteInfo CreateChild(string parent, string title, string body) => CreateChild((NoteReference)parent, title, body);

    /// <summary>
    /// Like <see cref="CreateChild(string, string, string)"/>, with the first line <c># &lt;heading&gt;\n</c> instead of
    /// the title (job 1065). Throws <see cref="ArgumentException"/> for a heading of more than one line.
    /// </summary>
    public NoteInfo CreateChild(string parent, string title, string body, string heading) =>
        CreateChild((NoteReference)parent, title, body, heading);

    internal NoteInfo CreateChild(NoteReference parent, string title, string body = "", string? heading = null)
    {
        if (heading is not null && heading.AsSpan().ContainsAny('\r', '\n'))
        {
            throw new ArgumentException("The heading must be one line.", nameof(heading));
        }

        title = NormalizeTitle(title);
        string? error = ValidateTitle(title);
        if (error is not null)
        {
            throw new ArgumentException(error, nameof(title));
        }

        List<Entry> entries = ListEntries();
        Entry owner = FindEntry(entries, parent) ?? throw new ArgumentException($"No note called {parent.Name.Trim()}.", nameof(parent));
        CheckCanHoldSubpages(owner);
        string name = owner.Note.Name + "/" + title;
        if (name.Length > MaxNameLength)
        {
            throw new ArgumentException(NameTooLongText, nameof(title));
        }

        if (HasSibling(entries, owner.Note.Name, title, except: null))
        {
            throw new NoteExistsException(name);
        }

        string folder = ChildFolderFor(owner);
        RequirePlainNote(owner.Note.Path, owner.Note.Name);
        bool created = !Directory.Exists(folder);
        PrivateFile.CreateFolder(folder);
        string path = Path.Combine(folder, title + Extension);
        byte[] content = Utf8NoBom.GetBytes($"# {heading ?? title}\n" + body);
        try
        {
            try
            {
                BeforeChildWrite?.Invoke();
                // Re-checked right before the write: nothing is ever written through a swapped-in link.
                RequirePlainNote(owner.Note.Path, owner.Note.Name);
                RequireRealFolder(folder, owner.Note.Name);
                using FileStream stream = PrivateFile.OpenNew(path);
                stream.Write(content);
            }
            catch (IOException e) when (e is not NoteChangedException && File.Exists(path))
            {
                // Created by someone else between the check and CreateNew.
                throw new NoteExistsException(name);
            }
        }
        catch (Exception) when (created)
        {
            RemoveIfEmptyInside(folder);
            throw;
        }

        return new NoteInfo(name, File.GetLastWriteTime(path), path);
    }

    /// <summary>
    /// Renames the note called <paramref name="name"/> (found like <see cref="TryFind"/>, never used as a path): only
    /// its last segment changes to <paramref name="newTitle"/>, normalized and validated like <see cref="Create"/>
    /// (throws <see cref="ArgumentException"/> with the <see cref="ValidateTitle"/> text); the parent stays. Throws
    /// <see cref="NoteExistsException"/> when a sibling has that title, ignoring case (at the top level also a
    /// sensitive note); a case-only rename of the same note is allowed. The file is moved with
    /// <c>File.Move(..., overwrite: false)</c>, so its bytes (including the <c># Title</c> line) stay as they were, and
    /// its child folder moves with it, never over another folder (when that fails the file is moved back). Throws
    /// <see cref="ArgumentException"/> when a subpage's new full name would be over <see cref="MaxNameLength"/>.
    /// With <see cref="BackupPaths"/> set, the note's Logseq-notation backup copies (its own and its subpages') move to
    /// the new path afterwards (<see cref="MoveBackupCopies"/>).
    /// Returns the renamed note, the note itself when the title is exactly its name (nothing is written), or
    /// <c>null</c> when <paramref name="name"/> names no note.
    /// </summary>
    public NoteInfo? Rename(NoteReference name, string newTitle)
    {
        string title = NormalizeTitle(newTitle);
        string? error = ValidateTitle(title);
        if (error is not null)
        {
            throw new ArgumentException(error, nameof(newTitle));
        }

        List<Entry> entries = ListEntries();
        Entry? source = FindEntry(entries, name);
        if (source is null)
        {
            return null;
        }

        if (string.Equals(source.Note.Title, title, StringComparison.Ordinal))
        {
            return source.Note;
        }

        string? parent = source.Note.Parent;
        string newName = parent is null ? title : parent + "/" + title;
        CheckSubtreeFits(entries, source, newName, parent);
        if (HasSibling(entries, parent, title, except: source) || (parent is null && IsSensitiveName(title)))
        {
            throw new NoteExistsException(newName);
        }

        string folder = Path.GetDirectoryName(source.Note.Path) ?? root;
        string target = Path.Combine(folder, title + Extension);
        bool caseOnly = string.Equals(source.Note.Title, title, StringComparison.OrdinalIgnoreCase);
        using NoteFileEdit? edit = name.BeginEdit();
        MoveTree(source, target, Path.Combine(folder, title), newName, caseOnly, edit);
        edit?.Commit();
        edit?.RemoveEmpty(NoteHistory.FolderFor(source.Note.Path));
        MoveBackupCopies(source.Note.Path, target);
        return new NoteInfo(newName, edit is null ? File.GetLastWriteTime(target) : source.Note.Modified, target);
    }

    /// <summary>
    /// Moves the note called <paramref name="name"/> (found like <see cref="TryFind"/>) and its subpages under the note
    /// <paramref name="newParent"/> (also found like <see cref="TryFind"/>, never used as a path), or to the top level
    /// when that is null or blank. Neither the file nor the child folder overwrites anything; when moving the child
    /// folder fails, the file is moved back and the exception propagates. Throws <see cref="ArgumentException"/> for a
    /// missing parent, a move under the note itself or one of its subpages, a move below the top-level
    /// <c>calendar</c> note and a full name over <see cref="MaxNameLength"/>, and <see cref="NoteExistsException"/>
    /// when a note at the new place has the same title (ignoring case; at the top level also a sensitive note).
    /// With <see cref="BackupPaths"/> set, the note's Logseq-notation backup copies (its own and its subpages') move to
    /// the new path afterwards (<see cref="MoveBackupCopies"/>).
    /// Returns the moved note, the note itself when it is already there (nothing is written), or <c>null</c> when
    /// <paramref name="name"/> names no note.
    /// </summary>
    public NoteInfo? Move(NoteReference name, NoteReference? newParent)
    {
        string? from = BackupPaths is null ? null : FindEntry(ListEntries(), name)?.Note.Path;
        using NoteFileEdit? edit = name.BeginEdit();
        NoteInfo? result = Move(name, newParent, edit);
        if (result is not null)
        {
            edit?.Commit();
            if (name.SelectedPath is { } original && original != result.Path)
            {
                edit!.RemoveEmpty(NoteHistory.FolderFor(original));
                edit.RemoveEmpty(Path.GetDirectoryName(NoteHistory.FolderFor(original))!);
                RemoveOldLevel(original, edit);
            }
            if (from is not null)
            {
                MoveBackupCopies(from, result.Path);
            }
        }
        return result;
    }

    internal NoteInfo? Move(NoteReference name, NoteReference? newParent, NoteFileEdit? edit, byte[]? rewritten = null,
        IReadOnlyList<NoteVersion>? preservedVersions = null)
    {
        List<Entry> entries = ListEntries();
        Entry? source = FindEntry(entries, name);
        if (source is null)
        {
            return null;
        }

        Entry? owner = null;
        if (newParent is { } requested && !string.IsNullOrWhiteSpace(requested.Name))
        {
            owner = FindEntry(entries, requested)
                ?? throw new ArgumentException($"No note called {requested.Name.Trim()}.", nameof(newParent));
            if (ReferenceEquals(owner, source) || IsBelow(owner.Note.Name, source.Note.Name))
            {
                throw new ArgumentException("A note can't move under itself or one of its subpages.", nameof(newParent));
            }

            CheckCanHoldSubpages(owner);
            string? error = ValidateStoredTitle(source.Note.Title);
            if (error is not null)
            {
                throw new ArgumentException(error, nameof(name));
            }
        }

        string? parent = owner?.Note.Name;
        if (string.Equals(parent, source.Note.Parent, StringComparison.Ordinal))
        {
            return source.Note;
        }

        string title = source.Note.Title;
        string newName = parent is null ? title : parent + "/" + title;
        CheckSubtreeFits(entries, source, newName, parent);
        if (HasSibling(entries, parent, title, except: source) || (parent is null && IsSensitiveName(title)))
        {
            throw new NoteExistsException(newName);
        }

        string folder = owner is null ? root : ChildFolderFor(owner);
        string target = Path.Combine(folder, title + Extension);
        if (edit is not null)
        {
            if (owner is not null)
            {
                edit.Expect(owner.Note.Path);
            }
            edit.EnsureFolder(folder);
            MoveTree(source, target, Path.Combine(folder, title), newName, false, edit, rewritten, preservedVersions);
            return new NoteInfo(newName, source.Note.Modified, target);
        }
        bool created = !Directory.Exists(folder);
        PrivateFile.CreateFolder(folder);
        try
        {
            MoveTree(source, target, Path.Combine(folder, title), newName, caseOnly: false, null);
        }
        catch (Exception) when (created)
        {
            RemoveIfEmptyInside(folder);
            throw;
        }

        RemoveOldLevel(source.Note.Path, null);
        return new NoteInfo(newName, File.GetLastWriteTime(target), target);
    }

    /// <summary>The number of notes below the note called <paramref name="name"/> (0 when it names no note).</summary>
    public int Descendants(NoteReference name)
    {
        List<Entry> entries = ListEntries();
        Entry? match = FindEntry(entries, name);
        return match is null ? 0 : entries.Count(e => IsBelow(e.Note.Name, match.Note.Name));
    }

    /// <summary>
    /// Deletes the note called <paramref name="name"/> (found like <see cref="TryFind"/>, so only a file
    /// <see cref="List"/> returns) and every subpage below it that <see cref="List"/> reports, then removes the child
    /// folders that are now empty (any other file keeps its folder), and returns true; or returns false and deletes
    /// nothing when no note matches. With <paramref name="removeHistory"/> the kept versions of every deleted note go
    /// too (<see cref="NoteHistory.RemoveHistory"/>, with a <c>.history</c> folder that is then empty, and the sealed
    /// versions a former sensitive note kept unless a sensitive note with that stem owns them); otherwise they
    /// stay, and so does a child folder that still holds a <c>.history</c>. With <paramref name="removeAttachments"/>
    /// the <c>.attachments</c> folder inside every deleted child folder goes too (only a real folder, never through a
    /// link), so an emptied child folder is removed; the attachments of the note's own level are left to
    /// <see cref="NoteAttachments.RemoveUnlinked"/>. With <see cref="BackupPaths"/> set, the Logseq-notation backup
    /// copy of every deleted note (<c>.migrations/todo-logseq-backup/&lt;relative path&gt;</c>, subpages included) goes
    /// too once the note files are gone, with the backup folders that are then empty (<see cref="TodoBackupCopies"/>);
    /// a copy that can't be removed never fails the delete.
    /// </summary>
    public bool Delete(NoteReference name, bool removeHistory = false, bool removeAttachments = false)
    {
        using NoteFileEdit? edit = name.BeginEdit();
        return Delete(name, removeHistory, removeAttachments, edit);
    }

    internal bool Delete(NoteReference name, bool removeHistory, bool removeAttachments, NoteFileEdit? edit,
        IReadOnlyList<string>? linked = null, IReadOnlyDictionary<string, IReadOnlyList<NoteVersion>>? confirmedHistories = null) =>
        Delete(name, removeHistory, removeAttachments, edit, linked, confirmedHistories, out _);

    /// <summary>
    /// Deletes like <see cref="Delete(NoteReference, bool, bool)"/>; <paramref name="backupLeft"/> is true when a
    /// deleted note's backup copy could not be removed (#602).
    /// </summary>
    internal bool Delete(NoteReference name, bool removeHistory, bool removeAttachments, NoteFileEdit? edit,
        IReadOnlyList<string>? linked, IReadOnlyDictionary<string, IReadOnlyList<NoteVersion>>? confirmedHistories,
        out bool backupLeft)
    {
        backupLeft = false;
        List<Entry> entries = ListEntries();
        Entry? match = FindEntry(entries, name);
        if (match is null)
        {
            return false;
        }

        List<Entry> subtree = entries.Where(e => ReferenceEquals(e, match) || IsBelow(e.Note.Name, match.Note.Name)).ToList();
        if (confirmedHistories is not null && (confirmedHistories.Count != subtree.Count
            || subtree.Any(e => !confirmedHistories.ContainsKey(e.Note.Path))))
        {
            throw new IOException("The subpages changed.");
        }
        if (edit is not null)
        {
            DeleteSelected(subtree, match.Note, removeHistory, removeAttachments, edit, linked ?? [], confirmedHistories);
            backupLeft = RemoveBackupCopies(subtree.Select(e => e.Note.Path));
            return true;
        }
        if (removeHistory)
        {
            foreach (Entry entry in subtree)
            {
                NoteHistory.RequirePlainOwner(entry.Note.Path, null);
            }
        }
        BeforeDeleteFiles?.Invoke();
        // Re-checked right before the deletes: nothing is ever deleted through a swapped-in link.
        foreach (Entry entry in subtree)
        {
            RequirePlainNote(entry.Note.Path, match.Note.Name);
            if (entry.ChildFolder is not null)
            {
                RequireRealFolder(entry.ChildFolder, match.Note.Name);
            }
        }

        foreach (Entry entry in subtree.OrderByDescending(e => e.Note.Name.Length))
        {
            RequirePlainNote(entry.Note.Path, match.Note.Name);
            if (removeHistory)
            {
                // A former sensitive note's sealed versions go too, unless a sensitive note with that stem owns them.
                NoteHistory.Remove(entry.Note.Path, NoteHistory.HasSameStemNote(entry.Note.Path, SensitiveExtension) ? Extension : null);
            }

            File.Delete(entry.Note.Path);
        }

        BeforeDeleteFolders?.Invoke();
        foreach (string folder in subtree.Select(e => e.ChildFolder).OfType<string>().OrderByDescending(f => f.Length))
        {
            // Re-checked right before each cleanup, the folder itself included: never through a swapped-in link.
            if (!IsRealFolderChain(folder))
            {
                // The folder or one on the way changed: what is inside stays.
                continue;
            }

            if (removeAttachments)
            {
                RemoveAttachmentsFolder(Path.Combine(folder, NoteAttachments.FolderName));
            }

            RemoveIfEmpty(folder);
        }

        backupLeft = RemoveBackupCopies(subtree.Select(e => e.Note.Path));
        return true;
    }

    private void DeleteSelected(List<Entry> subtree, NoteInfo selected, bool history, bool attachments, NoteFileEdit edit,
        IReadOnlyList<string> linked, IReadOnlyDictionary<string, IReadOnlyList<NoteVersion>>? confirmedHistories)
    {
        List<string> files = [];
        Dictionary<string, IReadOnlyList<NoteVersion>> histories = new(StringComparer.Ordinal);
        HashSet<string> folders = new(StringComparer.Ordinal);
        HashSet<string> confirmed = subtree.Select(entry => entry.Note.Path).ToHashSet(StringComparer.Ordinal);
        ILookup<string?, string> childrenByParent = subtree.ToLookup(e => e.Note.Parent, e => e.Note.Path, StringComparer.Ordinal);
        foreach (Entry entry in subtree)
        {
            files.Add(entry.Note.Path);
            _ = edit.ReadOriginal(entry.Note.Path, MaxEditBytes, entry.Note.Path);
            if (history)
            {
                string folder = NoteHistory.FolderFor(entry.Note.Path);
                histories[entry.Note.Path] = confirmedHistories?[entry.Note.Path] ?? NoteHistory.ListVersions(entry.Note.Path, edit, Extension);
                foreach (NoteVersion version in histories[entry.Note.Path])
                {
                    _ = edit.ReadOriginal(Path.Combine(folder, NoteHistory.FileName(version)), NoteHistory.MaxVersionBytes, entry.Note.Path);
                }
                folders.Add(folder);
                folders.Add(Path.GetDirectoryName(folder)!);
            }
            if (entry.ChildFolder is { } children)
            {
                edit.Expect(children, true);
                folders.Add(children);
                if (attachments && !HasOtherPage(children))
                {
                    CollectAttachments(Path.Combine(children, NoteAttachments.FolderName));
                    edit.BeforeCommit(() =>
                    {
                        if (HasOtherPage(children))
                        {
                            throw new IOException("The subpages changed.");
                        }
                    });
                }
            }
        }
        foreach (string path in files)
        {
            edit.Expect(path);
        }
        BeforeDeleteFiles?.Invoke();
        edit.Verify();
        CheckSubpages(staged: false);
        foreach (string path in files)
        {
            edit.Discard(path);
        }
        foreach ((string path, IReadOnlyList<NoteVersion> kept) in histories)
        {
            edit.BeforeCommit(() =>
            {
                if (!NoteHistory.ListVersions(path, edit, Extension).SequenceEqual(kept))
                {
                    throw new NoteHistoryException();
                }
            }, () => RetirePlainVersions(path, kept, edit));
        }
        edit.BeforeCommit(() => CheckSubpages(staged: true));
        edit.AfterRetirement(() => CheckSubpages(staged: true));
        NoteAttachments.DiscardUnlinked(selected, linked, edit);
        edit.Commit();
        foreach (string path in histories.Keys)
        {
            RemoveFormerSealedVersions(path);
        }
        edit.RemoveEmpty(Path.Combine(Path.GetDirectoryName(selected.Path)!, NoteAttachments.FolderName));
        foreach (string folder in folders.OrderByDescending(f => f.Length))
        {
            edit.RemoveEmpty(folder);
        }

        bool HasOtherPage(string level) => edit.List(level).Any(e => !e.Directory
            && (e.Name.EndsWith(Extension, StringComparison.OrdinalIgnoreCase) || e.Name.EndsWith(SensitiveExtension, StringComparison.OrdinalIgnoreCase))
            && !confirmed.Contains(Path.Combine(level, e.Name)));

        void CheckSubpages(bool staged)
        {
            foreach (Entry entry in subtree)
            {
                string? folder = SelectedChildFolder(entry.Note, edit);
                if (folder != entry.ChildFolder)
                {
                    throw new IOException("The subpage folder changed.");
                }
                if (folder is not null)
                {
                    HashSet<string> pages = PagesIn(folder, entry.Note.Name, edit).Select(p => p.Path).ToHashSet(StringComparer.Ordinal);
                    if (staged ? pages.Count != 0 : !pages.SetEquals(childrenByParent[entry.Note.Name]))
                    {
                        throw new IOException("The subpages changed.");
                    }
                }
            }
        }

        void CollectAttachments(string folder)
        {
            if (!edit.Exists(folder, true))
            {
                return;
            }
            folders.Add(folder);
            foreach (NoteFileEntry item in edit.List(folder))
            {
                string path = Path.Combine(folder, item.Name);
                if (item.Directory)
                {
                    CollectAttachments(path);
                }
                else
                {
                    files.Add(path);
                }
            }
        }
    }

    /// <summary>
    /// The folder that holds the subpages of the note <paramref name="parent"/> (found like <see cref="TryFind"/>), or
    /// the root for null or blank: where a note moved there is stored. Throws <see cref="ArgumentException"/> when
    /// <paramref name="parent"/> names no note or can't have subpages (like <see cref="Move"/>).
    /// </summary>
    internal string LevelFolder(NoteReference? parent)
    {
        if (parent is not { } requested || string.IsNullOrWhiteSpace(requested.Name))
        {
            return root;
        }

        Entry owner = FindEntry(ListEntries(), requested)
            ?? throw new ArgumentException($"No note called {requested.Name.Trim()}.", nameof(parent));
        CheckCanHoldSubpages(owner);
        return ChildFolderFor(owner);
    }

    /// <summary>
    /// Every note: the top-level <c>*.md</c> files in the root and, after each, its subpages, depth first. Siblings are
    /// sorted by title ignoring case, then exactly. The subpages of a note are the <c>*.md</c> files in the folder next
    /// to it whose name equals its title (exact case first, then ignoring case). A folder that is a link or reparse
    /// point, starts with <c>.</c>, is the top-level <c>calendar</c> folder or has no matching note is never read; a
    /// subpage whose title fails <see cref="ValidateStoredTitle"/> or whose full name is over <see cref="MaxNameLength"/> is
    /// left out; at the top level a file whose name starts with <c>.</c> is left out too. A missing root lists as empty
    /// and is not created.
    /// </summary>
    public IReadOnlyList<NoteInfo> List() => ListEntries().Select(e => e.Note).ToList();

    /// <summary>
    /// Every sensitive note: the top-level <c>*.ctxs</c> files in the root, sorted like <see cref="List"/>. The name is
    /// the file name without <c>.ctxs</c>. The files are sealed by the desktop app; this class never reads their
    /// content. A missing root lists as empty and is not created.
    /// </summary>
    public IReadOnlyList<NoteInfo> ListSensitive()
    {
        if (!Directory.Exists(root))
        {
            return [];
        }

        return Files(root, SensitiveExtension)
            .Where(p => string.Equals(Path.GetExtension(p), SensitiveExtension, StringComparison.OrdinalIgnoreCase))
            .Select(p => new NoteInfo(Path.GetFileNameWithoutExtension(p), File.GetLastWriteTime(p), p))
            .Where(n => n.Name.Length > 0)
            .OrderBy(n => n.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(n => n.Name, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// Finds the sensitive note called <paramref name="name"/> (trimmed): an exact match in
    /// <see cref="ListSensitive"/> first, then one ignoring case. The name is never turned into a path.
    /// </summary>
    public bool TryFindSensitive(NoteReference name, out NoteInfo? match)
    {
        if (name.Sensitive is bool sensitive)
        {
            match = sensitive ? ListSensitive().FirstOrDefault(name.Matches) : null;
            return match is not null;
        }
        match = null;
        string wanted = name.Name.Trim();
        if (wanted.Length == 0)
        {
            return false;
        }

        match = Find(ListSensitive(), wanted);
        return match is not null;
    }

    /// <summary>
    /// Deletes the sensitive note <see cref="TryFindSensitive"/> finds for <paramref name="name"/> and returns true,
    /// or returns false and deletes nothing when there is none. Never deletes a <c>.md</c> note. With
    /// <paramref name="removeHistory"/> its kept versions (<c>.history/&lt;Title&gt;/</c>) go too; otherwise they stay.
    /// </summary>
    public bool DeleteSensitive(NoteReference name, bool removeHistory = false) => DeleteSensitive(name, removeHistory, out _);

    /// <summary>
    /// Deletes a sensitive note like <see cref="DeleteSensitive(NoteReference, bool)"/>. With
    /// <paramref name="removeHistory"/> its sealed versions go first (a failure throws and deletes nothing), then the
    /// note, then the plain <c>.md</c> versions it kept before it was marked sensitive, unless a plain note with the
    /// same file stem owns them. <paramref name="plainHistoryLeft"/> lists the plain versions that could not be
    /// removed (the history folder itself when it can't be checked); it is empty when none are left.
    /// </summary>
    public bool DeleteSensitive(NoteReference name, bool removeHistory, out IReadOnlyList<string> plainHistoryLeft) =>
        DeleteSensitive(name, removeHistory, out plainHistoryLeft, out _);

    /// <summary>
    /// Deletes a sensitive note like <see cref="DeleteSensitive(NoteReference, bool, out IReadOnlyList{string})"/>.
    /// With <see cref="BackupPaths"/> set, its Logseq-notation backup copy <c>&lt;stem&gt;.md</c> (from before it was
    /// sealed) goes too, unless a plain note with that stem owns it (#602); <paramref name="backupLeft"/> is true when
    /// that copy could not be removed.
    /// </summary>
    internal bool DeleteSensitive(NoteReference name, bool removeHistory, out IReadOnlyList<string> plainHistoryLeft,
        out bool backupLeft)
    {
        plainHistoryLeft = [];
        backupLeft = false;
        if (!TryFindSensitive(name, out NoteInfo? match) || match is null)
        {
            return false;
        }

        if (removeHistory)
        {
            NoteHistory.Remove(match.Path, SensitiveExtension);
        }

        File.Delete(match.Path);
        if (removeHistory)
        {
            plainHistoryLeft = RemoveFormerPlainVersions(match.Path);
        }
        backupLeft = RemoveSealedBackupCopy(match.Path);
        return true;
    }

    // Removes the backup copy <stem>.md of the deleted sensitive note at notePath unless a plain note with that stem owns
    // it; true when it is left.
    private bool RemoveSealedBackupCopy(string notePath)
    {
        if (BackupPaths is null)
        {
            return false;
        }

        try
        {
            if (NoteHistory.HasSameStemNote(notePath, Extension))
            {
                return false;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The level can't be read, so a plain note may own the copy: it stays.
            return false;
        }

        return RemoveBackupCopies([Path.ChangeExtension(notePath, Extension)]);
    }

    // The plain versions a deleted sensitive note kept from before it was sealed. A plain note with the same stem
    // owns them, so they stay. Gives the paths still left (the folder when it can't be checked).
    private static IReadOnlyList<string> RemoveFormerPlainVersions(string notePath)
    {
        try
        {
            if (NoteHistory.HasSameStemNote(notePath, Extension))
            {
                return [];
            }
            NoteHistory.Remove(notePath, Extension);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Reported below.
        }

        try
        {
            return NoteHistory.HasSameStemNote(notePath, Extension) ? [] : NoteHistory.PlainVersionFiles(notePath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [NoteHistory.FolderFor(notePath)];
        }
    }

    /// <summary>
    /// Opens the note called <paramref name="name"/>. The trimmed name is first matched as typed, then
    /// with one trailing <c>.md</c> removed, so a legacy <c>x.md.md</c> file opens as <c>x.md</c>.
    /// Each step prefers an exact-case match over a case-insensitive one. The name is only matched
    /// against <see cref="List"/>, so it can never reach a file outside the root.
    /// </summary>
    public bool TryOpen(string name, out Note? note)
    {
        note = null;
        if (!TryFind(name, out NoteInfo? match) || match is null)
        {
            return false;
        }

        note = new Note(match.Name, Read(match));
        return true;
    }

    /// <summary>Finds the note called <paramref name="name"/> like <see cref="TryOpen"/>, without reading it.</summary>
    public bool TryFind(NoteReference name, out NoteInfo? match)
    {
        match = FindEntry(ListEntries(), name)?.Note;
        return match is not null;
    }

    /// <summary>
    /// The text of <paramref name="note"/> (decoded like <see cref="File.ReadAllText(string)"/>), read through
    /// <see cref="BoundedFile"/>. Throws <see cref="FileTooLargeException"/> when it is larger than
    /// <see cref="MaxNoteBytes"/>, and <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> when it
    /// can't be read. A FIFO or empty file reads as <c>""</c>.
    /// </summary>
    public string Read(NoteInfo note) => DecodeText(BoundedFile.Read(note.Path, MaxNoteBytes));

    /// <summary>
    /// Reads <paramref name="note"/> for editing: the text with <c>\r\n</c>
    /// turned into <c>\n</c> and the BOM dropped, plus the SHA-256 of the file's bytes and whether it had CRLF
    /// line endings or a BOM, so <see cref="SaveIfUnchanged"/> can write it back the same way. Throws like
    /// <see cref="Read"/> when the file can't be read, and with an <see cref="IOException"/> when it is not a regular
    /// file or is larger than <see cref="MaxEditBytes"/>.
    /// </summary>
    public EditableNote ReadForEdit(NoteInfo note) => ReadSelectedForEdit(note, note.Reference);

    internal static EditableNote ReadSelectedForEdit(NoteInfo note, NoteReference selected)
    {
        byte[] raw = selected.ReadBytes(note.Path, MaxEditBytes);
        return EditableFromBytes(note.Name, note.Path, selected, raw);
    }

    private static EditableNote EditableFromBytes(string name, string path, NoteReference selected, byte[] raw)
    {
        bool hadBom = raw.AsSpan().StartsWith(Utf8Bom);
        string text = DecodeText(raw);
        (string plain, bool hadCrlf, IReadOnlyList<bool>? lineCrlf) = LineEndings.Read(text);
        return new EditableNote(name, path, plain, EditableNote.Hash(raw), hadCrlf, hadBom, lineCrlf) { Target = selected };
    }

    /// <summary>
    /// Saves <paramref name="text"/> over the note <paramref name="opened"/> came from, only when the file has not
    /// changed since. Writes nothing and returns <see cref="NoteSaveResult.Unchanged"/> when the text equals the text
    /// as opened, <see cref="NoteSaveResult.Missing"/> when the file is gone and <see cref="NoteSaveResult.ChangedOnDisk"/>
    /// when its bytes no longer hash to <see cref="EditableNote.Version"/>. Otherwise writes the text through a temp
    /// file and a move, with the line endings of <see cref="LineEndings.Apply"/> and a BOM when the file had one, and
    /// returns the note as saved in <paramref name="saved"/>. The file is hashed again just before the move. Throws
    /// <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> when it can't write.
    /// </summary>
    public NoteSaveResult SaveIfUnchanged(EditableNote opened, string text, out EditableNote? saved) =>
        SaveIfUnchanged(opened, text, out saved, null);

    /// <summary>
    /// Like <see cref="SaveIfUnchanged(EditableNote, string, out EditableNote?)"/>; with <paramref name="history"/>, the
    /// file's previous bytes are kept as a version (<see cref="NoteHistory.Keep"/>) after the last version check and
    /// before the move, so a save that writes nothing keeps nothing. When that throws
    /// (<see cref="NoteHistoryException"/>) the note is not changed. With <paramref name="inLines"/> (job 1070) a text
    /// with as many line breaks as before keeps each one's own ending (<see cref="LineEndings.ApplyInLines"/>).
    /// </summary>
    public NoteSaveResult SaveIfUnchanged(EditableNote opened, string text, out EditableNote? saved, NoteHistory? history,
        (string Id, byte[] Bytes)? restore = null, bool inLines = false)
    {
        saved = null;
        string plainText = text.Replace("\r\n", "\n", StringComparison.Ordinal);
        if (restore is null && string.Equals(plainText, opened.Text, StringComparison.Ordinal))
        {
            return NoteSaveResult.Unchanged;
        }

        NoteSaveResult check = CheckVersion(opened, out byte[]? current);
        if (check != NoteSaveResult.Saved)
        {
            return check;
        }

        EditableNote format = restore is { } versionToRestore
            ? EditableFromBytes(opened.Name, opened.Path, opened.Target, versionToRestore.Bytes) : opened;
        Encoding encoding = TextEncoding(restore?.Bytes ?? current!);
        byte[] plain = restore is { } exact && plainText == format.Text
            ? exact.Bytes : [.. encoding.Preamble, .. encoding.GetBytes(inLines
                ? LineEndings.ApplyInLines(format, plainText) : LineEndings.Apply(format, plainText))];
        if (plain.Length > MaxEditBytes)
        {
            return NoteSaveResult.TooLarge;
        }

        using NoteFileEdit? edit = opened.Target.BeginEdit();
        byte[] previous = edit?.ReadOriginal(opened.Path, MaxEditBytes) ?? current!;
        if (edit is not null && EditableNote.Hash(previous) != opened.Version)
        {
            return NoteSaveResult.ChangedOnDisk;
        }
        if (restore is { } requested)
        {
            if (history is null || !history.TryRead(new NoteInfo(opened.Name, default, opened.Path), requested.Id, out byte[]? keptBytes, edit)
                || keptBytes is null || !requested.Bytes.AsSpan().SequenceEqual(keptBytes))
            {
                throw new NoteHistoryException();
            }
            if (plain.AsSpan().SequenceEqual(previous))
            {
                return NoteSaveResult.Unchanged;
            }
        }
        if (edit is not null)
        {
            PreservePage(opened.Path, edit);
            NoteAttachments.ObserveLinkedFiles(opened.Path, plain, edit, original: false);
            history?.Keep(opened.Path, previous, edit: edit);
            IReadOnlyList<NoteVersion> kept = NoteHistory.BoundedPlainVersions(opened.Path, edit);
            foreach (NoteVersion version in kept)
            {
                _ = edit.Read(Path.Combine(NoteHistory.FolderFor(opened.Path), NoteHistory.FileName(version)), NoteHistory.MaxVersionBytes);
            }
            edit.AfterRetirement(() => RequireVersions(opened.Path, kept, edit));
            BeforeEditPublish?.Invoke();
            edit.Verify();
            edit.Discard(opened.Path);
            edit.WriteNew(opened.Path, plain);
            edit.Commit();
        }
        else
        {
            check = SavePlain(opened, history, plain);
            if (check != NoteSaveResult.Saved)
            {
                return check;
            }
        }

        saved = EditableFromBytes(opened.Name, opened.Path, opened.Target, plain);
        return NoteSaveResult.Saved;
    }

    private NoteSaveResult SavePlain(EditableNote opened, NoteHistory? history, byte[] plain)
    {
        string folder = Path.GetDirectoryName(opened.Path) ?? root;
        // Named after the last segment: a subpage's name holds a '/', its file name doesn't.
        string title = opened.Name[(opened.Name.LastIndexOf('/') + 1)..];
        string temp = TempPath(folder, title);
        try
        {
            using (FileStream stream = PrivateFile.OpenNew(temp))
            {
                stream.Write(plain);
            }

            NoteSaveResult check = CheckVersion(opened, out byte[]? previous);
            if (check != NoteSaveResult.Saved)
            {
                return check;
            }

            if (history is not null && previous is not null)
            {
                history.Keep(opened.Path, previous);
            }

            File.Move(temp, opened.Path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }

        return NoteSaveResult.Saved;
    }

    // Saved when the file still hashes to the version it was opened with. A file that is now too large or not a
    // regular file can't have that version, so it counts as changed (read with the same bound as ReadForEdit).
    private static NoteSaveResult CheckVersion(EditableNote opened, out byte[]? current)
    {
        current = null;
        try
        {
            current = opened.Target.ReadBytes(opened.Path, MaxEditBytes);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return NoteSaveResult.Missing;
        }
        catch (IOException)
        {
            return NoteSaveResult.ChangedOnDisk;
        }

        return string.Equals(EditableNote.Hash(current), opened.Version, StringComparison.Ordinal)
            ? NoteSaveResult.Saved
            : NoteSaveResult.ChangedOnDisk;
    }

    /// <summary>
    /// Stores <paramref name="content"/> as the note <paramref name="title"/> (normalized and validated like
    /// <see cref="Create"/>; when it replaces an existing note only <see cref="ValidateStoredTitle"/> applies). An
    /// existing note with that name (ignoring case) is replaced through a temp file and a move, keeping its file name;
    /// otherwise a new file is created.
    /// Returns the note and whether it replaced one. Throws <see cref="ArgumentException"/> for an invalid title and
    /// <see cref="NoteExistsException"/> when a sensitive note has that name, also one that appeared just before the
    /// move. With <paramref name="createOnly"/> an existing plain note is never replaced: the move never overwrites
    /// and <see cref="NoteTakenException"/> (with that note's name) is thrown, also when the note appeared between
    /// the check and the move; nothing changes then.
    /// </summary>
    public (NoteInfo Note, bool Replaced) Save(string title, byte[] content, bool createOnly = false)
    {
        title = NormalizeTitle(title);
        string? error = ValidateStoredTitle(title);
        if (error is not null)
        {
            throw new ArgumentException(error, nameof(title));
        }

        if (IsSensitiveName(title))
        {
            throw new NoteExistsException(title);
        }

        NoteInfo? existing = Find(List(), title);
        if (createOnly && existing is not null)
        {
            throw new NoteTakenException(existing.Name);
        }

        // An existing note keeps its name (also one made before the invisible-character check); a new one needs a
        // valid title.
        error = existing is null ? ValidateTitle(title) : null;
        if (error is not null)
        {
            throw new ArgumentException(error, nameof(title));
        }

        PrivateFile.CreateFolder(root);
        string name = existing?.Name ?? title;
        string path = existing?.Path ?? Path.Combine(root, title + Extension);
        string temp = TempPath(root, name);
        try
        {
            using (FileStream stream = PrivateFile.OpenNew(temp))
            {
                stream.Write(content);
            }

            BeforeSaveMove?.Invoke();
            if (IsSensitiveName(title))
            {
                // A sensitive note with that name appeared in between: the name is taken for plain notes.
                throw new NoteExistsException(title);
            }

            try
            {
                File.Move(temp, path, overwrite: existing is not null);
            }
            // File.Move(overwrite: false) fails when the target exists: a note that appeared after the check. In
            // create-only mode that is a taken name; otherwise the exception is rethrown as before.
            catch (IOException) when (existing is null && File.Exists(path))
            {
                if (!createOnly)
                {
                    throw;
                }

                throw new NoteTakenException(Find(List(), title)?.Name ?? title);
            }
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }

        return (new NoteInfo(name, File.GetLastWriteTime(path), path), existing is not null);
    }

    /// <summary>
    /// Job 1181: <see cref="Save"/> for the subpage <paramref name="title"/> of <paramref name="parent"/> (found like
    /// <see cref="TryFind"/>, never used as a path): <paramref name="content"/>'s bytes exactly as they are (no
    /// <c># </c> line is added), through a temp file in the parent's child folder (created when missing) and a move.
    /// An existing subpage with that title (ignoring case) is replaced, keeping its file name; with
    /// <paramref name="createOnly"/> it never is and <see cref="NoteTakenException"/> (with its name) is thrown, also
    /// when it appeared between the check and the move. Throws <see cref="ArgumentException"/> for an invalid title, a
    /// full name over <see cref="MaxNameLength"/>, a missing parent or one that can't hold subpages.
    /// </summary>
    public (NoteInfo Note, bool Replaced) SaveChild(string parent, string title, byte[] content, bool createOnly = false)
    {
        title = NormalizeTitle(title);
        string? error = ValidateStoredTitle(title);
        if (error is not null)
        {
            throw new ArgumentException(error, nameof(title));
        }

        List<Entry> entries = ListEntries();
        Entry owner = FindEntry(entries, (NoteReference)parent)
            ?? throw new ArgumentException($"No note called {parent.Trim()}.", nameof(parent));
        CheckCanHoldSubpages(owner);
        Entry? existing = entries.FirstOrDefault(e => string.Equals(e.Note.Parent, owner.Note.Name, StringComparison.Ordinal)
            && string.Equals(e.Note.Title, title, StringComparison.OrdinalIgnoreCase));
        if (createOnly && existing is not null)
        {
            throw new NoteTakenException(existing.Note.Name);
        }

        error = existing is null ? ValidateTitle(title) : null;
        if (error is not null)
        {
            throw new ArgumentException(error, nameof(title));
        }

        string name = existing?.Note.Name ?? owner.Note.Name + "/" + title;
        if (name.Length > MaxNameLength)
        {
            throw new ArgumentException(NameTooLongText, nameof(title));
        }

        string folder = ChildFolderFor(owner);
        RequirePlainNote(owner.Note.Path, owner.Note.Name);
        bool created = !Directory.Exists(folder);
        PrivateFile.CreateFolder(folder);
        string path = existing?.Note.Path ?? Path.Combine(folder, title + Extension);
        string temp = TempPath(folder, title);
        try
        {
            try
            {
                using (FileStream stream = PrivateFile.OpenNew(temp))
                {
                    stream.Write(content);
                }

                // Re-checked right before the move: nothing is ever written through a swapped-in link.
                RequirePlainNote(owner.Note.Path, owner.Note.Name);
                RequireRealFolder(folder, owner.Note.Name);
                try
                {
                    File.Move(temp, path, overwrite: existing is not null);
                }
                catch (IOException) when (existing is null && File.Exists(path))
                {
                    if (!createOnly)
                    {
                        throw;
                    }

                    throw new NoteTakenException(name);
                }
            }
            finally
            {
                if (File.Exists(temp))
                {
                    File.Delete(temp);
                }
            }
        }
        catch (Exception) when (created)
        {
            RemoveIfEmptyInside(folder);
            throw;
        }

        return (new NoteInfo(name, File.GetLastWriteTime(path), path), existing is not null);
    }

    /// <summary>
    /// Creates the note <paramref name="title"/> (normalized and validated like <see cref="Create"/>) with
    /// <paramref name="text"/> (UTF-8, no BOM) through a private temp file in the
    /// root and a move that never overwrites, so the note appears whole or not at all. Throws
    /// <see cref="NoteExistsException"/> when a note with that name exists (ignoring case), also when it appeared
    /// between the check and the move, and <see cref="ArgumentException"/> for an invalid title.
    /// </summary>
    public NoteInfo CreateWithText(string title, string text)
    {
        title = NormalizeTitle(title);
        string? error = ValidateTitle(title);
        if (error is not null)
        {
            throw new ArgumentException(error, nameof(title));
        }

        if (Find(List(), title) is not null || IsSensitiveName(title))
        {
            throw new NoteExistsException(title);
        }

        PrivateFile.CreateFolder(root);
        string path = Path.Combine(root, title + Extension);
        string temp = TempPath(root, title);
        try
        {
            using (FileStream stream = PrivateFile.OpenNew(temp))
            {
                stream.Write(Utf8NoBom.GetBytes(text));
            }

            try
            {
                File.Move(temp, path, overwrite: false);
            }
            catch (IOException) when (File.Exists(path))
            {
                throw new NoteExistsException(title);
            }
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }

        return new NoteInfo(title, File.GetLastWriteTime(path), path);
    }

    /// <summary>The largest file <see cref="ReadImport"/> accepts (5 MB).</summary>
    public const long MaxImportBytes = 5L * 1024 * 1024;

    /// <summary>
    /// The largest note <see cref="ReadForEdit"/> opens and <see cref="SaveIfUnchanged"/> writes, counted in the file's
    /// plain bytes (BOM and line endings included): 5 MB, as for imports.
    /// </summary>
    public const long MaxEditBytes = MaxImportBytes;

    /// <summary>The one limit for reading a note in full (<see cref="Read"/>, the index, the CLI): 5 MB.</summary>
    public const long MaxNoteBytes = MaxEditBytes;

    // Decodes text the way File.ReadAllText does: UTF-8 unless a byte order mark says otherwise; the mark is dropped.
    internal static string DecodeText(byte[] bytes)
    {
        using MemoryStream stream = new MemoryStream(bytes, writable: false);
        using StreamReader reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    internal static Encoding TextEncoding(byte[] bytes)
    {
        using MemoryStream stream = new(bytes, writable: false);
        using StreamReader reader = new(stream, Utf8NoBom, detectEncodingFromByteOrderMarks: true);
        _ = reader.Peek();
        return reader.CurrentEncoding;
    }

    /// <summary>
    /// True when <paramref name="path"/> is the root itself or anywhere inside it, after resolving symbolic links
    /// in the existing part of both paths, so a plain copy can't land in the data folder through a link or another
    /// spelling. Paths are compared ordinally; a match that only holds when case is ignored counts when the root's
    /// file system ignores case (<see cref="IgnoresCase"/>). When <see cref="IgnoresNormalization"/> answers true
    /// (macOS), both paths are first normalised to NFC, so the NFC and the NFD spelling of an accented name (job 972)
    /// are one path; a path that can't be normalised (invalid UTF-16) is compared as it is.
    /// </summary>
    public bool Contains(string path)
    {
        string wanted = RealPath(Path.GetFullPath(path));
        string folder = RealPath(root);
        string caseFolder = folder;
        if (IgnoresNormalization())
        {
            try
            {
                string normalWanted = wanted.Normalize(NormalizationForm.FormC);
                string normalFolder = folder.Normalize(NormalizationForm.FormC);
                wanted = normalWanted;
                folder = normalFolder;
            }
            catch (ArgumentException)
            {
                // Invalid UTF-16 (a lone surrogate): compare the resolved paths unchanged, as without the seam.
            }
        }

        if (IsAtOrInside(wanted, folder, StringComparison.Ordinal))
        {
            return true;
        }

        return IsAtOrInside(wanted, folder, StringComparison.OrdinalIgnoreCase) && IgnoresCase(caseFolder);
    }

    /// <summary>
    /// Test seam: true when <see cref="Contains"/> treats the NFC and the NFD spelling of a path as one (job 972). By
    /// default <see cref="OperatingSystem.IsMacOS"/>: APFS and HFS+ resolve both spellings to one entry, while Windows
    /// and Linux keep them apart. Like <see cref="IgnoresCase"/> it acts in both directions: true refuses more for
    /// export and plain copies (and import), and allows more in <c>NoteAttachments</c> and <c>NoteHistory</c>. It is decided by the OS, not probed per
    /// volume: on a non-APFS volume that keeps the two spellings apart (some SMB or NFS shares), the inside guards
    /// trust NFC equality too.
    /// </summary>
    internal Func<bool> IgnoresNormalization { get; set; }

    private static bool IsAtOrInside(string wanted, string folder, StringComparison comparison)
    {
        string withSeparator = Path.EndsInDirectorySeparator(folder) ? folder : folder + Path.DirectorySeparatorChar;
        return string.Equals(wanted, folder, comparison) || wanted.StartsWith(withSeparator, comparison);
    }

    /// <summary>
    /// Test seam: true when the file system holding the given path ignores case. By default it probes the deepest
    /// existing folder of the path (<see cref="ProbeIgnoresCase"/>); any doubt answers true.
    /// <see cref="Contains"/> guards in both directions: for export and plain copies (and import) true refuses, but in
    /// <c>NoteAttachments</c> and <c>NoteHistory</c> true allows a write or delete. The fail-safe true is the
    /// refusing answer only for the first kind, so changing it for one caller changes it for the other; the same holds
    /// for <see cref="IgnoresNormalization"/>. It gets the resolved root as spelled, before any NFC normalisation.
    /// </summary>
    internal Func<string, bool> IgnoresCase { get; set; }

    /// <summary>
    /// Test seam: true when the two spellings (the second with one letter's case flipped) name the same entry.
    /// Used by the default <see cref="IgnoresCase"/>.
    /// </summary>
    internal Func<string, string, bool> SameEntry { get; set; }

    private bool ProbeIgnoresCase(string path) => ProbeIgnoresCase(path, SameEntry);

    /// <summary>
    /// True when the file system holding <paramref name="path"/> ignores case, probed like <see cref="IgnoresCase"/>
    /// without a store (any doubt answers true). <c>GraphRegistry</c> uses it to compare graph roots; the note
    /// history asks <see cref="NameIgnoresCase"/>, which probes inside the notes folder instead.
    /// </summary>
    internal static bool FolderIgnoresCase(string path) => ProbeIgnoresCase(path, DefaultSameEntry);

    /// <summary>
    /// Job 876: true when the folder <paramref name="folder"/> ignores case for its entry <paramref name="name"/>
    /// (a file or a folder). It flips the case of the name's first ASCII letter (the extension's letters count) and
    /// asks whether both spellings name one entry, so it tests the folder's own rule, not its parent's. Any doubt
    /// answers true: no ASCII letter, <c>&lt;folder&gt;/&lt;name&gt;</c> missing, or an IO, access, argument,
    /// not-supported or security error.
    /// </summary>
    internal static bool NameIgnoresCase(string folder, string name)
    {
        try
        {
            int at = name.AsSpan().IndexOfAny(AsciiLetters);
            if (at < 0)
            {
                return true;
            }

            string original = Path.Combine(folder, name);
            if (!File.Exists(original) && !Directory.Exists(original))
            {
                return true;
            }

            char letter = name[at];
            char flippedLetter = char.IsAsciiLetterUpper(letter) ? char.ToLowerInvariant(letter) : char.ToUpperInvariant(letter);
            string flipped = Path.Combine(folder, string.Concat(name.AsSpan(0, at), [flippedLetter], name.AsSpan(at + 1)));
            return DefaultSameEntry(original, flipped);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException or System.Security.SecurityException)
        {
            return true;
        }
    }

    // Flips the case of one ASCII letter in the deepest existing folder of the path (or the nearest folder above it
    // with a letter) and asks sameEntry whether both spellings name one entry. When it can't tell (no letter to flip,
    // nothing exists, an IO or access error) it answers true, the more refusing answer for Contains.
    private static bool ProbeIgnoresCase(string path, Func<string, string, bool> sameEntry)
    {
        try
        {
            string? current = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            while (current is not null && !Directory.Exists(current))
            {
                current = Path.GetDirectoryName(current);
            }

            while (current is not null)
            {
                string name = Path.GetFileName(current);
                int at = name.AsSpan().IndexOfAny(AsciiLetters);
                string? folderAbove = Path.GetDirectoryName(current);
                if (at >= 0 && folderAbove is not null)
                {
                    char letter = name[at];
                    char flippedLetter = char.IsAsciiLetterUpper(letter) ? char.ToLowerInvariant(letter) : char.ToUpperInvariant(letter);
                    string flipped = Path.Combine(folderAbove, string.Concat(name.AsSpan(0, at), [flippedLetter], name.AsSpan(at + 1)));
                    return sameEntry(current, flipped);
                }

                current = folderAbove;
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException or System.Security.SecurityException)
        {
            return true;
        }
    }

    private static readonly System.Buffers.SearchValues<char> AsciiLetters =
        System.Buffers.SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz");

    // The flipped spelling names the same entry (a folder, or a file for NameIgnoresCase) when it exists, resolves to
    // the same real path (ignoring case) and the folder above does not list both spellings as separate entries.
    private static bool DefaultSameEntry(string original, string flipped)
    {
        if (!Directory.Exists(flipped) && !File.Exists(flipped))
        {
            return false;
        }

        if (!string.Equals(RealPath(original), RealPath(flipped), StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string? folderAbove = Path.GetDirectoryName(original);
        if (folderAbove is null)
        {
            return true;
        }

        string originalName = Path.GetFileName(original);
        string flippedName = Path.GetFileName(flipped);
        bool sawOriginal = false;
        bool sawFlipped = false;
        foreach (string entry in Directory.EnumerateFileSystemEntries(folderAbove))
        {
            string entryName = Path.GetFileName(entry);
            sawOriginal |= string.Equals(entryName, originalName, StringComparison.Ordinal);
            sawFlipped |= string.Equals(entryName, flippedName, StringComparison.Ordinal);
        }

        return !(sawOriginal && sawFlipped);
    }

    /// <summary>The longest UTF-8 prefix of a title a temp file name keeps.</summary>
    internal const int MaxTempPrefixBytes = 64;

    /// <summary>
    /// A new temp file path in <paramref name="folder"/>: <c>.{prefix}.md.{guid}.tmp</c>, where the prefix is
    /// <paramref name="title"/> cut to at most <see cref="MaxTempPrefixBytes"/> UTF-8 bytes on a whole-rune
    /// boundary, so the name stays far below the 255-byte file name limit.
    /// </summary>
    internal static string TempPath(string folder, string title)
    {
        StringBuilder prefix = new StringBuilder(title.Length);
        int bytes = 0;
        foreach (Rune rune in title.EnumerateRunes())
        {
            bytes += rune.Utf8SequenceLength;
            if (bytes > MaxTempPrefixBytes)
            {
                break;
            }

            prefix.Append(rune.ToString());
        }

        return Path.Combine(folder, $".{prefix}{Extension}.{Guid.NewGuid():N}.tmp");
    }

    /// <summary>
    /// Writes <paramref name="text"/> (UTF-8, no BOM) to a new file at <paramref name="path"/>.
    /// Never overwrites (<see cref="FileMode.CreateNew"/>): throws <see cref="IOException"/> if it exists. The
    /// caller checks <see cref="Contains"/> first.
    /// </summary>
    public static void WritePlainCopy(string path, string text)
    {
        using FileStream stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        stream.Write(Utf8NoBom.GetBytes(text));
    }

    /// <summary>
    /// Writes <paramref name="bytes"/> to a new file at <paramref name="path"/> through a temp file next to it, so a
    /// half-written file never has that name. Doesn't overwrite: throws <see cref="IOException"/> if it exists, also when
    /// it appeared while the temp file was written (off Windows the move checks and then renames, so only a file made in
    /// that instant could be replaced). The temp file is gone again after any failure. The caller checks
    /// <see cref="Contains"/> first.
    /// </summary>
    public static void WritePlainCopyBytes(string path, byte[] bytes)
    {
        string folder = Path.GetDirectoryName(Path.GetFullPath(path)) ?? throw new IOException("The path names no file.");
        string temp = Path.Combine(folder, $".context-{Guid.NewGuid():N}.tmp");
        try
        {
            using (FileStream stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
            }

            File.Move(temp, path, overwrite: false);
        }
        catch (Exception)
        {
            try
            {
                File.Delete(temp);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                // The first failure is the one to report.
            }

            throw;
        }
    }

    /// <summary>
    /// True when <paramref name="path"/> may be imported by name: its file name ends in <c>.md</c>, ignoring case
    /// (<c>a.MD</c> is accepted, <c>notes.md.txt</c> is not). Both front ends check it before reading the file.
    /// </summary>
    public static bool IsImportSource(string path) =>
        Path.GetFileName(path).EndsWith(Extension, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Reads the file to import, at most <see cref="MaxImportBytes"/>, without changing it. A path that names a Windows
    /// device (<see cref="DeviceNames.IsDevicePath"/>) throws <see cref="IOException"/> before anything touches it. A
    /// file that reports length 0 (an empty file, a FIFO, a device such as <c>/dev/null</c>) is never opened, so a FIFO
    /// never blocks: it throws <see cref="SpecialImportFileException"/>, as does a file that turns out empty when read.
    /// Throws <see cref="FileNotFoundException"/> when it is missing or a directory, <see cref="InvalidDataException"/>
    /// when it is too large, and <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> when it can't be
    /// read. Job 927: it opens through <see cref="RegularFile.Open"/> (no-follow, checked on the handle), so a path whose
    /// last part is a link, or anything but a regular file by the time it is opened, throws
    /// <see cref="SpecialImportFileException"/> too; it reads at most the length the open handle reports.
    /// </summary>
    public static byte[] ReadImport(string path) => ReadImportBounded(path, MaxImportBytes, null);

    /// <summary>
    /// Reads one image an imported file references (job 597), at most <see cref="NoteAttachments.MaxBytes"/>, without
    /// changing it, by the <see cref="ReadImport"/> rules: a missing file or a directory throws
    /// <see cref="FileNotFoundException"/>; a file that reports length 0 (empty, a FIFO, a device) is never opened and
    /// throws <see cref="SpecialImportFileException"/>, as does a link or another file that is not regular when opened
    /// (job 927); a larger one throws <see cref="InvalidDataException"/>; one that can't be read throws
    /// <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/>.
    /// </summary>
    public static byte[] ReadImportImage(string path) => ReadImportBounded(path, NoteAttachments.MaxBytes, null);

    /// <summary>
    /// Like <see cref="ReadImportImage(string)"/>, and the file's length is taken from <paramref name="budget"/> before
    /// it is read (job 927): when it doesn't fit, it throws <see cref="ImportOverTotalException"/> and nothing is read.
    /// A file that is read counts in full, even when a later check rejects its bytes.
    /// </summary>
    public static byte[] ReadImportImage(string path, ImportBudget budget) =>
        ReadImportBounded(path, NoteAttachments.MaxBytes, budget);

    /// <summary>The most bytes of images and assets one import reads in total (job 927): 200 MiB.</summary>
    public const long MaxImportTotalBytes = 200L * 1024 * 1024;

    /// <summary>The most links <see cref="ResolveImportImagePath"/> follows for one path.</summary>
    private const int MaxImportLinks = 40;

    /// <summary>
    /// Job 927: <paramref name="full"/> (an import image path <see cref="ImportImages.ResolvePath"/> allowed) with every
    /// folder link on it resolved, walking from the root. A link is found only by reading it
    /// (<see cref="FileSystemInfo.LinkTarget"/>), never by a call that follows it, and its target, taken relative to
    /// the link's folder and made full, has to pass <see cref="ImportImages.IsAllowedPath"/> against
    /// <paramref name="folder"/> before the walk touches it, so a local link onto a network mount never reaches it.
    /// <c>null</c> when a target is not allowed, after <see cref="MaxImportLinks"/> links, or when a read fails. The
    /// last part is never resolved (the read opens it no-follow).
    /// </summary>
    public static string? ResolveImportImagePath(string full, string folder)
    {
        try
        {
            bool windows = OperatingSystem.IsWindows();
            string? root = Path.GetPathRoot(full);
            if (string.IsNullOrEmpty(root))
            {
                return null;
            }

            string current = root;
            List<string> rest = Parts(full, root);
            if (rest.Count == 0)
            {
                return null;
            }

            int links = 0;
            while (rest.Count > 1)
            {
                string part = rest[0];
                rest.RemoveAt(0);
                string next = Path.Combine(current, part);
                string? target = new DirectoryInfo(next).LinkTarget;
                if (target is null)
                {
                    current = next;
                    continue;
                }

                links++;
                string resolved = Path.GetFullPath(target, current);
                if (links > MaxImportLinks || !ImportImages.IsAllowedPath(resolved, folder, windows))
                {
                    return null;
                }

                // The target may hold links of its own: walk it again from its root.
                string? targetRoot = Path.GetPathRoot(resolved);
                if (string.IsNullOrEmpty(targetRoot))
                {
                    return null;
                }

                List<string> parts = Parts(resolved, targetRoot);
                parts.AddRange(rest);
                rest = parts;
                current = targetRoot;
            }

            string result = Path.Combine(current, rest[0]);
            return ImportImages.IsAllowedPath(result, folder, windows) ? result : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    // The parts of a full path below its root.
    private static List<string> Parts(string full, string root) =>
        full[root.Length..]
            .Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries)
            .ToList();

    // The shared read of ReadImport and ReadImportImage, with their cap and (for images) the import's budget: the
    // checks by path first, then the no-follow open and the same checks on the handle.
    private static byte[] ReadImportBounded(string path, long maxBytes, ImportBudget? budget)
    {
        if (DeviceNames.IsDevicePath(path))
        {
            throw new IOException("Not a regular file.");
        }

        // A link on the last part is found by reading it only (readlink), before any FileInfo property: those stat a
        // link's target, which could reach a network mount the checks never approved. One that can't be read goes on
        // to the checks below, which then find no entry.
        FileInfo info = new FileInfo(path);
        string? linkTarget;
        try
        {
            linkTarget = info.LinkTarget;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            linkTarget = null;
        }

        if (linkTarget is not null)
        {
            throw new SpecialImportFileException();
        }

        if (!info.Exists)
        {
            throw new FileNotFoundException("No such file.");
        }

        if (info.Length == 0)
        {
            throw new SpecialImportFileException();
        }

        if (info.Length > maxBytes)
        {
            throw new InvalidDataException("Too large.");
        }

        FileStream stream;
        try
        {
            stream = RegularFile.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, null);
        }
        catch (NotRegularFileException)
        {
            throw new SpecialImportFileException();
        }

        using (stream)
        {
            long length = stream.Length;
            if (length == 0)
            {
                throw new SpecialImportFileException();
            }

            if (length > maxBytes)
            {
                throw new InvalidDataException("Too large.");
            }

            if (budget is not null && !budget.TryTake(length))
            {
                throw new ImportOverTotalException();
            }

            byte[] content = new byte[length];
            int read = 0;
            while (read < content.Length)
            {
                int n = stream.Read(content, read, content.Length - read);
                if (n == 0)
                {
                    break;
                }

                read += n;
            }

            if (read == 0)
            {
                throw new SpecialImportFileException();
            }

            return read == content.Length ? content : content[..read];
        }
    }

    // Resolves symbolic links in the part of the path that exists, from the top down; the rest is kept as is.
    private static string RealPath(string fullPath, int depth = 0)
    {
        string? rootPart = Path.GetPathRoot(fullPath);
        if (string.IsNullOrEmpty(rootPart))
        {
            return fullPath;
        }

        string current = rootPart;
        string[] parts = fullPath[rootPart.Length..]
            .Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        bool resolving = true;
        foreach (string part in parts)
        {
            current = Path.Combine(current, part);
            if (!resolving)
            {
                continue;
            }

            try
            {
                FileSystemInfo info = Directory.Exists(current) ? new DirectoryInfo(current) : new FileInfo(current);
                if (!info.Exists)
                {
                    resolving = false;
                    continue;
                }

                FileSystemInfo? target = info.LinkTarget is null ? null : info.ResolveLinkTarget(returnFinalTarget: true);
                if (target is not null)
                {
                    string resolved = Path.GetFullPath(target.FullName);
                    // The target's own folders may be links too (for example /var on macOS).
                    current = depth < 8 ? RealPath(resolved, depth + 1) : resolved;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                resolving = false;
            }
        }

        return Path.TrimEndingDirectorySeparator(current);
    }

    // True when a sensitive note has this name, ignoring case: the name is taken for plain notes.
    private bool IsSensitiveName(string title) =>
        ListSensitive().Any(n => string.Equals(n.Name, title, StringComparison.OrdinalIgnoreCase));

    private const string NameTooLongText = "A note's full name can be at most 400 characters.";

    /// <summary>
    /// The real-path reader for the copies the Logseq-notation migration left in
    /// <c>.migrations/todo-logseq-backup/</c> (#602, <see cref="TodoBackupCopies"/>): when set (the desktop sets its
    /// native <c>JournalDirectory.RealPaths</c>), <see cref="Delete(NoteReference, bool, bool)"/> and
    /// <see cref="DeleteSensitive(NoteReference, bool)"/> remove a deleted note's copies and
    /// <see cref="Rename"/> and <see cref="Move(NoteReference, NoteReference?)"/> move them with the note. Null (the
    /// command line, MCP and Core-only stores): the copies are never touched.
    /// </summary>
    internal RealPathReader? BackupPaths { get; set; }

    // Removes the backup copies of the notes at notePaths (#602); true when one is left. False without BackupPaths.
    private bool RemoveBackupCopies(IEnumerable<string> notePaths) =>
        BackupPaths is { } reader
        && !TodoBackupCopies.Remove(root, notePaths.Select(path => Path.GetRelativePath(root, path)).ToList(), reader);

    /// <summary>
    /// Moves the backup copies of the note at <paramref name="fromPath"/> and its sub pages to the note's new path
    /// <paramref name="toPath"/> (#602), after its move committed. A copy that can't move stays at its old path and
    /// never fails the move; nothing happens without <see cref="BackupPaths"/>.
    /// </summary>
    internal void MoveBackupCopies(string fromPath, string toPath)
    {
        if (BackupPaths is not { } reader || string.Equals(fromPath, toPath, StringComparison.Ordinal))
        {
            return;
        }

        _ = TodoBackupCopies.Move(root, Path.GetRelativePath(root, fromPath), Path.GetRelativePath(root, toPath), reader);
    }

    /// <summary>Test hook: runs just before a child folder is moved, so a test can make that move fail.</summary>
    internal Action? BeforeFolderMove { get; set; }

    /// <summary>Test hook: runs in <see cref="Save"/> just before the temp file is moved, so a test can make a note appear.</summary>
    internal Action? BeforeSaveMove { get; set; }

    internal Action? BeforeDeleteFiles { get; set; }
    internal Action? BeforeEditPublish { get; set; }

    /// <summary>Test hook: runs in <see cref="CreateChild(string, string)"/> after the child folder exists, before the file is created.</summary>
    internal Action? BeforeChildWrite { get; set; }

    /// <summary>Test hook: runs on the paths without a journal edit just before a note's file is moved.</summary>
    internal Action? BeforeFileMove { get; set; }

    /// <summary>Test hook: runs in <see cref="Delete(NoteReference, bool, bool)"/> without a journal edit after the
    /// files are deleted, before the child folders are cleaned up.</summary>
    internal Action? BeforeDeleteFolders { get; set; }

    // Every listed note with the folder holding its subpages (null when there is none).
    private List<Entry> ListEntries()
    {
        List<Entry> entries = [];
        if (Directory.Exists(root))
        {
            AddLevel(root, null, entries);
        }

        return entries;
    }

    // Adds the notes in one folder, each followed by its subpages. Only the top level throws when it can't be read;
    // a subfolder that can't be read lists as empty.
    private static void AddLevel(string folder, string? parent, List<Entry> entries)
    {
        List<string> files;
        if (parent is null)
        {
            files = Files(folder, Extension);
        }
        else
        {
            try
            {
                files = Files(folder, Extension);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return;
            }
        }

        foreach ((string name, string path, string? child) in PagesAtLevel(parent, files, () => SubFolders(folder)))
        {
            entries.Add(new Entry(new NoteInfo(name, File.GetLastWriteTime(path), path), child));
            if (child is not null)
            {
                AddLevel(child, name, entries);
            }
        }
    }

    // Both the editor and the journal pair a page with its subfolder by exact spelling first.
    internal static IEnumerable<(string Name, string Path, string? Child)> PagesAtLevel(string? parent,
        IEnumerable<string> files, Func<IEnumerable<string>> directories)
    {
        List<(string Title, string Path)> notes = files
            .Where(p => string.Equals(Path.GetExtension(p), Extension, StringComparison.OrdinalIgnoreCase))
            .Select(p => (Title: Path.GetFileNameWithoutExtension(p), Path: p))
            .Where(n => parent is null
                ? !n.Title.StartsWith('.')
                : (ValidateStoredTitle(n.Title) is null && parent.Length + 1 + n.Title.Length <= MaxNameLength))
            .OrderBy(n => n.Title, StringComparer.OrdinalIgnoreCase)
            .ThenBy(n => n.Title, StringComparer.Ordinal)
            .ToList();
        if (notes.Count == 0)
        {
            yield break;
        }

        string[] folders = directories()
            .Where(d => !Path.GetFileName(d).StartsWith('.') && !(parent is null &&
                Path.GetFileName(d).Equals(CalendarStore.FolderName, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(d => Path.GetFileName(d), StringComparer.Ordinal).ToArray();
        string?[] childFolders = new string?[notes.Count];
        HashSet<string> claimed = new(StringComparer.Ordinal);
        for (int i = 0; i < notes.Count; i++)
        {
            string? exact = folders.FirstOrDefault(d => string.Equals(Path.GetFileName(d), notes[i].Title, StringComparison.Ordinal));
            if (exact is not null)
            {
                childFolders[i] = exact;
                claimed.Add(exact);
            }
        }

        for (int i = 0; i < notes.Count; i++)
        {
            if (childFolders[i] is null)
            {
                string? other = folders.FirstOrDefault(d => !claimed.Contains(d)
                    && string.Equals(Path.GetFileName(d), notes[i].Title, StringComparison.OrdinalIgnoreCase));
                if (other is not null)
                {
                    childFolders[i] = other;
                    claimed.Add(other);
                }
            }
        }

        for (int i = 0; i < notes.Count; i++)
        {
            string name = parent is null ? notes[i].Title : parent + "/" + notes[i].Title;
            yield return (name, notes[i].Path, childFolders[i]);
        }
    }

    private static readonly EnumerationOptions NoteFileOptions = new EnumerationOptions
    {
        MatchCasing = MatchCasing.CaseInsensitive,
        RecurseSubdirectories = false,
        AttributesToSkip = 0,
        IgnoreInaccessible = false,
    };

    // The paths of the files in a folder whose name ends in the extension in any case, on every OS. Links (symbolic
    // links, junctions, other reparse points), folders, devices and files with a Windows device name
    // (DeviceNames.IsDevicePath, on every OS) are left out, so a note never reads a file from outside the root through
    // a link and never opens a device. Throws when the folder can't be read. The "*" + extension pattern matches
    // ignoring case through NoteFileOptions; callers still check the exact extension (Path.GetExtension, ignoring case).
    private static List<string> Files(string folder, string extension) =>
        new DirectoryInfo(folder).EnumerateFiles("*" + extension, NoteFileOptions)
            .Where(IsPlainFile)
            .Select(f => f.FullName)
            .ToList();

    internal static bool IsPlainFile(FileInfo file) => !DeviceNames.IsDevicePath(file.Name) && file.Exists
        && !IsLink(file) && (file.Attributes & (FileAttributes.Directory | FileAttributes.Device)) == 0;

    private static List<string> SubFolders(string folder)
    {
        try
        {
            return new DirectoryInfo(folder).EnumerateDirectories()
                .Where(d => !IsLink(d)).Select(d => d.FullName)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    // True for a symbolic link, a junction or any other reparse point; one that can't be checked counts as a link.
    // The link is read first (readlink, job 927): Attributes stats a link's target when it is not cached yet.
    internal static bool IsLink(FileSystemInfo info)
    {
        try
        {
            return info.LinkTarget is not null || (info.Attributes & FileAttributes.ReparsePoint) != 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    // Finds a typed name like TryFind: as typed, then without one trailing .md; exact case first, then ignoring case.
    private static Entry? FindEntry(List<Entry> entries, NoteReference name)
    {
        if (name.Sensitive is bool sensitive)
        {
            return sensitive ? null : entries.FirstOrDefault(e => name.Matches(e.Note));
        }

        string wanted = name.Name.Trim();
        if (wanted.Length == 0)
        {
            return null;
        }

        Entry? match = Match(entries, wanted, e => e.Note.Name);
        if (match is null && wanted.EndsWith(Extension, StringComparison.OrdinalIgnoreCase))
        {
            string stripped = wanted[..^Extension.Length];
            if (stripped.Length > 0)
            {
                match = Match(entries, stripped, e => e.Note.Name);
            }
        }

        return match;
    }

    // The one name rule for plain and sensitive notes: the item whose name equals name exactly, else the first one
    // whose name equals it ignoring case, else null.
    internal static T? Match<T>(IEnumerable<T> items, string name, Func<T, string> nameOf)
        where T : class
    {
        T? ignoringCase = null;
        foreach (T item in items)
        {
            string itemName = nameOf(item);
            if (string.Equals(itemName, name, StringComparison.Ordinal))
            {
                return item;
            }

            if (ignoringCase is null && string.Equals(itemName, name, StringComparison.OrdinalIgnoreCase))
            {
                ignoringCase = item;
            }
        }

        return ignoringCase;
    }

    // True when name is a subpage of ancestor at any depth.
    private static bool IsBelow(string name, string ancestor) =>
        name.Length > ancestor.Length + 1 && name.StartsWith(ancestor + "/", StringComparison.Ordinal);

    // True when another note with the same parent has this title, ignoring case.
    private static bool HasSibling(List<Entry> entries, string? parent, string title, Entry? except) =>
        entries.Any(e => !ReferenceEquals(e, except)
            && string.Equals(e.Note.Parent, parent, StringComparison.Ordinal)
            && string.Equals(e.Note.Title, title, StringComparison.OrdinalIgnoreCase));

    // A note below the top-level calendar note, or whose title would make a hidden or invalid folder, can't hold subpages.
    private static void CheckCanHoldSubpages(Entry owner)
    {
        string top = owner.Note.Parent is null ? owner.Note.Name : owner.Note.Name[..owner.Note.Name.IndexOf('/')];
        if (string.Equals(top, CalendarStore.FolderName, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Notes in calendar can't have subpages.");
        }

        if (ValidateStoredTitle(owner.Note.Title) is not null)
        {
            throw new ArgumentException($"{owner.Note.Name} can't have subpages.");
        }
    }

    // Refuses a new full name over MaxNameLength for the note or any of its subpages (they would no longer be listed),
    // and a top-level calendar note with subpages (its folder would be the calendar folder).
    private static void CheckSubtreeFits(List<Entry> entries, Entry source, string newName, string? parent)
    {
        int longest = entries.Where(e => IsBelow(e.Note.Name, source.Note.Name))
            .Select(e => e.Note.Name.Length - source.Note.Name.Length)
            .DefaultIfEmpty(0)
            .Max();
        if ((parent is not null || longest > 0) && newName.Length + longest > MaxNameLength)
        {
            throw new ArgumentException(NameTooLongText);
        }

        if (parent is null && source.ChildFolder is not null
            && string.Equals(newName, CalendarStore.FolderName, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("A note called calendar can't have subpages.");
        }
    }

    // The folder that holds (or will hold) a note's subpages. Refuses a place that exists but can't be one (a file,
    // a link), so nothing is ever written through a link.
    private static string ChildFolderFor(Entry owner)
    {
        if (owner.ChildFolder is not null)
        {
            return owner.ChildFolder;
        }

        string folder = Path.Combine(Path.GetDirectoryName(owner.Note.Path) ?? string.Empty, owner.Note.Title);
        if (File.Exists(folder) || Directory.Exists(folder) || new DirectoryInfo(folder).LinkTarget is not null)
        {
            throw new IOException($"{owner.Note.Name} can't have subpages.");
        }

        return folder;
    }

    // Moves a note's history, then its file, then its child folder, never over anything. When a later step fails the
    // earlier ones are moved back.
    private static IEnumerable<(string Name, string Path, string? Child)> PagesIn(
        string folder, string? parent, NoteFileEdit edit, string? include = null)
    {
        IReadOnlyList<NoteFileEntry> listed = edit.List(folder);
        IEnumerable<string> files = listed.Where(e => !e.Directory).Select(e => Path.Combine(folder, e.Name));
        // The parent note can already be staged privately. Reconstruct only its membership
        // so the normal exact-spelling and legacy folder-pairing rules still apply.
        if (include is not null)
        {
            files = files.Append(include).Distinct(StringComparer.Ordinal);
        }
        return PagesAtLevel(parent, files, () => listed.Where(e => e.Directory).Select(e => Path.Combine(folder, e.Name)));
    }

    private static string? SelectedChildFolder(NoteInfo note, NoteFileEdit edit) =>
        PagesIn(Path.GetDirectoryName(note.Path)!, note.Parent, edit, note.Path).First(p => p.Path == note.Path).Child;

    internal static bool HasSelectedSubpages(NoteInfo note, NoteFileEdit edit) =>
        SelectedChildFolder(note, edit) is { } folder && PagesIn(folder, note.Name, edit).Any();

    internal static IReadOnlyList<NoteVersion> PreservePage(string path, NoteFileEdit edit)
    {
        NoteAttachments.ObserveLinkedFiles(path, edit.ReadOriginal(path, MaxEditBytes, path), edit, original: true);
        IReadOnlyList<NoteVersion> versions = NoteHistory.BoundedPlainVersions(path, edit);
        foreach (NoteVersion version in versions)
        {
            string kept = Path.Combine(NoteHistory.FolderFor(path), NoteHistory.FileName(version));
            NoteAttachments.ObserveLinkedFiles(path, edit.ReadOriginal(kept, NoteHistory.MaxVersionBytes, path), edit, original: true);
        }
        edit.OnRollback(() =>
        {
            // A version kept by another editor during this operation must survive too.
            if (versions.Except(NoteHistory.ListVersions(path, edit, Extension)).Any())
            {
                throw new NoteHistoryException();
            }
        });
        return versions;
    }

    private static HashSet<(string Path, string? Version)> SubpageTree(string? folder, string parentName, NoteFileEdit edit, bool preserve = false)
    {
        HashSet<(string Path, string? Version)> tree = [];
        if (folder is not null)
        {
            Visit(folder, parentName);
        }
        return tree;

        void Visit(string level, string parent)
        {
            edit.Expect(level, true);
            foreach ((string name, string path, string? child) in PagesIn(level, parent, edit))
            {
                string relative = path[(folder!.Length + 1)..];
                tree.Add((relative, null));
                if (preserve)
                {
                    edit.RequireResolvedHistory(NoteHistory.FolderFor(path));
                }
                IReadOnlyList<NoteVersion> versions = preserve ? PreservePage(path, edit) : NoteHistory.BoundedPlainVersions(path, edit);
                foreach (NoteVersion version in versions)
                {
                    tree.Add((relative, NoteHistory.FileName(version)));
                }
                if (child is not null)
                {
                    tree.Add((child[(folder.Length + 1)..], null));
                    Visit(child, name);
                }
            }
        }
    }

    private void MoveTree(Entry source, string target, string folderTarget, string newName, bool caseOnly,
        NoteFileEdit? edit, byte[]? rewritten = null, IReadOnlyList<NoteVersion>? preservedVersions = null)
    {
        if (edit is not null)
        {
            edit.RelocationTarget = target;
            string? originalFolder = source.ChildFolder;
            HashSet<(string Path, string? Version)> originalTree = SubpageTree(originalFolder, source.Note.Name, edit, preserve: true);
            IReadOnlyList<NoteVersion> versions = preservedVersions ?? PreservePage(source.Note.Path, edit);
            StagePlainHistory(source.Note, target, newName, caseOnly, edit, versions);
            BeforeEditPublish?.Invoke();
            edit.Verify();
            CheckTree(source.Note, originalFolder);
            edit.PublishNote(source.Note.Path, target, rewritten);
            if (originalFolder is not null)
            {
                BeforeFolderMove?.Invoke();
                edit.Relocate(originalFolder, folderTarget, true);
            }
            edit.BeforeCommit(CheckMovedTree);
            edit.AfterRetirement(CheckMovedTree);
            return;

            void CheckMovedTree()
            {
                CheckTree(new NoteInfo(newName, source.Note.Modified, target), originalFolder is null ? null : folderTarget);
                if (!caseOnly && SelectedChildFolder(source.Note, edit) is not null)
                {
                    throw new IOException("The original subpage folder changed.");
                }
            }

            void CheckTree(NoteInfo page, string? expected)
            {
                string? folder = SelectedChildFolder(page, edit);
                if (folder != expected || !originalTree.SetEquals(SubpageTree(folder, page.Name, edit)))
                {
                    throw new IOException("The subpages changed.");
                }
            }
        }
        if (!NoteHistory.MoveHistory(source.Note.Path, target, caseOnly))
        {
            throw new IOException($"{newName} already has a history.");
        }

        try
        {
            MoveFileAndFolder(source, target, folderTarget, newName, caseOnly);
        }
        catch (Exception)
        {
            try
            {
                NoteHistory.MoveHistory(target, source.Note.Path, caseOnly);
            }
            catch (Exception back) when (back is IOException or UnauthorizedAccessException)
            {
                // The history stays under the new name; the original error is the one to report.
            }

            throw;
        }
    }

    private static void StagePlainHistory(NoteInfo source, string target, string newName, bool caseOnly, NoteFileEdit edit,
        IReadOnlyList<NoteVersion> versions)
    {
        string from = NoteHistory.FolderFor(source.Path);
        string to = NoteHistory.FolderFor(target);
        edit.RequireResolvedHistory(from);
        edit.AfterRetirement(() => RequireVersions(target, versions, edit));
        if (edit.Exists(to, true))
        {
            // On a case-insensitive volume the spelling of the history follows the
            // note. Refuse a shared folder. Relocate also refuses a distinct target.
            if (!caseOnly || !edit.Exists(from, true) || edit.List(from).Count != versions.Count)
            {
                throw new IOException($"{newName} already has a history.");
            }
            foreach (NoteVersion version in versions)
            {
                _ = edit.Read(Path.Combine(from, NoteHistory.FileName(version)), NoteHistory.MaxVersionBytes);
            }
            edit.BeforeCommit(() =>
            {
                CheckOriginals();
                if (edit.List(from).Count != versions.Count)
                {
                    throw new NoteHistoryException();
                }
            }, () => edit.Relocate(from, to, true));
            return;
        }

        if (versions.Count > 0)
        {
            edit.EnsureFolder(to);
            foreach (NoteVersion version in versions)
            {
                string leaf = NoteHistory.FileName(version);
                edit.WriteNew(Path.Combine(to, leaf), edit.Read(Path.Combine(from, leaf), NoteHistory.MaxVersionBytes));
            }
        }
        edit.AfterRetirement(() => edit.RequireResolvedHistory(from));
        // A second editor may keep a version during publication. All original ids
        // remain occupied and readable until both version sets have been verified.
        edit.BeforeCommit(() =>
        {
            CheckOriginals();
            if (!NoteHistory.ListVersions(target, edit, Extension).SequenceEqual(versions))
            {
                throw new NoteHistoryException();
            }
        }, () => RetirePlainVersions(source.Path, versions, edit));

        void CheckOriginals()
        {
            edit.RequireResolvedHistory(from);
            if (!NoteHistory.ListVersions(source.Path, edit, Extension).SequenceEqual(versions))
            {
                throw new NoteHistoryException();
            }
        }
    }

    // After a plain note is deleted: the sealed versions it kept as a former sensitive note, unless a sensitive note
    // with the same stem owns them. They can't be read without a key, so one that can't be removed stays.
    private static void RemoveFormerSealedVersions(string notePath)
    {
        try
        {
            if (!NoteHistory.HasSameStemNote(notePath, SensitiveExtension))
            {
                NoteHistory.Remove(notePath, SensitiveExtension);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Left in place.
        }
    }

    private static void RetirePlainVersions(string path, IReadOnlyList<NoteVersion> versions, NoteFileEdit edit)
    {
        string folder = NoteHistory.FolderFor(path);
        // A second file with the id of a retired version was never listed; it stays behind, as any unknown file does.
        HashSet<NoteVersion> unlisted = [.. NoteHistory.UnlistedPlainVersions(path, edit)];
        foreach (NoteVersion version in versions)
        {
            edit.Reserve(NoteHistory.ReservationPath(folder, version.Id));
            edit.Discard(Path.Combine(folder, NoteHistory.FileName(version)));
        }
        RequireRetired();
        edit.AfterRetirement(RequireRetired);

        void RequireRetired()
        {
            if (!NoteHistory.ListVersions(path, edit, Extension).All(unlisted.Contains))
            {
                throw new NoteHistoryException();
            }
        }
    }

    private static void RequireVersions(string path, IReadOnlyList<NoteVersion> expected, NoteFileEdit edit)
    {
        if (!NoteHistory.ListVersions(path, edit, Extension).SequenceEqual(expected))
        {
            throw new NoteHistoryException();
        }
    }

    // Moves a note's file, then its child folder, never over anything. When the folder move fails the file goes back.
    private void MoveFileAndFolder(Entry source, string target, string folderTarget, string newName, bool caseOnly)
    {
        BeforeFileMove?.Invoke();
        // Re-checked right before the move: nothing is ever moved from or into a swapped-in link.
        RequirePlainNote(source.Note.Path, source.Note.Name);
        RequireRealFolder(Path.GetDirectoryName(target)!, source.Note.Name);
        if (source.ChildFolder is not null)
        {
            RequireRealFolder(source.ChildFolder, source.Note.Name);
        }

        try
        {
            File.Move(source.Note.Path, target, overwrite: false);
        }
        catch (IOException) when (!caseOnly && File.Exists(target))
        {
            // Created by someone else between the check and the move.
            throw new NoteExistsException(newName);
        }

        if (source.ChildFolder is null)
        {
            return;
        }

        try
        {
            BeforeFolderMove?.Invoke();
            RequireRealFolder(source.ChildFolder, source.Note.Name);
            RequireRealFolder(Path.GetDirectoryName(folderTarget)!, source.Note.Name);
            if (!caseOnly && (Directory.Exists(folderTarget) || File.Exists(folderTarget)))
            {
                throw new IOException($"{newName} already has a folder.");
            }

            Directory.Move(source.ChildFolder, folderTarget);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try
            {
                // Only back along real folders: never moved through a swapped-in link.
                if (IsRealFolderChain(Path.GetDirectoryName(target)!) && IsRealFolderChain(Path.GetDirectoryName(source.Note.Path)!))
                {
                    File.Move(target, source.Note.Path, overwrite: false);
                }
            }
            catch (Exception back) when (back is IOException or UnauthorizedAccessException)
            {
                // The note stays under its new name; the original error is the one to report.
            }

            throw;
        }
    }

    // Removes a child folder's .attachments with everything in it, only when it is a real folder (not a link or
    // reparse point); a file inside is deleted, never followed. Never throws: what can't be removed stays.
    private static void RemoveAttachmentsFolder(string folder)
    {
        try
        {
            DirectoryInfo info = new DirectoryInfo(folder);
            if (info.Exists && !IsLink(info))
            {
                info.Delete(recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Left in place.
        }
    }

    // Removes a folder only when it is empty; never follows a link and never throws.
    internal static void RemoveIfEmpty(string folder)
    {
        try
        {
            DirectoryInfo info = new DirectoryInfo(folder);
            if (info.Exists && !IsLink(info) && !info.EnumerateFileSystemInfos().Any())
            {
                info.Delete(recursive: false);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Left in place.
        }
    }

    // After a subpage moved away (job 617): its old level folder goes when it is now empty and every folder on the way
    // is still real; never the root, never a folder that still holds anything (a .history, an .attachments, any file).
    internal void RemoveOldLevel(string oldPath, NoteFileEdit? edit)
    {
        string? level = Path.GetDirectoryName(oldPath);
        if (level is null || Path.GetRelativePath(root, level) == ".")
        {
            return;
        }

        if (edit is not null)
        {
            edit.RemoveEmpty(level);
            return;
        }

        RemoveIfEmptyInside(level);
    }

    // RemoveIfEmpty, only when every folder from the root down to the one holding folder is real (no link).
    private void RemoveIfEmptyInside(string folder)
    {
        if (Path.GetDirectoryName(folder) is { } parent && IsRealFolderChain(parent))
        {
            RemoveIfEmpty(folder);
        }
    }

    // The re-check right before a write, move or delete on the paths without a journal edit (job 617): the note's
    // file is a plain file (no link) and every folder from the root down to the one holding it is real.
    private void RequirePlainNote(string path, string name)
    {
        RequireRealFolder(Path.GetDirectoryName(path) ?? root, name);
        if (!IsPlainFile(new FileInfo(path)))
        {
            throw new NoteChangedException(name);
        }
    }

    private void RequireRealFolder(string folder, string name)
    {
        if (!IsRealFolderChain(folder))
        {
            throw new NoteChangedException(name);
        }
    }

    // True when the root is a folder and every folder below it down to folder (inside the root) exists and is a real
    // folder, no link or reparse point. The root itself is the user's choice and may be a link.
    private bool IsRealFolderChain(string folder)
    {
        if (!Directory.Exists(root))
        {
            return false;
        }

        string relative = Path.GetRelativePath(root, Path.GetFullPath(folder));
        if (relative == ".")
        {
            return true;
        }

        string[] parts = relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        if (Path.IsPathRooted(relative) || parts.Length == 0 || parts[0] == "..")
        {
            return false;
        }

        string current = root;
        foreach (string part in parts)
        {
            current = Path.Combine(current, part);
            DirectoryInfo info = new DirectoryInfo(current);
            if (!info.Exists || IsLink(info))
            {
                return false;
            }
        }

        return true;
    }

    // A listed note and the folder holding its subpages.
    private sealed class Entry
    {
        public Entry(NoteInfo note, string? childFolder)
        {
            Note = note;
            ChildFolder = childFolder;
        }

        public NoteInfo Note { get; }

        public string? ChildFolder { get; }
    }

    private static NoteInfo? Find(IReadOnlyList<NoteInfo> notes, string name) => Match(notes, name, n => n.Name);
}
