using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Context;

/// <summary>
/// One kept version of a note: its id (<c>yyyyMMdd'T'HHmmssfff'Z'[-n]</c>), the UTC time in the id, the file's length,
/// for a sealed version the title it is sealed under, and whether the user protected it, with the name they gave it.
/// </summary>
internal sealed record NoteVersion
{
    public NoteVersion(string id, DateTime savedUtc, long length, string? sealedTitle, bool isProtected = false, string? name = null)
    {
        Id = id;
        SavedUtc = savedUtc;
        Length = length;
        SealedTitle = sealedTitle;
        Protected = isProtected;
        Name = name;
    }

    public string Id { get; }

    public DateTime SavedUtc { get; }

    public long Length { get; }

    /// <summary>The exact title a sealed version is sealed under; <c>null</c> for a plain version.</summary>
    public string? SealedTitle { get; }

    /// <summary>True when the user protected this version: the limits never remove it.</summary>
    public bool Protected { get; }

    /// <summary>The name the user gave a protected plain version; <c>null</c> for none and for every sealed version.</summary>
    public string? Name { get; }

    public override string ToString() => nameof(NoteVersion);
}

/// <summary>Thrown when a version can't be kept or the history can't be read. The message is a fixed text.</summary>
internal sealed class NoteHistoryException : IOException
{
    public NoteHistoryException()
        : base("Can't use the note history.")
    {
    }
}

/// <summary>What <see cref="NoteHistory.ProtectVersion"/> or <see cref="NoteHistory.UnprotectVersion"/> did.</summary>
internal enum VersionChange
{
    /// <summary>The version's file has its new name.</summary>
    Done,

    /// <summary>There is no such version, or it already is what was asked for. Nothing changed.</summary>
    Missing,

    /// <summary>The note already has <see cref="NoteHistory.MaxProtectedPerNote"/> protected versions. Nothing changed.</summary>
    LimitReached,

    /// <summary>The name can't be used (see <see cref="NoteHistory.TryCleanName"/>). Nothing changed.</summary>
    InvalidName,
}

/// <summary>One note whose history would lose versions by age: the note and how many would go.</summary>
internal sealed record ThinnableNote
{
    public ThinnableNote(NoteInfo note, bool sensitive, int count)
    {
        Note = note;
        Sensitive = sensitive;
        Count = count;
    }

    public NoteInfo Note { get; }

    /// <summary>True for a sensitive note, whose versions are sealed.</summary>
    public bool Sensitive { get; }

    /// <summary>How many of its versions would go.</summary>
    public int Count { get; }

    public override string ToString() => nameof(ThinnableNote);
}

/// <summary>What thinning every note by age would remove at one moment (<see cref="NoteHistory.Thinnable"/>).</summary>
internal sealed record ThinnableHistory
{
    public ThinnableHistory(DateTime asOfUtc, IReadOnlyList<ThinnableNote> notes)
    {
        AsOfUtc = asOfUtc;
        Notes = notes;
    }

    /// <summary>The time the versions' ages were counted from; <see cref="NoteHistory.ThinByAge"/> takes the same one.</summary>
    public DateTime AsOfUtc { get; }

    /// <summary>The notes that would lose at least one version: the plain ones in list order, then the sensitive ones.</summary>
    public IReadOnlyList<ThinnableNote> Notes { get; }

    public override string ToString() => nameof(ThinnableHistory);
}

/// <summary>
/// The kept versions of notes. A note <c>&lt;folder&gt;/&lt;Title&gt;.md</c> keeps its versions as
/// <c>&lt;folder&gt;/.history/&lt;Title&gt;/&lt;id&gt;.md</c>, a sensitive <c>&lt;root&gt;/&lt;Title&gt;.ctxs</c> as
/// <c>&lt;root&gt;/.history/&lt;Title&gt;/&lt;id&gt;~&lt;sealed title&gt;.ctxs</c>. A version is the note file's
/// previous bytes, unchanged. A version the user protected has a <c>!</c> after its id: <c>&lt;id&gt;!.md</c>,
/// <c>&lt;id&gt;!&lt;encoded name&gt;.md</c> or <c>&lt;id&gt;!~&lt;sealed title&gt;.ctxs</c> (never a name, which would be
/// readable). Each note keeps at most <see cref="MaxVersionsPerNote"/> unprotected versions and
/// <see cref="MaxBytesPerNote"/> bytes of them; besides those the user can protect up to
/// <see cref="MaxProtectedPerNote"/>, which are never removed by these limits. Once the user agreed to it, the unprotected
/// versions are also thinned out by age: all of the last 7 days stay, one per day for 3 months and one per week before
/// that. Links and reparse points are never followed or written through.
/// </summary>
internal sealed partial class NoteHistory
{
    /// <summary>The folder next to the notes of one level that holds their versions.</summary>
    public const string FolderName = ".history";

    /// <summary>The most unprotected versions one note keeps.</summary>
    public const int MaxVersionsPerNote = 50;

    /// <summary>The most bytes the unprotected versions of one note take together (25 MB).</summary>
    public const long MaxBytesPerNote = 25L * 1024 * 1024;

    /// <summary>The most versions of one note (of its own kind) that can be protected.</summary>
    public const int MaxProtectedPerNote = 50;

    /// <summary>The longest name of a protected version, in UTF-16 characters.</summary>
    public const int MaxNameLength = 60;

    /// <summary>The largest version file <see cref="TryRead"/> reads (8 MB, the largest sealed note).</summary>
    public const long MaxVersionBytes = 8L * 1024 * 1024;

    private const string IdFormat = "yyyyMMdd'T'HHmmssfff'Z'";

    private const string PlainExtension = ".md";

    // Follows the id in the file name of a protected version.
    private const char ProtectedMark = '!';

