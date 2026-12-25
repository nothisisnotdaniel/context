using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Context;

/// <summary>
/// The collapsed bullets of the desktop editor (job 587): per note, the index paths of the bullet list items that open
/// collapsed. A path is the child indices from the document down to the list item, joined by <c>.</c> (for example
/// <c>0.1.1.0</c>). Only index paths are kept, never note text; the note's file is never changed by them.
/// </summary>
internal static class CollapsedBullets
{
    /// <summary>The most paths kept for one note.</summary>
    public const int MaxPaths = 1000;

    /// <summary>The longest path.</summary>
    public const int MaxPathLength = 64;

    /// <summary>True when <paramref name="path"/> is 1 to 64 chars of ASCII digits and dots with no empty part.</summary>
    public static bool IsValidPath(string? path)
    {
        if (path is null || path.Length == 0 || path.Length > MaxPathLength || path[0] == '.' || path[^1] == '.')
        {
            return false;
        }

        for (int i = 0; i < path.Length; i++)
        {
            char c = path[i];
            if (c == '.')
            {
                if (path[i - 1] == '.')
                {
                    return false;
                }
            }
            else if (c is < '0' or > '9')
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// <paramref name="paths"/> distinct and sorted ordinally, or null when one is not a valid path
    /// (<see cref="IsValidPath"/>) or there are more than <see cref="MaxPaths"/>.
    /// </summary>
    public static IReadOnlyList<string>? Normalize(IEnumerable<string?>? paths)
    {
        if (paths is null)
        {
            return null;
        }

        SortedSet<string> sorted = new SortedSet<string>(StringComparer.Ordinal);
        int count = 0;
        foreach (string? path in paths)
        {
            count++;
            if (count > MaxPaths || !IsValidPath(path))
            {
                return null;
            }

            sorted.Add(path!);
        }

        return sorted.ToList();
    }
}

/// <summary>
/// <c>&lt;root&gt;/collapsed-bullets.json</c>: <c>{"notes":{"&lt;full name&gt;":["0.1", …]}}</c>. Read through
/// <see cref="BoundedFile"/> (at most <see cref="MaxBytes"/>) and written through <see cref="PrivateFile"/> with a temp
/// file and a move. Like <c>outline-notes.json</c>, a broken, foreign-shaped or oversized file is never overwritten: it
/// reads as empty (every note opens expanded) and a write refuses, leaving its bytes as they are. A valid entry has a
/// name that passes <see cref="RecentNotes.IsValidName"/> and at most <see cref="CollapsedBullets.MaxPaths"/> distinct,
/// valid paths. The root folder is never created here. Entries follow their notes (job 926): <see cref="Renamed"/>
/// carries a note's entry and its subpages' entries to the new name, <see cref="Removed"/> drops them, and every
/// <see cref="Set"/> drops the entries of notes that no longer exist, so the file does not grow with stale names.
/// </summary>
internal sealed class CollapsedBulletsStore
{
    /// <summary>The file's name in the root.</summary>
    public const string FileName = "collapsed-bullets.json";

    /// <summary>The largest file that is read (1 MiB).</summary>
    public const long MaxBytes = 1024 * 1024;

    private const string NotesKey = "notes";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    // Non-ASCII names are written as they are. Only the file is written this way; it is never put into HTML.
    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly string root;

    public CollapsedBulletsStore(string root)
    {
        this.root = root;
    }

    /// <summary>The file's full path.</summary>
    public string FilePath => Path.Combine(root, FileName);

    /// <summary>The stored entries (names ordinal). Empty when the file is missing or can't be used. Never throws.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Read() =>
        TryRead() ?? new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);

    /// <summary>
    /// As <see cref="Read"/>, but null when the file is there and can't be used (unreadable, over <see cref="MaxBytes"/>,
    /// not valid JSON or not of the shape); empty only when it is missing. Never throws.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>>? TryRead()
    {
        try
        {
            byte[] bytes = BoundedFile.Read(FilePath, MaxBytes);
            if (JsonNode.Parse(bytes) is not JsonObject document
                || document.Count != 1
                || document[NotesKey] is not JsonObject notes)
            {
                return null;
            }

            Dictionary<string, IReadOnlyList<string>> entries = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, JsonNode?> entry in notes)
            {
                if (!RecentNotes.IsValidName(entry.Key)
                    || entries.ContainsKey(entry.Key)
                    || entry.Value is not JsonArray array
                    || array.Count > CollapsedBullets.MaxPaths)
                {
                    return null;
                }

                List<string> paths = [];
                foreach (JsonNode? item in array)
                {
                    if (item is not JsonValue value
                        || value.GetValueKind() != JsonValueKind.String
                        || value.GetValue<string>() is not { } path
                        || !CollapsedBullets.IsValidPath(path)
                        || paths.Contains(path, StringComparer.Ordinal))
                    {
                        return null;
                    }

                    paths.Add(path);
                }

                entries[entry.Key] = paths;
            }

            return entries;
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Sets the paths of <paramref name="name"/> (an empty list removes its entry) and drops every entry whose name is
    /// not in <paramref name="existing"/> (the full names of the notes that exist; the note's own entry is always kept
    /// or set), then writes the file when that changes it. Returns false when nothing changed (nothing is written).
    /// Throws an <see cref="IOException"/> without touching the file when the file is there but can't be read (broken
    /// JSON, another shape, too large), an <see cref="ArgumentException"/> for an invalid name or paths, and an
    /// <see cref="IOException"/> (or <see cref="UnauthorizedAccessException"/>) when it can't be written.
    /// </summary>
    public bool Set(string name, IReadOnlyList<string> paths, IReadOnlySet<string> existing)
    {
        ArgumentNullException.ThrowIfNull(existing);
        if (!RecentNotes.IsValidName(name) || CollapsedBullets.Normalize(paths) is not { } normalized)
        {
            throw new ArgumentException("Not a note name with valid paths.", nameof(paths));
        }

        IReadOnlyDictionary<string, IReadOnlyList<string>> current = ReadForChange();
        Dictionary<string, IReadOnlyList<string>> next = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (KeyValuePair<string, IReadOnlyList<string>> entry in current)
        {
            if (string.Equals(entry.Key, name, StringComparison.Ordinal) || existing.Contains(entry.Key))
            {
                next[entry.Key] = entry.Value;
            }
        }

        if (normalized.Count == 0)
        {
            next.Remove(name);
        }
        else
        {
            next[name] = normalized;
        }

        return WriteIfChanged(current, next);
    }

    /// <summary>
    /// Moves the entry of <paramref name="oldName"/> and every <c>oldName/…</c> entry to the
    /// <paramref name="newName"/> prefix, keeping their paths (a moved entry replaces one already stored under its new
    /// name), and writes the file when that changes it. Returns the stored entries. Throws as <see cref="Set"/> does
    /// for a file that can't be read or written; nothing is written when nothing changes.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Renamed(string oldName, string newName)
    {
        IReadOnlyDictionary<string, IReadOnlyList<string>> current = ReadForChange();
        Dictionary<string, IReadOnlyList<string>> next = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        Dictionary<string, IReadOnlyList<string>> moved = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (KeyValuePair<string, IReadOnlyList<string>> entry in current)
        {
            if (string.Equals(entry.Key, oldName, StringComparison.Ordinal))
            {
                moved[newName] = entry.Value;
            }
            else if (RecentNotes.IsBelow(entry.Key, oldName))
            {
                moved[newName + entry.Key[oldName.Length..]] = entry.Value;
            }
            else
            {
                next[entry.Key] = entry.Value;
            }
        }

        foreach (KeyValuePair<string, IReadOnlyList<string>> entry in moved)
        {
            if (RecentNotes.IsValidName(entry.Key))
            {
                next[entry.Key] = entry.Value;
            }
        }

        WriteIfChanged(current, next);
        return next;
    }

    /// <summary>
    /// Drops the entry of <paramref name="name"/> and every <c>name/…</c> entry and writes the file when that changes
    /// it. Returns the stored entries. Throws as <see cref="Set"/> does for a file that can't be read or written;
    /// nothing is written when nothing changes.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Removed(string name)
    {
        IReadOnlyDictionary<string, IReadOnlyList<string>> current = ReadForChange();
        Dictionary<string, IReadOnlyList<string>> next = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (KeyValuePair<string, IReadOnlyList<string>> entry in current)
        {
            if (!string.Equals(entry.Key, name, StringComparison.Ordinal) && !RecentNotes.IsBelow(entry.Key, name))
            {
                next[entry.Key] = entry.Value;
            }
        }

        WriteIfChanged(current, next);
        return next;
    }

    // The stored entries for a change; a file that is there but can't be used is refused and left as it is.
    private IReadOnlyDictionary<string, IReadOnlyList<string>> ReadForChange() =>
        TryRead() ?? throw new IOException($"{FileName} can't be read, so it is left as it is.");

    // Writes next when it differs from current (same names with the same paths); true when it wrote.
    private bool WriteIfChanged(
        IReadOnlyDictionary<string, IReadOnlyList<string>> current,
        IReadOnlyDictionary<string, IReadOnlyList<string>> next)
    {
        bool same = current.Count == next.Count
            && current.All(e => next.TryGetValue(e.Key, out IReadOnlyList<string>? paths)
                && paths.SequenceEqual(e.Value, StringComparer.Ordinal));
        if (same)
        {
            return false;
        }

        Write(next);
        return true;
    }

    // Writes the entries (names sorted ordinally) through a temp file and a move; no temp file is left behind.
    private void Write(IReadOnlyDictionary<string, IReadOnlyList<string>> entries)
    {
        JsonObject notes = new();
        foreach (KeyValuePair<string, IReadOnlyList<string>> entry in entries.OrderBy(e => e.Key, StringComparer.Ordinal))
        {
            JsonArray array = new();
            foreach (string path in entry.Value)
            {
                array.Add(path);
            }

            notes[entry.Key] = array;
        }

        JsonObject document = new() { [NotesKey] = notes };
        byte[] bytes = Utf8NoBom.GetBytes(document.ToJsonString(WriteOptions) + "\n");
        string temp = Path.Combine(root, $".{FileName}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (FileStream stream = PrivateFile.OpenNew(temp))
            {
                stream.Write(bytes);
            }

            File.Move(temp, FilePath, overwrite: true);
        }
        finally
        {
            // A failed clean-up must not hide the write's own exception.
            try
            {
                if (File.Exists(temp))
                {
                    File.Delete(temp);
                }
            }
            catch (Exception)
            {
                // The temp file stays; it is not a note and the next write uses another name.
            }
        }
    }
}
