namespace Context;

/// <summary>
/// The outline notes (job 584): full names of the notes that open in the desktop editor's outline mode, where every
/// top-level block is a bullet. Distinct and compared ordinally; the order carries no meaning. Every step is pure and
/// returns a new list. The flag lives only here, never in the note, whose file stays plain Markdown.
/// </summary>
internal static class OutlineNotes
{
    /// <summary><paramref name="name"/> appended at the end; the same list when the name is already there.</summary>
    public static IReadOnlyList<string> Add(IReadOnlyList<string> list, string name) =>
        list.Contains(name, StringComparer.Ordinal) ? list : [.. list, name];

    /// <summary>The list without <paramref name="name"/> (only that name; its subpages keep their flags).</summary>
    public static IReadOnlyList<string> Remove(IReadOnlyList<string> list, string name) =>
        list.Where(n => !string.Equals(n, name, StringComparison.Ordinal)).ToList();

    /// <summary>
    /// <paramref name="oldName"/> and every <c>oldName/…</c> entry renamed to the <paramref name="newName"/> prefix,
    /// each keeping its place; later duplicates are dropped so the first one stays.
    /// </summary>
    public static IReadOnlyList<string> Renamed(IReadOnlyList<string> list, string oldName, string newName) =>
        list.Select(n => string.Equals(n, oldName, StringComparison.Ordinal)
                ? newName
                : RecentNotes.IsBelow(n, oldName) ? newName + n[oldName.Length..] : n)
            .Distinct(StringComparer.Ordinal)
            .ToList();

    /// <summary>The list without <paramref name="name"/> and every <c>name/…</c> entry.</summary>
    public static IReadOnlyList<string> Removed(IReadOnlyList<string> list, string name) =>
        list.Where(n => !string.Equals(n, name, StringComparison.Ordinal) && !RecentNotes.IsBelow(n, name)).ToList();

    /// <summary>
    /// True when <paramref name="text"/> has nothing but blank lines after its title line (a text without one: when it
    /// is all blank). The title line is the editor's hidden title: a first line <c># &lt;title&gt;</c> whose title,
    /// trimmed and in any case, is <paramref name="name"/> or its last part. Only such a prose note may be made an
    /// outline note.
    /// </summary>
    public static bool IsBodyEmpty(string text, string name)
    {
        string body = text;
        if (text.StartsWith("# ", StringComparison.Ordinal))
        {
            int end = text.IndexOf('\n', StringComparison.Ordinal);
            string title = (end < 0 ? text[2..] : text[2..end]).Trim().ToLowerInvariant();
            string full = name.Trim().ToLowerInvariant();
            string last = full[(full.LastIndexOf('/') + 1)..].Trim();
            if (title.Length > 0 && (title == full || title == last))
            {
                body = end < 0 ? "" : text[(end + 1)..];
            }
        }

        return string.IsNullOrWhiteSpace(body);
    }
}

/// <summary>
/// <c>&lt;root&gt;/outline-notes.json</c>: <c>{"outline":["&lt;full name&gt;", …]}</c>, distinct names. Read through
/// <see cref="BoundedFile"/> (at most <see cref="MaxBytes"/>) and written through <see cref="PrivateFile"/> with a temp
/// file and a move (<see cref="NameListFile"/>). Unlike <c>pinned.json</c> a broken or oversized file is never
/// overwritten: it reads as empty (every note opens as prose) and a write refuses, leaving its bytes as they are. The
/// root folder is never created here.
/// </summary>
internal sealed class OutlineNotesStore
{
    /// <summary>The file's name in the root.</summary>
    public const string FileName = "outline-notes.json";

    /// <summary>The largest file that is read (1 MiB).</summary>
    public const long MaxBytes = 1024 * 1024;

    private const string OutlineKey = "outline";

    private readonly string root;

    public OutlineNotesStore(string root)
    {
        this.root = root;
    }

    /// <summary>The file's full path.</summary>
    public string FilePath => Path.Combine(root, FileName);

    /// <summary>
    /// The stored names. Empty when the file is missing, unreadable, over <see cref="MaxBytes"/>, not valid JSON or
    /// not of the stated shape (a duplicate, or a name that fails <see cref="RecentNotes.IsValidName"/>). Never throws.
    /// </summary>
    public IReadOnlyList<string> Read() => NameListFile.Read(FilePath, OutlineKey, int.MaxValue, MaxBytes);

    /// <summary>
    /// Writes <paramref name="names"/> through a temp file and a move. Throws an <see cref="IOException"/> (or
    /// <see cref="UnauthorizedAccessException"/>) when it can't be written, and an <see cref="IOException"/> without
    /// touching the file when the file is there but can't be read (broken JSON, another shape, too large).
    /// </summary>
    public void Write(IReadOnlyList<string> names)
    {
        if (NameListFile.TryRead(FilePath, OutlineKey, int.MaxValue, MaxBytes) is null)
        {
            throw new IOException($"{FileName} can't be read, so it is left as it is.");
        }

        NameListFile.Write(root, FileName, OutlineKey, names);
    }

    /// <summary>
    /// Reads the list, applies <paramref name="step"/> and writes the result when it differs (<see cref="Write"/>'s
    /// exceptions). Returns the list now stored.
    /// </summary>
    public IReadOnlyList<string> Change(Func<IReadOnlyList<string>, IReadOnlyList<string>> step)
    {
        IReadOnlyList<string> current = Read();
        IReadOnlyList<string> next = step(current);
        if (!next.SequenceEqual(current, StringComparer.Ordinal))
        {
            Write(next);
        }

        return next;
    }
}