    // The characters of a version's name that its file name holds as %XX: those Windows refuses in a file name, the ~
    // that starts a sealed title, and the % itself.
    private const string EncodedCharacters = "\\/:*?\"<>|~%";

    private const int MaxSameMillisecond = 1000;

    // The zones of thinning by age: every version of the last days stays, then the newest of each day for some calendar
    // months, then the newest of each week.
    private const int AllVersionsDays = 7;

    private const int DailyMonths = 3;

    // Orders versions by their time, then their -n counter (ascending: oldest first).
    private static readonly Comparer<Entry> ByAge = Comparer<Entry>.Create((a, b) =>
    {
        int byTime = a.Version.SavedUtc.CompareTo(b.Version.SavedUtc);
        return byTime != 0 ? byTime : a.Sequence.CompareTo(b.Sequence);
    });

    // Job 876: the case probe a test put in place for the calling flow only (and the tasks it starts); null uses
    // NoteStore.NameIgnoresCase.
    private static readonly AsyncLocal<Func<string, string, bool>?> TestCaseProbe = new AsyncLocal<Func<string, string, bool>?>();

    private readonly NoteStore store;
    private readonly Func<DateTime> utcNow;
    private readonly Func<bool>? agreed;
    private readonly TimeZoneInfo zone;

    /// <summary>
    /// <paramref name="agreed"/> says whether the user agreed to thinning by age; it is asked each time a version was
    /// kept, and without it nothing is thinned by age. <paramref name="zone"/> (UTC when not given) says which day a
    /// version belongs to.
    /// </summary>
    public NoteHistory(NoteStore store, Func<DateTime> utcNow, Func<bool>? agreed = null, TimeZoneInfo? zone = null)
    {
        this.store = store;
        this.utcNow = utcNow;
        this.agreed = agreed;
        this.zone = zone ?? TimeZoneInfo.Utc;
    }

    /// <summary>
    /// Keeps <paramref name="bytes"/> (the note's previous file content) as a new version of the note at
    /// <paramref name="notePath"/>: plain as <c>&lt;id&gt;.md</c>, or with <paramref name="sealedTitle"/> as
    /// <c>&lt;id&gt;~&lt;sealedTitle&gt;.ctxs</c>, with <see cref="FileMode.CreateNew"/> and mode <c>0600</c> off
    /// Windows. The id comes from the clock; a taken id gets <c>-1</c>, <c>-2</c>, ... Writes nothing and returns
    /// <c>null</c> when the newest version of the same kind holds the same bytes. Then removes unprotected
    /// versions until the caps hold, the oldest first or, once the user agreed, by age (see <see cref="Thinnable"/>),
    /// never a protected one or the one just written. Throws
    /// <see cref="ArgumentException"/> for a <paramref name="sealedTitle"/> that is not a stored file stem (nothing
    /// written) and <see cref="NoteHistoryException"/> when the version can't be written.
    /// </summary>
    public string? Keep(string notePath, byte[] bytes, string? sealedTitle = null, NoteFileEdit? edit = null)
    {
        if (sealedTitle is not null && !IsStoredTitle(sealedTitle))
        {
            throw new ArgumentException("Not a valid sealed title.", nameof(sealedTitle));
        }

        string extension = sealedTitle is null ? PlainExtension : NoteStore.SensitiveExtension;
        try
        {
            if (edit is null && !store.Contains(notePath))
            {
                throw new NoteHistoryException();
            }
            if (extension == PlainExtension)
            {
                RequirePlainOwner(notePath, edit);
                edit?.BeforeCommit(() => RequirePlainOwner(notePath, edit));
            }

            string folder = edit is null ? PrepareFolder(notePath) : FolderFor(notePath);
            edit?.EnsureFolder(folder);
            List<Entry> existing = ListFolder(folder, null, edit);
            Entry? newest = existing.Where(e => e.Extension == extension).OrderByDescending(e => e, ByAge).FirstOrDefault();
            if (newest is not null && newest.Version.Length == bytes.Length
                && (edit?.Read(newest.Path, MaxVersionBytes) ?? ReadVersion(newest.Path)).AsSpan().SequenceEqual(bytes))
            {
                return null;
            }

            string baseId = utcNow().ToString(IdFormat, CultureInfo.InvariantCulture);
            HashSet<string> taken = new(existing.Select(e => e.Version.Id), StringComparer.Ordinal);
            for (int n = 0; n < MaxSameMillisecond; n++)
            {
                string id = n == 0 ? baseId : baseId + "-" + n.ToString(CultureInfo.InvariantCulture);
                string reservation = ReservationPath(folder, id);
                if (taken.Contains(id) || (edit?.Exists(reservation) ?? File.Exists(reservation)))
                {
                    continue;
                }

                string path = Path.Combine(folder, FileName(id, sealedTitle, false, null));
                try
                {
                    if (edit is null)
                    {
                        PrivateFile.Write(path, bytes);
                    }
                    else
                    {
                        edit.WriteNew(path, bytes);
                    }
                }
                catch (IOException) when (edit is null && File.Exists(path))
                {
                    continue;
                }

                Prune(folder, id, edit, extension);
                return id;
            }

            throw new NoteHistoryException();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException && e is not NoteHistoryException)
        {
            throw new NoteHistoryException();
        }
    }

    /// <summary>
    /// Writes <paramref name="bytes"/> as the sealed copy of the plain <paramref name="version"/> of the note at
    /// <paramref name="notePath"/>, with its id and its protection but without its name, which a sealed version's file
    /// name would show (<see cref="FileMode.CreateNew"/>, <c>0600</c> off Windows), and returns its path; no pruning.
    /// Used when a note is marked sensitive and its plain versions are sealed. Throws
    /// <see cref="ArgumentException"/> for an invalid id or title and <see cref="NoteHistoryException"/> when it can't write.
    /// </summary>
    public string KeepSealedCopy(string notePath, NoteVersion version, string sealedTitle, byte[] bytes, NoteFileEdit? edit = null)
    {
        if (!IsStoredTitle(sealedTitle) || ParseId(version.Id) is null)
        {
            throw new ArgumentException("Not a valid version.", nameof(version));
        }

        try
        {
            if (edit is null && !store.Contains(notePath))
            {
                throw new NoteHistoryException();
            }

            string path = Path.Combine(
                edit is null ? PrepareFolder(notePath) : FolderFor(notePath),
                FileName(version.Id, sealedTitle, version.Protected, null));
            if (edit is null)
            {
                PrivateFile.Write(path, bytes);
            }
            else
            {
                edit.WriteNew(path, bytes);
            }
            return path;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException && e is not NoteHistoryException)
        {
            throw new NoteHistoryException();
        }
    }

    /// <summary>
    /// The versions of <paramref name="note"/> of its own kind (<c>.md</c> versions for a plain note, sealed ones for a
    /// <c>.ctxs</c>), newest first. Only regular files with a valid version name count (a sealed one also needs a
    /// stored file stem). Of two files with the same id (a sync copy) one is listed: a protected one first, then the
    /// first by name. A missing history is empty; a <c>.history</c> or note
    /// folder that is a file, a link or a reparse point, or that can't be read, throws <see cref="NoteHistoryException"/>.
    /// </summary>
    public IReadOnlyList<NoteVersion> Versions(NoteInfo note, NoteFileEdit? edit = null) =>
        ListVersions(note.Path, edit, KindOf(note.Path));

    // The plain versions of a note whose files are about to be read. This only bounds the reading: a removed protection
    // can leave more unprotected versions than Keep allows, and the next kept version prunes them.
    internal static IReadOnlyList<NoteVersion> BoundedPlainVersions(string path, NoteFileEdit? edit)
    {
        IReadOnlyList<NoteVersion> versions = ListVersions(path, edit, PlainExtension);
        if (versions.Count > MaxVersionsPerNote + MaxProtectedPerNote || versions.Any(v => v.Length > MaxVersionBytes)
            || versions.Sum(v => v.Length) > MaxBytesPerNote + MaxProtectedPerNote * MaxVersionBytes)
        {
            throw new NoteHistoryException();
        }
        return versions;
    }

    internal static IReadOnlyList<NoteVersion> ListVersions(string notePath, NoteFileEdit? edit, string? extension)
    {
        // Job 895: a note with a Windows device name is no note anywhere (NoteStore.IsPlainFile), so it has no versions.
        if (DeviceNames.IsDevicePath(notePath))
        {
            return [];
        }

        try
        {
            if (extension == PlainExtension)
            {
                RequirePlainOwner(notePath, edit);
            }
            return ListFolder(FolderFor(notePath), extension, edit)
                .OrderByDescending(e => e, ByAge)
                .Select(e => e.Version)
                .ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException && e is not NoteHistoryException)
        {
            throw new NoteHistoryException();
        }
    }

    /// <summary>
    /// True when the newest version of the note at <paramref name="notePath"/> (of its own kind, found like
    /// <see cref="Versions"/>) was kept less than <paramref name="gap"/> ago on this history's clock. False with no
    /// version, and for a newest version from the future. Throws <see cref="NoteHistoryException"/> like
    /// <see cref="Versions"/>.
    /// </summary>
    public bool KeptWithin(string notePath, TimeSpan gap, NoteFileEdit? edit = null)
    {
        try
        {
            if (KindOf(notePath) == PlainExtension)
            {
                RequirePlainOwner(notePath, edit);
            }
            Entry? newest = ListFolder(FolderFor(notePath), KindOf(notePath), edit).OrderByDescending(e => e, ByAge).FirstOrDefault();
            if (newest is null)
            {
                return false;
            }

            TimeSpan age = utcNow() - newest.Version.SavedUtc;
            return age >= TimeSpan.Zero && age < gap;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException && e is not NoteHistoryException)
        {
            throw new NoteHistoryException();
        }
    }

    /// <summary>
    /// Reads the version <paramref name="id"/> of <paramref name="note"/> (found like <see cref="Versions"/>, never
    /// through a link, at most <see cref="MaxVersionBytes"/>). False when there is no such version or it can't be read.
    /// </summary>
    public bool TryRead(NoteInfo note, string id, out byte[]? bytes, NoteFileEdit? edit = null)
    {
        bytes = null;
        try
        {
            if (KindOf(note.Path) == PlainExtension)
            {
                RequirePlainOwner(note.Path, edit);
            }
            Entry? match = ListFolder(FolderFor(note.Path), KindOf(note.Path), edit)
                .FirstOrDefault(e => string.Equals(e.Version.Id, id, StringComparison.Ordinal));
            if (match is null)
            {
                return false;
            }

            bytes = edit?.Read(match.Path, MaxVersionBytes) ?? ReadVersion(match.Path);
            edit?.Verify();
            if (KindOf(note.Path) == PlainExtension)
            {
                RequirePlainOwner(note.Path, edit);
            }
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            bytes = null;
            return false;
        }
    }

    /// <summary>
    /// Protects the version <paramref name="id"/> of <paramref name="note"/> (found like <see cref="Versions"/>) from the
    /// limits, with an optional <paramref name="name"/> (see <see cref="TryCleanName"/>; a sealed version takes none).
    /// Only its file name changes, in one rename that never replaces a file; with <paramref name="edit"/> through it,
    /// committed here. Throws <see cref="NoteHistoryException"/> when the history can't be read or the rename fails.
    /// </summary>
    public VersionChange ProtectVersion(NoteInfo note, string id, string? name, out NoteVersion? changed, NoteFileEdit? edit = null)
    {
        changed = null;
        if (!TryCleanName(name, out string? clean) || (clean is not null && KindOf(note.Path) != PlainExtension))
        {
            return VersionChange.InvalidName;
        }

        return Mark(note, id, true, clean, out changed, edit);
    }

    /// <summary>
    /// Takes the protection (and name) off the version <paramref name="id"/> of <paramref name="note"/>, like
    /// <see cref="ProtectVersion"/>. Removes no version: the next <see cref="Keep"/> applies the limits to it again.
    /// </summary>
    public VersionChange UnprotectVersion(NoteInfo note, string id, out NoteVersion? changed, NoteFileEdit? edit = null) =>
        Mark(note, id, false, null, out changed, edit);

    /// <summary>
    /// The name of a protected version as it is kept: trimmed, <c>null</c> when nothing is left. False for one over
    /// <see cref="MaxNameLength"/> characters or with a line break, a control or an invisible character
    /// (<see cref="SafeText.IsInvisible"/>).
    /// </summary>
    internal static bool TryCleanName(string? name, out string? clean)
    {
        clean = name?.Trim();
        if (string.IsNullOrEmpty(clean))
        {
            clean = null;
            return true;
        }

        if (clean.Length > MaxNameLength)
        {
            return false;
        }

        for (int i = 0; i < clean.Length; i++)
        {
            // The low half of a valid pair is never invisible on its own, so every index can be asked.
            if (char.IsControl(clean[i]) || SafeText.IsInvisible(clean, i))
            {
                return false;
            }
        }

        return true;
    }

    private VersionChange Mark(NoteInfo note, string id, bool protect, string? name, out NoteVersion? changed, NoteFileEdit? edit)
    {
        changed = null;
        try
        {
            string kind = KindOf(note.Path);
            if (edit is null && !store.Contains(note.Path))
            {
                throw new NoteHistoryException();
            }
            if (kind == PlainExtension)
            {
                RequirePlainOwner(note.Path, edit);
                edit?.BeforeCommit(() => RequirePlainOwner(note.Path, edit));
            }

            string folder = FolderFor(note.Path);
            List<Entry> entries = ListFolder(folder, kind, edit);
            Entry? entry = entries.FirstOrDefault(e => string.Equals(e.Version.Id, id, StringComparison.Ordinal));
            if (entry is null || entry.Version.Protected == protect)
            {
                return VersionChange.Missing;
            }
            if (protect && entries.Count(e => e.Version.Protected) >= MaxProtectedPerNote)
            {
                return VersionChange.LimitReached;
            }

            NoteVersion marked = new NoteVersion(
                entry.Version.Id, entry.Version.SavedUtc, entry.Version.Length, entry.Version.SealedTitle, protect, name);
            string target = Path.Combine(folder, FileName(marked));
            if (edit is null)
            {
                File.Move(entry.Path, target, overwrite: false);
            }
            else
            {
                edit.Relocate(entry.Path, target);
                edit.Commit();
            }

            changed = marked;
            return VersionChange.Done;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException && e is not NoteHistoryException)
        {
            throw new NoteHistoryException();
        }
    }

    /// <summary>
    /// What thinning by age would remove now from every note, plain and sensitive, whether or not the user agreed.
    /// Reads only file names and lengths, never a version's content. In the time zone of this history all unprotected
    /// versions of the last 7 days stay, the newest of each day for 3 months and the newest of each week (from Monday)
    /// before that. Where a note is still over <see cref="MaxVersionsPerNote"/> or <see cref="MaxBytesPerNote"/>, the
    /// last 7 days go down to one per day, then the daily versions to one per week, then the oldest go, one at a time and
    /// only until the limits hold. A note whose history can't be read is left out.
    /// </summary>
    public ThinnableHistory Thinnable()
    {
        DateTime asOfUtc = utcNow();
        List<ThinnableNote> found = [];
        foreach ((NoteInfo note, bool sensitive) in store.List().Select(n => (n, false))
            .Concat(store.ListSensitive().Select(n => (n, true))))
        {
            try
            {
                int count = DeviceNames.IsDevicePath(note.Path) ? 0 : ByAgeOf(note.Path, asOfUtc, null).Count;
                if (count == 0)
                {
                    continue;
                }

                if (!sensitive)
                {
                    RequirePlainOwner(note.Path, null);
                }

                found.Add(new ThinnableNote(note, sensitive, count));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Its versions can't be listed or have no clear owner, so none of them would go.
            }
        }

        return new ThinnableHistory(asOfUtc, found);
    }

    /// <summary>
    /// Removes what <see cref="Thinnable"/> counts for <paramref name="note"/> at <paramref name="asOfUtc"/>; only for a
    /// user who agreed. With <paramref name="edit"/> (a plain note) all of it goes or, when this throws
    /// <see cref="NoteHistoryException"/>, nothing. Without it each version goes on its own: false when one could not be
    /// removed, while the others went. <paramref name="removed"/> says how many went. With <paramref name="confirmed"/>,
    /// the count the user agreed to, a note that would now lose another number loses nothing and this throws.
    /// </summary>
    public bool ThinByAge(NoteInfo note, DateTime asOfUtc, out int removed, NoteFileEdit? edit = null,
        int? confirmed = null)
    {
        removed = 0;
        try
        {
            if (edit is null && !store.Contains(note.Path))
            {
                throw new NoteHistoryException();
            }
            if (KindOf(note.Path) == PlainExtension)
            {
                RequirePlainOwner(note.Path, edit);
                edit?.BeforeCommit(() => RequirePlainOwner(note.Path, edit));
            }

            IReadOnlyList<Entry> going = ByAgeOf(note.Path, asOfUtc, edit);
            if (confirmed is { } count && going.Count != count)
            {
                throw new NoteHistoryException();
            }

            if (edit is not null)
            {
                foreach (Entry entry in going)
                {
                    RemoveVersion(entry, edit);
                }

                edit.Commit();
                removed = going.Count;
                return true;
            }

            bool complete = true;
            foreach (Entry entry in going)
            {
                try
                {
                    RemoveVersion(entry, null);
                    removed++;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    complete = false;
                }
            }

            return complete;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException && e is not NoteHistoryException)
        {
            throw new NoteHistoryException();
        }
    }

    // What thinning by age removes from the note's versions of its own kind.
    private List<Entry> ByAgeOf(string notePath, DateTime asOfUtc, NoteFileEdit? edit) =>
        PlanByAge(Unprotected(FolderFor(notePath), KindOf(notePath), edit), null, asOfUtc, zone);

    /// <summary>
    /// Removes the versions of the note at <paramref name="notePath"/> (only those with <paramref name="extension"/>,
    /// <c>.md</c> or <c>.ctxs</c>, when given), then its history folder and the <c>.history</c> folder when they are
    /// empty. Never follows a link. Throws <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> when a
    /// version can't be removed.
    /// </summary>
    public void RemoveHistory(string notePath, string? extension = null) => Remove(notePath, extension);

    // The history folder of the note at notePath: <its folder>/.history/<its file stem>.
    internal static string FolderFor(string notePath)
    {
        string stem = Path.GetFileNameWithoutExtension(notePath);
        string folder = Path.Combine(Path.GetDirectoryName(notePath) ?? string.Empty, FolderName, stem);
        // Win32 normally strips a trailing space or dot on a directory component. Address the
        // exact stored stem so two different Markdown files can keep independent histories.
        return OperatingSystem.IsWindows() && (stem.EndsWith(' ') || stem.EndsWith('.')) ? ExtendedWindowsPath(folder) : folder;
    }

    // A version file found by ListFolder. FolderFor gives an extended path (\\?\, Windows only, a stem ending in a
    // space or a dot), which BoundedFile.Read(path) refuses as a device prefix (job 895), so that path is opened here and
    // read through the stream's checks; its name is a version id, never a device name.
    private static byte[] ReadVersion(string path)
    {
        if (!path.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            return BoundedFile.Read(path, MaxVersionBytes);
        }

        using FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return BoundedFile.Read(stream, MaxVersionBytes);
    }

    internal static string ExtendedWindowsPath(string path) => path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path
        : path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;

    // See RemoveHistory.
    internal static void Remove(string notePath, string? extension)
    {
        // Checked here and again right before the delete loop below; the second check is intended.
        if (extension != NoteStore.SensitiveExtension)
        {
            RequirePlainOwner(notePath, null);
        }
        string parent = Path.Combine(Path.GetDirectoryName(notePath) ?? string.Empty, FolderName);
        string folder = FolderFor(notePath);
        DirectoryInfo parentInfo = new DirectoryInfo(parent);
        DirectoryInfo info = new DirectoryInfo(folder);
        if (!parentInfo.Exists || NoteStore.IsLink(parentInfo) || !info.Exists || NoteStore.IsLink(info))
        {
            return;
        }

        // Ownership again right before the deletes (PR #7 review): a same-stem note of the removed kind that appeared
        // since the caller checked keeps its versions. The file system can't tie a check to a delete, so one that appears
        // during the loop below can still lose versions; docs/note-history.md describes that gap (job 1148).
        if (extension != NoteStore.SensitiveExtension)
        {
            RequirePlainOwner(notePath, null);
        }
        else if (KindOf(notePath) == PlainExtension && HasSameStemNote(notePath, NoteStore.SensitiveExtension))
        {
            return;
        }

        foreach (FileInfo file in info.EnumerateFiles())
        {
            if (Parse(file, extension) is not null)
            {
                file.Delete();
            }
        }

        NoteStore.RemoveIfEmpty(folder);
        NoteStore.RemoveIfEmpty(parent);
    }

    // Moves the history of the note at from to the note at to (their folders may differ). False, moving nothing, when
    // the target history already exists (a case-only rename skips that check); else true when it moved or there was
    // nothing to move. Throws IOException when the target's .history is a file or a link, or the move fails.
    internal static bool MoveHistory(string from, string to, bool caseOnly)
    {
        if (KindOf(from) == PlainExtension)
        {
            RequirePlainOwner(from, null);
            RequirePlainOwner(to, null);
        }
        string source = FolderFor(from);
        string target = FolderFor(to);
        if (OperatingSystem.IsWindows() && (source.StartsWith(@"\\?\", StringComparison.Ordinal) || target.StartsWith(@"\\?\", StringComparison.Ordinal)))
        {
            // Directory.Move compares the two volume roots, including their namespace prefix.
            source = ExtendedWindowsPath(source);
            target = ExtendedWindowsPath(target);
        }
        string sourceParent = Path.GetDirectoryName(source) ?? string.Empty;
        string targetParent = Path.GetDirectoryName(target) ?? string.Empty;
        if (!caseOnly && (Directory.Exists(target) || File.Exists(target) || new FileInfo(target).LinkTarget is not null))
        {
            return false;
        }

        DirectoryInfo sourceParentInfo = new DirectoryInfo(sourceParent);
        if (!sourceParentInfo.Exists || NoteStore.IsLink(sourceParentInfo) || !Directory.Exists(source))
        {
            return true;
        }

        string otherKind = KindOf(from) == PlainExtension ? NoteStore.SensitiveExtension : PlainExtension;
        if (ListFolder(source, otherKind).Count != 0)
        {
            return false;
        }
        EnsureFolder(targetParent);
        Directory.Move(source, target);
        if (!string.Equals(sourceParent, targetParent, StringComparison.Ordinal))
        {
            NoteStore.RemoveIfEmpty(sourceParent);
        }

        return true;
    }

    private static string KindOf(string notePath) =>
        string.Equals(Path.GetExtension(notePath), NoteStore.SensitiveExtension, StringComparison.OrdinalIgnoreCase)
            ? NoteStore.SensitiveExtension
            : PlainExtension;

    // True when a regular file next to the note at notePath, other than that note, has its stem and the extension
    // (both as in IsOtherOwner): a note of that kind owns the versions of that kind in the shared history folder.
    internal static bool HasSameStemNote(string notePath, string extension)
    {
        string level = Path.GetDirectoryName(notePath)!;
        string leaf = Path.GetFileName(notePath);
        CaseRule rule = new CaseRule(level);
        return new DirectoryInfo(level).EnumerateFiles().Where(NoteStore.IsPlainFile)
            .Any(file => IsOtherOwner(file.Name, leaf, extension, rule));
    }

    /// <summary>
    /// Job 876 test seam: until the returned scope is disposed, the calling flow (and the tasks it starts) asks
    /// <paramref name="probe"/> (the notes folder, then the name in it) instead of
    /// <see cref="NoteStore.NameIgnoresCase"/> whether a name differing from a stem only in case shares its history
    /// folder. Disposing restores the earlier probe.
    /// </summary>
    internal static IDisposable UseCaseProbe(Func<string, string, bool> probe)
    {
        Func<string, string, bool>? earlier = TestCaseProbe.Value;
        TestCaseProbe.Value = probe;
        return new CaseProbeScope(earlier);
    }

    // True when the entry name in level is another note with the extension (ignoring case) whose history folder is the
    // one of the note leaf: the exact stem, or (PR #7 review) one that differs only in case where the file system
    // ignores case, as both name the same .history/<stem> folder there. A name equal to leaf but for case is never
    // another owner: it is that note itself where case is ignored, and has its own folder where it is not. Job 876:
    // whether case is ignored is probed inside the notes folder, on that name, once per rule.
    private static bool IsOtherOwner(string name, string leaf, string extension, CaseRule rule)
    {
        string other = Path.GetFileNameWithoutExtension(name);
        string stem = Path.GetFileNameWithoutExtension(leaf);
        if (name == leaf || !Path.GetExtension(name).Equals(extension, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(other, stem, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (other == stem)
        {
            return true;
        }

        return !string.Equals(name, leaf, StringComparison.OrdinalIgnoreCase) && rule.IgnoresCase(name);
    }

    // The paths of the plain versions still in the history folder of the note at notePath, found like Versions but with
    // every file of a repeated id: each one holds readable text.
    // Throws NoteHistoryException when that folder can't be checked.
    internal static IReadOnlyList<string> PlainVersionFiles(string notePath)
    {
        try
        {
            return ListFiles(FolderFor(notePath), PlainExtension, null).Select(e => e.Path).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new NoteHistoryException();
        }
    }

    // Plain versions carry the exact stem but no record of the original extension spelling.
    // An absent source is legitimate during an edit. A different plain owner is never legitimate.
    internal static void RequirePlainOwner(string notePath, NoteFileEdit? edit)
    {
        string level = Path.GetDirectoryName(notePath)!;
        IEnumerable<string> names = edit is null
            ? new DirectoryInfo(level).EnumerateFiles().Where(NoteStore.IsPlainFile).Select(file => file.Name)
            : edit.List(level).Where(entry => !entry.Directory).Select(entry => entry.Name);
        string leaf = Path.GetFileName(notePath);
        CaseRule rule = new CaseRule(level);
        if (names.Any(name => IsOtherOwner(name, leaf, PlainExtension, rule)))
        {
            throw new NoteHistoryException();
        }
    }

    // Job 876: the case rule of one notes folder, probed lazily the first time a name needs it (with that name) and
    // reused for the rest of one HasSameStemNote or RequirePlainOwner call.
    private sealed class CaseRule
    {
        private readonly string level;
        private bool? ignoresCase;

        public CaseRule(string level)
        {
            this.level = level;
        }

        public bool IgnoresCase(string name)
        {
            if (ignoresCase is null)
            {
                Func<string, string, bool> probe = TestCaseProbe.Value ?? NoteStore.NameIgnoresCase;
                ignoresCase = probe(level, name);
            }

            return ignoresCase.Value;
        }
    }

    // Puts back the probe UseCaseProbe found, once.
    private sealed class CaseProbeScope : IDisposable
    {
        private readonly Func<string, string, bool>? earlier;
        private bool disposed;

        public CaseProbeScope(Func<string, string, bool>? earlier)
        {
            this.earlier = earlier;
        }

        public void Dispose()
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            TestCaseProbe.Value = earlier;
        }
    }

    // The plain versions of the note at notePath that Versions leaves out, because another file has the same id.
    internal static IReadOnlyList<NoteVersion> UnlistedPlainVersions(string notePath, NoteFileEdit edit)
    {
        List<Entry> files = ListFiles(FolderFor(notePath), PlainExtension, edit);
        return files.Except(OnePerId(files)).Select(e => e.Version).ToList();
    }

    // The file name of an existing version.
    internal static string FileName(NoteVersion version) =>
        FileName(version.Id, version.SealedTitle, version.Protected, version.Name);

    // The version a file name stands for (its length is unknown: 0), or null.
    internal static NoteVersion? VersionOf(string fileName) => ParseName(fileName, 0, null)?.Version;

    private static string FileName(string id, string? sealedTitle, bool isProtected, string? name)
    {
        string stem = isProtected ? id + ProtectedMark : id;
        return sealedTitle is null
            ? stem + (isProtected && name is not null ? EncodeName(name) : string.Empty) + PlainExtension
            : stem + "~" + sealedTitle + NoteStore.SensitiveExtension;
    }

    private static string EncodeName(string name)
    {
        StringBuilder encoded = new StringBuilder(name.Length);
        foreach (char c in name)
        {
            if (EncodedCharacters.Contains(c, StringComparison.Ordinal))
            {
                encoded.Append('%').Append(((int)c).ToString("X2", CultureInfo.InvariantCulture));
            }
            else
            {
                encoded.Append(c);
            }
        }

        return encoded.ToString();
    }

    // The name encoded in a file name; null unless it is a valid name that encodes back to exactly this text.
    private static string? DecodeName(string encoded)
    {
        StringBuilder decoded = new StringBuilder(encoded.Length);
        for (int i = 0; i < encoded.Length; i++)
        {
            if (encoded[i] != '%')
            {
                decoded.Append(encoded[i]);
                continue;
            }

            if (i + 2 >= encoded.Length
                || !byte.TryParse(encoded.AsSpan(i + 1, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out byte code))
            {
                return null;
            }

            decoded.Append((char)code);
            i += 2;
        }

        string name = decoded.ToString();
        return TryCleanName(name, out string? clean) && clean == name && EncodeName(name) == encoded ? name : null;
    }

    // A reversible retirement keeps this ID occupied for other editors using the same clock tick.
    internal static string ReservationPath(string folder, string id) => Path.Combine(folder, "." + id + ".reserved");

    // Creates .history and the note's folder in it when missing; refuses a place that is a file, a link or a reparse point.
    private static string PrepareFolder(string notePath)
    {
        string folder = FolderFor(notePath);
        EnsureFolder(Path.GetDirectoryName(folder) ?? string.Empty);
        EnsureFolder(folder);
        return folder;
    }

    private static void EnsureFolder(string folder)
    {
        DirectoryInfo info = new DirectoryInfo(folder);
        if (File.Exists(folder) || new FileInfo(folder).LinkTarget is not null || (info.Exists && NoteStore.IsLink(info)))
        {
            throw new NoteHistoryException();
        }

        if (info.Exists)
        {
            return;
        }

        PrivateFile.CreateFolder(folder);
    }

    // The versions in a note's history folder, one per id and kind (see ListFiles).
    private static List<Entry> ListFolder(string folder, string? extension, NoteFileEdit? edit = null) =>
        OnePerId(ListFiles(folder, extension, edit));

    // Two files of one kind can have the same id when a sync tool brings back an old name: the protected one counts,
    // then the first by name. The other is left alone, like any file that is no version.
    private static List<Entry> OnePerId(List<Entry> files) => files
        .GroupBy(e => (e.Extension, e.Version.Id))
        .Select(same => same.OrderByDescending(e => e.Version.Protected).ThenBy(e => e.Path, StringComparer.Ordinal).First())
        .ToList();

    // The files with a valid version name in a note's history folder (of one kind when extension is set). Missing:
    // empty. A .history or note folder that is a file, a link or a reparse point throws.
    private static List<Entry> ListFiles(string folder, string? extension, NoteFileEdit? edit)
    {
        if (edit is not null)
        {
            return edit.List(folder).Where(f => !f.Directory)
                .Select(f => ParseName(Path.Combine(folder, f.Name), f.Length, extension)).OfType<Entry>().ToList();
        }
        string parent = Path.GetDirectoryName(folder) ?? string.Empty;
        foreach (string place in new[] { parent, folder })
        {
            DirectoryInfo placeInfo = new DirectoryInfo(place);
            if (File.Exists(place) || new FileInfo(place).LinkTarget is not null || (placeInfo.Exists && NoteStore.IsLink(placeInfo)))
            {
                throw new NoteHistoryException();
            }

            if (!placeInfo.Exists)
            {
                return [];
            }
        }

        return new DirectoryInfo(folder).EnumerateFiles()
            .Select(f => Parse(f, extension))
            .OfType<Entry>()
            .ToList();
    }

    // A regular file with a valid version name (of one kind when extension is set), else null.
    private static Entry? Parse(FileInfo file, string? extension)
    {
        if (DeviceNames.IsDevicePath(file.Name) || NoteStore.IsLink(file)
            || (file.Attributes & (FileAttributes.Directory | FileAttributes.Device)) != 0)
        {
            return null;
        }

        return ParseName(file.FullName, file.Length, extension);
    }

    private static Entry? ParseName(string path, long length, string? extension)
    {
        string name = Path.GetFileName(path);
        if (name.EndsWith(PlainExtension, StringComparison.Ordinal) && !name.Contains('~', StringComparison.Ordinal))
        {
            if (extension is not null && extension != PlainExtension)
            {
                return null;
            }

            string stem = name[..^PlainExtension.Length];
            int mark = stem.IndexOf(ProtectedMark, StringComparison.Ordinal);
            string id = mark < 0 ? stem : stem[..mark];
            string encoded = mark < 0 ? string.Empty : stem[(mark + 1)..];
            string? versionName = encoded.Length == 0 ? null : DecodeName(encoded);
            return ParseId(id) is { } parsed && (encoded.Length == 0 || versionName is not null)
                ? new Entry(path, new NoteVersion(id, parsed.Utc, length, null, mark >= 0, versionName), parsed.Sequence, PlainExtension)
                : null;
        }

        int tilde = name.IndexOf('~', StringComparison.Ordinal);
        if (tilde > 0 && name.EndsWith(NoteStore.SensitiveExtension, StringComparison.Ordinal))
        {
            if (extension is not null && extension != NoteStore.SensitiveExtension)
            {
                return null;
            }

            bool isProtected = name[tilde - 1] == ProtectedMark;
            string id = isProtected ? name[..(tilde - 1)] : name[..tilde];
            string rest = name[(tilde + 1)..];
            string title = rest[..^NoteStore.SensitiveExtension.Length];
            return ParseId(id) is { } parsed && IsStoredTitle(title)
                ? new Entry(path, new NoteVersion(id, parsed.Utc, length, title, isProtected), parsed.Sequence, NoteStore.SensitiveExtension)
                : null;
        }

        return null;
    }

    // A sealed title is embedded between a validated id and an extension. Existing top-level
    // file stems can include a final space or dot; the exact spelling authenticates the version.
    private static bool IsStoredTitle(string title) => title.Length > 0 && !title.StartsWith('.')
        && title.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && Path.GetFileName(title) == title;

    // The time and the -n counter of a valid id, else null.
    private static (DateTime Utc, int Sequence)? ParseId(string id)
    {
        Match match = IdPattern().Match(id);
        if (!match.Success
            || !DateTime.TryParseExact(
                match.Groups[1].Value,
                IdFormat,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out DateTime utc))
        {
            return null;
        }

        int sequence = match.Groups[2].Success ? int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture) : 0;
        return (utc, sequence);
    }

    [GeneratedRegex(@"^([0-9]{8}T[0-9]{9}Z)(?:-([1-9][0-9]{0,5}))?$", RegexOptions.CultureInvariant)]
    private static partial Regex IdPattern();

    // The unprotected versions of one kind in a note's history folder, oldest first.
    private static List<Entry> Unprotected(string folder, string extension, NoteFileEdit? edit) =>
        ListFolder(folder, extension, edit).Where(e => !e.Version.Protected).OrderBy(e => e, ByAge).ToList();

    // After a version was kept: removes unprotected versions of its kind by age when the user agreed to that, else the
    // oldest until the limits hold. A protected version and the version kept are never removed.
    private void Prune(string folder, string kept, NoteFileEdit? edit, string extension)
    {
        List<Entry> oldestFirst = Unprotected(folder, extension, edit);
        List<Entry> going = agreed?.Invoke() == true
            ? PlanByAge(oldestFirst, kept, utcNow(), zone)
            : PlanOldest(oldestFirst, kept);
        foreach (Entry entry in going)
        {
            RemoveVersion(entry, edit);
        }
    }

    private static void RemoveVersion(Entry entry, NoteFileEdit? edit)
    {
        if (edit is null)
        {
            File.Delete(entry.Path);
            return;
        }

        edit.Reserve(ReservationPath(Path.GetDirectoryName(entry.Path)!, entry.Version.Id));
        edit.Discard(entry.Path);
    }

    // The oldest versions that must go until at most MaxVersionsPerNote are left and they take at most MaxBytesPerNote.
    private static List<Entry> PlanOldest(List<Entry> oldestFirst, string kept)
    {
        List<Entry> left = [.. oldestFirst];
        List<Entry> going = [];
        TakeUntilWithinLimits(left, going, oldestFirst.Where(e => !IsKept(e, kept)));
        return going;
    }

    // The one plan of thinning by age, for the preview, the first thinning and every prune after it. It looks only at
    // each version's time and length. The newest version and the one just kept (if any) always stay.
    private static List<Entry> PlanByAge(List<Entry> oldestFirst, string? kept, DateTime nowUtc, TimeZoneInfo zone)
    {
        if (oldestFirst.Count == 0)
        {
            return [];
        }

        DateOnly today = DayOf(nowUtc, zone);
        DateOnly firstRecent = today.AddDays(-AllVersionsDays);
        DateOnly firstDaily = today.AddMonths(-DailyMonths);
        List<Entry> recent = [];
        List<Entry> daily = [];
        List<Entry> weekly = [];
        foreach (Entry entry in oldestFirst)
        {
            DateOnly day = DayOf(entry.Version.SavedUtc, zone);
            (day >= firstRecent ? recent : day >= firstDaily ? daily : weekly).Add(entry);
        }

        Entry newest = oldestFirst[^1];
        bool MayGo(Entry entry) => entry != newest && !IsKept(entry, kept);

        List<Entry> going = [.. NotNewestOf(weekly, WeekOf).Concat(NotNewestOf(daily, Day)).Where(MayGo)];
        List<Entry> left = oldestFirst.Except(going).ToList();
        TakeUntilWithinLimits(left, going, NotNewestOf(recent, Day).Where(MayGo));
        TakeUntilWithinLimits(left, going, NotNewestOf(daily.Except(going).ToList(), WeekOf).Where(MayGo));
        TakeUntilWithinLimits(left, going, left.Where(MayGo).ToList());
        return going;

        int Day(Entry entry) => DayOf(entry.Version.SavedUtc, zone).DayNumber;

        // Day 0 (0001-01-01) was a Monday, so every seven days from there are a week from Monday.
        int WeekOf(Entry entry) => Day(entry) / 7;
    }

    // Moves the candidates, in their order, from left to going until the limits hold.
    private static void TakeUntilWithinLimits(List<Entry> left, List<Entry> going, IEnumerable<Entry> candidates)
    {
        long total = left.Sum(e => e.Version.Length);
        foreach (Entry entry in candidates)
        {
            if (left.Count <= MaxVersionsPerNote && total <= MaxBytesPerNote)
            {
                return;
            }

            left.Remove(entry);
            going.Add(entry);
            total -= entry.Version.Length;
        }
    }

    // The versions (given and returned oldest first) that a newer one of the same period follows.
    private static IEnumerable<Entry> NotNewestOf(List<Entry> oldestFirst, Func<Entry, int> period) =>
        oldestFirst.Where((entry, i) => i + 1 < oldestFirst.Count && period(oldestFirst[i + 1]) == period(entry));

    private static bool IsKept(Entry entry, string? kept) => string.Equals(entry.Version.Id, kept, StringComparison.Ordinal);

    private static DateOnly DayOf(DateTime utc, TimeZoneInfo zone) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), zone));

    private sealed record Entry(string Path, NoteVersion Version, int Sequence, string Extension);
}
