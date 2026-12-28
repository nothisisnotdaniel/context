using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace Context;

/// <summary>How <see cref="GraphRestore.Check"/> or <see cref="GraphRestore.RestoreBackup"/> ended.</summary>
internal enum GraphRestoreKind
{
    /// <summary>The check found files to restore, or the restore wrote every one of them.</summary>
    Done,

    /// <summary>The file can't be read as a ZIP.</summary>
    NotZip,

    /// <summary>The ZIP holds no file that can be restored.</summary>
    NothingToRestore,

    /// <summary>The graph registry refuses the name (<see cref="GraphRestoreResult.Refusal"/>).</summary>
    NameRefused,

    /// <summary>The graph registry refuses the folder or another graph (its fixed text is in <c>Refusal</c>).</summary>
    FolderRefused,

    /// <summary>The folder holds something, a hidden file included.</summary>
    FolderNotEmpty,

    /// <summary>The folder can't be listed.</summary>
    FolderUnreadable,

    /// <summary>The files are larger than <see cref="GraphRestoreOptions.MaxBytes"/> together.</summary>
    TooLarge,

    /// <summary>The disk lacks room for the files.</summary>
    NoRoom,

    /// <summary>The ZIP is not the one that was checked.</summary>
    Changed,

    /// <summary>A file or folder couldn't be written.</summary>
    WriteFailed,
}

/// <summary>Why an entry of the ZIP is not restored.</summary>
internal enum RestoreProblemKind
{
    /// <summary>The name leads outside the folder or is not allowed on this system.</summary>
    Name,

    /// <summary>The entry is a link or another special file.</summary>
    Special,

    /// <summary>A backup never holds this file (<see cref="GraphBackup.IsExcluded"/>).</summary>
    Excluded,

    /// <summary>An earlier entry leads to the same file, or needs a folder of this name.</summary>
    Duplicate,

    /// <summary>The entry is encrypted, can't be unpacked, or has another CRC-32 or size than declared.</summary>
    Damaged,
}

/// <summary>What happened to the folder paths in the restored <c>settings.json</c>.</summary>
internal enum RestoredPaths
{
    /// <summary>There were none.</summary>
    None,

    /// <summary>They were removed.</summary>
    Emptied,

    /// <summary>The file can't be read, so it was restored as it is.</summary>
    Unreadable,
}

/// <summary>An entry that is left out: why, and its raw name in the ZIP (outside text).</summary>
internal sealed record RestoreProblem
{
    public RestoreProblem(RestoreProblemKind kind, string name)
    {
        Kind = kind;
        Name = name;
    }

    public RestoreProblemKind Kind { get; }

    public string Name { get; }

    /// <summary>Only the type name, like the view records.</summary>
    public override string ToString() => nameof(RestoreProblem);
}

/// <summary>
/// One entry as the ZIP's directory lists it, with the problem found so far. Two readings of the same ZIP give equal
/// lists.
/// </summary>
internal sealed record RestoreEntry
{
    public RestoreEntry(int index, string name, long length, uint crc, RestoreProblemKind? problem)
    {
        Index = index;
        Name = name;
        Length = length;
        Crc = crc;
        Problem = problem;
    }

    /// <summary>The entry's place in the ZIP.</summary>
    public int Index { get; }

    /// <summary>The raw name; without a problem it is the file's path in the folder, with <c>/</c>.</summary>
    public string Name { get; }

    /// <summary>The declared unpacked size.</summary>
    public long Length { get; }

    /// <summary>The declared CRC-32.</summary>
    public uint Crc { get; }

    public RestoreProblemKind? Problem { get; }

    /// <summary>Only the type name, like the view records.</summary>
    public override string ToString() => nameof(RestoreEntry);
}

/// <summary>What <see cref="GraphRestore.Check"/> found. Names are raw outside text.</summary>
internal sealed record GraphRestoreCheck
{
    public GraphRestoreCheck(GraphRestoreKind kind, string zip, string folder)
    {
        Kind = kind;
        Zip = zip;
        Folder = folder;
    }

    /// <summary><see cref="GraphRestoreKind.Done"/> when there is something to restore.</summary>
    public GraphRestoreKind Kind { get; }

    public string Zip { get; }

    public string Folder { get; }

    /// <summary>The registry's text when <see cref="GraphRestoreKind.FolderRefused"/>, otherwise empty.</summary>
    public string Refusal { get; init; } = string.Empty;

    /// <summary>How many files can be restored.</summary>
    public int Files { get; init; }

    /// <summary>Their size, unpacked.</summary>
    public long Bytes { get; init; }

    /// <summary>The entries that are left out, in the ZIP's order.</summary>
    public IReadOnlyList<RestoreProblem> Problems { get; init; } = [];

    /// <summary>The ZIP's entries as listed, before any was unpacked.</summary>
    internal IReadOnlyList<RestoreEntry> Listed { get; init; } = [];

    /// <summary>The places of the entries that turned out damaged when they were unpacked.</summary>
    internal IReadOnlySet<int> Damaged { get; init; } = new HashSet<int>();

    /// <summary>Only the type name, like the view records.</summary>
    public override string ToString() => nameof(GraphRestoreCheck);
}

/// <summary>What <see cref="GraphRestore.RestoreBackup"/> did.</summary>
internal sealed record GraphRestoreResult
{
    public GraphRestoreResult(GraphRestoreKind kind)
    {
        Kind = kind;
    }

    public GraphRestoreKind Kind { get; }

    /// <summary>The registry's text when it refuses the name or the folder, otherwise empty.</summary>
    public string Refusal { get; init; } = string.Empty;

    /// <summary>How many files were restored.</summary>
    public int Files { get; init; }

    /// <summary>How many entries were left out.</summary>
    public int LeftOut { get; init; }

    /// <summary>True when a sealed file (<c>.ctxs</c>) was restored, a note's or a kept version's.</summary>
    public bool HasSealed { get; init; }

    public RestoredPaths Paths { get; init; }

    /// <summary>True when the restore failed and something it had created couldn't be deleted again.</summary>
    public bool Remains { get; init; }

    /// <summary>Only the type name, like the view records.</summary>
    public override string ToString() => nameof(GraphRestoreResult);
}

/// <summary>What a restore depends on besides its files; the defaults are the app's, tests set their own.</summary>
internal sealed class GraphRestoreOptions
{
    /// <summary>The most bytes that are unpacked in all.</summary>
    public long MaxBytes { get; init; } = GraphRestore.DefaultMaxBytes;

    /// <summary>The free bytes on the disk of the given folder, or null when unknown.</summary>
    public Func<string, long?> FreeSpace { get; init; } = GraphRestore.ReadFreeSpace;

    /// <summary>Whether the name rules of Windows apply.</summary>
    public bool WindowsNames { get; init; } = OperatingSystem.IsWindows();

    /// <summary>Whether the file system takes a composed and a decomposed name as one (macOS).</summary>
    public bool ComposesNames { get; init; } = OperatingSystem.IsMacOS();

    /// <summary>Whether the given folder ignores case.</summary>
    public Func<string, bool> IgnoresCase { get; init; } = NoteStore.FolderIgnoresCase;

    /// <summary>Test seam: runs before each entry is unpacked, in the check and in the restore, with its name.</summary>
    public Action<string>? BeforeEntry { get; init; }

    /// <summary>Test seam: runs before each write of file bytes, with the entry's name; an error it throws fails the write.</summary>
    public Action<string>? BeforeWrite { get; init; }
}

/// <summary>
/// The restore of a backup ZIP into a new, empty folder (job 1088, <c>docs/backup.md</c>). The ZIP is outside data:
/// every entry's name, kind, size and CRC-32 is checked, and one that fails is named and never written.
/// <see cref="Check"/> reads the whole ZIP and writes nothing; <see cref="RestoreBackup"/> repeats the checks and
/// writes all remaining files or none. The caller registers the graph afterwards.
/// </summary>
internal static class GraphRestore
{
    /// <summary>10 GB: the most a restore unpacks.</summary>
    public const long DefaultMaxBytes = 10L * 1024 * 1024 * 1024;

    // The file type in the upper half of an entry's attributes, as Unix stores it; 0 when none is given.
    private const int TypeMask = 0xF000;
    private const int RegularType = 0x8000;
    private const int FolderType = 0x4000;

    private const string WindowsForbidden = "\\<>:\"|?*";

    // Longer than any file system Context runs on takes; a ZIP can hold names of 65,535 bytes, which would cost much
    // memory when they are taken apart. A part's length is counted in UTF-16 units, as macOS and Windows count it.
    internal const int MaxNameLength = 4096;
    internal const int MaxPartLength = 255;

    /// <summary>
    /// Checks <paramref name="folder"/> and unpacks every entry of <paramref name="zip"/> without writing anything.
    /// Never throws for what the ZIP or the disk holds.
    /// </summary>
    public static GraphRestoreCheck Check(
        string zip, string folder, GraphRegistry registry, GraphRestoreOptions? options = null)
    {
        options ??= new GraphRestoreOptions();
        GraphRestoreCheck Ended(GraphRestoreKind kind) => new(kind, zip, folder);

        GraphChange usable = registry.CheckNewFolder(folder);
        if (usable.Kind != GraphChangeKind.Done)
        {
            return Ended(GraphRestoreKind.FolderRefused) with { Refusal = usable.Text };
        }

        if (EmptyProblem(folder) is { } problem)
        {
            return Ended(problem);
        }

        try
        {
            using FileStream file = OpenZip(zip);
            using ZipArchive archive = new ZipArchive(file, ZipArchiveMode.Read);
            List<RestoreEntry> listed = List(archive, folder, options);
            long? room = options.FreeSpace(folder);
            HashSet<int> damaged = [];
            long unpacked = 0;
            long bytes = 0;
            int files = 0;
            foreach (RestoreEntry entry in listed.Where(e => e.Problem is null))
            {
                options.BeforeEntry?.Invoke(entry.Name);
                if (!Unpack(archive.Entries[entry.Index], entry, null, ref unpacked, options.MaxBytes))
                {
                    damaged.Add(entry.Index);
                    continue;
                }

                files++;
                bytes += entry.Length;
                if (bytes > room)
                {
                    return Ended(GraphRestoreKind.NoRoom);
                }
            }

            return Ended(files == 0 ? GraphRestoreKind.NothingToRestore : GraphRestoreKind.Done) with
            {
                Files = files,
                Bytes = bytes,
                Problems = [.. listed
                    .Select(e => (Kind: damaged.Contains(e.Index) ? RestoreProblemKind.Damaged : e.Problem, e.Name))
                    .Where(p => p.Kind is not null)
                    .Select(p => new RestoreProblem(p.Kind!.Value, p.Name))],
                Listed = listed,
                Damaged = damaged,
            };
        }
        catch (StoppedException ex)
        {
            return Ended(ex.Kind);
        }
        catch (Exception ex) when (IsReadError(ex))
        {
            return Ended(GraphRestoreKind.NotZip);
        }
    }

    /// <summary>
    /// Restores what <paramref name="seen"/> found into its folder, which gets mode <c>0700</c> off Windows. The name,
    /// the folder, the room and the ZIP are checked again before anything is written, and every entry again while it is
    /// written; when something differs from <paramref name="seen"/> or a write fails, everything created is deleted.
    /// The old computer's folder paths are removed from the restored <c>settings.json</c>. Nothing is registered.
    /// </summary>
    public static GraphRestoreResult RestoreBackup(
        GraphRestoreCheck seen, string name, GraphRegistry registry, GraphRestoreOptions? options = null)
    {
        options ??= new GraphRestoreOptions();
        if (seen.Kind != GraphRestoreKind.Done)
        {
            return new GraphRestoreResult(seen.Kind) { Refusal = seen.Refusal };
        }

        GraphChange named = registry.CheckNewName(name);
        if (named.Kind != GraphChangeKind.Done)
        {
            return new GraphRestoreResult(GraphRestoreKind.NameRefused) { Refusal = named.Text };
        }

        GraphChange usable = registry.CheckNewFolder(seen.Folder);
        if (usable.Kind != GraphChangeKind.Done)
        {
            return new GraphRestoreResult(GraphRestoreKind.FolderRefused) { Refusal = usable.Text };
        }

        if (EmptyProblem(seen.Folder) is { } problem)
        {
            return new GraphRestoreResult(problem);
        }

        Created created = new Created(NamesIn(seen.Folder, options), options.ComposesNames);
        GraphRestoreKind failure;
        try
        {
            return Write(seen, options, created);
        }
        catch (StoppedException ex)
        {
            failure = ex.Kind;
        }
        catch (Exception ex) when (IsReadError(ex))
        {
            // Outside an entry's own data only the ZIP's directory is read, and it could be read before.
            failure = GraphRestoreKind.Changed;
        }
        catch (Exception)
        {
            created.Delete();
            throw;
        }

        return new GraphRestoreResult(failure) { Remains = !created.Delete() };
    }

    /// <summary>The free bytes on the disk of <paramref name="folder"/>; null when they can't be read.</summary>
    internal static long? ReadFreeSpace(string folder)
    {
        try
        {
            // Off Windows any folder stands for its disk; on Windows the drive's name is needed.
            string full = Path.GetFullPath(folder);
            return new DriveInfo(OperatingSystem.IsWindows() ? Path.GetPathRoot(full)! : full).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private static GraphRestoreResult Write(GraphRestoreCheck seen, GraphRestoreOptions options, Created created)
    {
        using FileStream file = OpenZip(seen.Zip);
        using ZipArchive archive = new ZipArchive(file, ZipArchiveMode.Read);
        if (!List(archive, seen.Folder, options).SequenceEqual(seen.Listed))
        {
            throw new StoppedException(GraphRestoreKind.Changed);
        }

        if (seen.Bytes > options.MaxBytes)
        {
            throw new StoppedException(GraphRestoreKind.TooLarge);
        }

        if (seen.Bytes > options.FreeSpace(seen.Folder))
        {
            throw new StoppedException(GraphRestoreKind.NoRoom);
        }

        Writing(() => PrivateFile.CloseFolder(seen.Folder));
        if (EmptyProblem(seen.Folder) is { } problem)
        {
            // Someone else could write to the folder until now and may have put a link there; from here on only the
            // user can.
            throw new StoppedException(problem);
        }

        long unpacked = 0;
        bool hasSealed = false;
        foreach (RestoreEntry entry in seen.Listed.Where(e => e.Problem is null))
        {
            options.BeforeEntry?.Invoke(entry.Name);
            ZipArchiveEntry packed = archive.Entries[entry.Index];
            if (seen.Damaged.Contains(entry.Index))
            {
                // Still damaged: unpacked without writing, so none of its bytes reach the disk.
                if (Unpack(packed, entry, null, ref unpacked, options.MaxBytes))
                {
                    throw new StoppedException(GraphRestoreKind.Changed);
                }

                continue;
            }

            if (entry.Length > options.FreeSpace(seen.Folder))
            {
                throw new StoppedException(GraphRestoreKind.NoRoom);
            }

            WriteFile(seen.Folder, packed, entry, created, ref unpacked, options);
            hasSealed |= entry.Name.EndsWith(NoteStore.SensitiveExtension, StringComparison.OrdinalIgnoreCase);
        }

        return new GraphRestoreResult(GraphRestoreKind.Done)
        {
            Files = seen.Files,
            LeftOut = seen.Problems.Count,
            HasSealed = hasSealed,
            Paths = EmptyPaths(seen.Folder),
        };
    }

    private static void WriteFile(
        string folder, ZipArchiveEntry packed, RestoreEntry entry, Created created, ref long unpacked, GraphRestoreOptions options)
    {
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        string path = Path.GetFullPath(Path.Combine(root, entry.Name.Replace('/', Path.DirectorySeparatorChar)));
        if (!path.StartsWith(
            Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            // The names are checked already; this holds whatever a check misses.
            throw new StoppedException(GraphRestoreKind.WriteFailed);
        }

        Writing(() => created.AddFolders(root, Path.GetDirectoryName(path)!));
        FileStream? opened = null;
        Writing(() => opened = PrivateFile.OpenNew(path));
        FileStream target = opened!;
        created.Files.Add(path);
        bool closed = false;
        try
        {
            void Append(byte[] buffer, int count) => Writing(() =>
            {
                options.BeforeWrite?.Invoke(entry.Name);
                target.Write(buffer, 0, count);
            });

            if (!Unpack(packed, entry, Append, ref unpacked, options.MaxBytes))
            {
                throw new StoppedException(GraphRestoreKind.Changed);
            }

            DateTime modified = packed.LastWriteTime.UtcDateTime;
            Writing(() =>
            {
                target.Flush();
                File.SetLastWriteTimeUtc(target.SafeFileHandle, modified);
                target.Dispose();
            });
            closed = true;
        }
        finally
        {
            if (!closed)
            {
                CloseFailed(target);
            }
        }
    }

    // Closes a file that is deleted next: writing out its last bytes can fail again, which must not hide the first error.
    private static void CloseFailed(FileStream target)
    {
        try
        {
            target.Dispose();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The first error is the one to report.
        }
    }

    // The old computer's folders mean nothing here, and a watched or written one could be someone else's.
    private static RestoredPaths EmptyPaths(string folder)
    {
        SettingsStore settings = new SettingsStore(folder);
        try
        {
            return settings.RemoveFolderPaths() ? RestoredPaths.Emptied : RestoredPaths.None;
        }
        catch (SettingsStoreException)
        {
            return RestoredPaths.Unreadable;
        }
        catch (SettingsTooLargeException)
        {
            // Context can read this file, so the old paths must not stay in it.
            throw new StoppedException(GraphRestoreKind.WriteFailed);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new StoppedException(IsDiskFull(ex) ? GraphRestoreKind.NoRoom : GraphRestoreKind.WriteFailed);
        }
    }

    // Runs one step that writes, so a write error is never taken for an error in the ZIP.
    private static void Writing(Action write)
    {
        try
        {
            write();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException or System.Security.SecurityException)
        {
            throw new StoppedException(IsDiskFull(ex) ? GraphRestoreKind.NoRoom : GraphRestoreKind.WriteFailed);
        }
    }

    // ERROR_DISK_FULL and ERROR_HANDLE_DISK_FULL, or ENOSPC (28 on macOS and Linux), which .NET gives as it is.
    private static bool IsDiskFull(Exception ex) => OperatingSystem.IsWindows()
        ? (ex.HResult & 0xFFFF) is 112 or 39
        : ex.HResult == 28;

    // Null when the folder is empty; hidden files count.
    private static GraphRestoreKind? EmptyProblem(string folder)
    {
        try
        {
            return Directory.EnumerateFileSystemEntries(folder).Any() ? GraphRestoreKind.FolderNotEmpty : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return GraphRestoreKind.FolderUnreadable;
        }
    }

    // A link to the ZIP is followed, since the user picked it; anything but a regular file is refused without blocking.
    private static FileStream OpenZip(string zip) => RegularFile.Open(
        File.ResolveLinkTarget(zip, returnFinalTarget: true)?.FullName ?? zip,
        FileMode.Open, FileAccess.Read, FileShare.Read, null);

    private static bool IsReadError(Exception ex) => ex is InvalidDataException or IOException or UnauthorizedAccessException
        or ArgumentException or NotSupportedException or OverflowException;

    // How names in the folder are compared.
    private static StringComparer NamesIn(string folder, GraphRestoreOptions options) =>
        options.IgnoresCase(folder) ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    // The entries in the ZIP's order with what their directory data alone shows. An allowed folder entry is left out:
    // folders come with their files.
    private static List<RestoreEntry> List(ZipArchive archive, string folder, GraphRestoreOptions options)
    {
        Places places = new Places(NamesIn(folder, options));
        List<RestoreEntry> listed = [];
        for (int i = 0; i < archive.Entries.Count; i++)
        {
            ZipArchiveEntry entry = archive.Entries[i];
            string raw = entry.FullName;
            bool isFolder = raw.EndsWith('/');
            string path = isFolder ? raw[..^1] : raw;
            RestoreProblemKind? problem = NameProblem(path, isFolder, entry.ExternalAttributes, options.WindowsNames);
            if (problem is null && isFolder)
            {
                if (entry.Length == 0)
                {
                    continue;
                }

                problem = RestoreProblemKind.Damaged;
            }

            if (problem is null && !places.Claim(options.ComposesNames ? Composed(path) : path))
            {
                problem = RestoreProblemKind.Duplicate;
            }

            if (problem is null && (entry.IsEncrypted || entry.Length < 0))
            {
                problem = RestoreProblemKind.Damaged;
            }

            listed.Add(new RestoreEntry(i, raw, entry.Length, entry.Crc32, problem));
        }

        return listed;
    }

    private static RestoreProblemKind? NameProblem(string path, bool isFolder, int attributes, bool windows)
    {
        if (!IsAllowedName(path, windows))
        {
            return RestoreProblemKind.Name;
        }

        int type = (attributes >> 16) & TypeMask;
        if (type != 0 && type != RegularType && !(isFolder && type == FolderType))
        {
            return RestoreProblemKind.Special;
        }

        return IsExcluded(path, isFolder) ? RestoreProblemKind.Excluded : null;
    }

    /// <summary>
    /// True when <paramref name="path"/> (without a folder entry's last <c>/</c>) names a place inside the folder:
    /// relative, no drive, no empty, <c>.</c> or <c>..</c> part (<c>/</c> and <c>\</c> both separate parts here) and no
    /// control character, and no longer than a file system takes; with <paramref name="windows"/> also nothing Windows
    /// forbids in a name.
    /// </summary>
    internal static bool IsAllowedName(string path, bool windows)
    {
        if (path.Length > MaxNameLength
            || path.Any(char.IsControl)
            || (path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && (path[2] is '/' or '\\'))
            || path.Split(['/', '\\']).Any(p => p is "" or "." or ".." || p.Length > MaxPartLength))
        {
            return false;
        }

        return !windows
            || (path.IndexOfAny(WindowsForbidden.ToCharArray()) < 0
                && path.Split('/').All(p => !p.EndsWith('.') && !p.EndsWith(' ') && !DeviceNames.IsDevicePath(p)));
    }

    // What a backup leaves out, the folders above the entry included. The name is compared as a file system may read
    // it: composed, without invisible format characters, and with the long s, which can stand for an s.
    private static bool IsExcluded(string path, bool isFolder)
    {
        string plain = string.Concat(Composed(path)
            .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.Format)
            .Select(c => c == '\u017F' ? 's' : c));
        for (int slash = plain.IndexOf('/'); slash >= 0; slash = plain.IndexOf('/', slash + 1))
        {
            if (GraphBackup.IsExcluded(plain[..slash], isFolder: true))
            {
                return true;
            }
        }

        return GraphBackup.IsExcluded(plain, isFolder);
    }

    private static string Composed(string path)
    {
        try
        {
            return path.Normalize(NormalizationForm.FormC);
        }
        catch (ArgumentException)
        {
            // Not valid Unicode text: compared as it is.
            return path;
        }
    }

    // Unpacks one entry, at most one byte past its declared size, into append (null: only checked). False when it is
    // damaged. unpacked counts every byte read, damaged entries too, and stops the whole run over maxBytes.
    private static bool Unpack(ZipArchiveEntry packed, RestoreEntry entry, Action<byte[], int>? append, ref long unpacked, long maxBytes)
    {
        Crc32 crc = default;
        long total = 0;
        byte[] buffer = new byte[81920];
        try
        {
            using Stream source = packed.Open();
            while (true)
            {
                long left = entry.Length - total;
                int wanted = left >= buffer.Length ? buffer.Length : (int)left + 1;
                int read = source.Read(buffer, 0, wanted);
                if (read == 0)
                {
                    break;
                }

                total += read;
                unpacked += read;
                if (total > entry.Length)
                {
                    return false;
                }

                if (unpacked > maxBytes)
                {
                    throw new StoppedException(GraphRestoreKind.TooLarge);
                }

                crc.Append(buffer.AsSpan(0, read));
                append?.Invoke(buffer, read);
            }
        }
        catch (Exception ex) when (IsReadError(ex))
        {
            return false;
        }

        return total == entry.Length && crc.Value == entry.Crc;
    }

    // The files taken so far and the folders above them. Each folder is kept once, as its own name and the number of the
    // folder above, so a deep name costs memory for its length only, not for every path above it.
    private sealed class Places
    {
        private const int Root = 0;
        private const int File = -1;

        // The number of each folder; File for a file.
        private readonly Dictionary<(int Above, string Name), int> places;

        public Places(StringComparer names)
        {
            places = new Dictionary<(int Above, string Name), int>(new PlaceComparer(names));
        }

        // False when the file is there already, is an earlier file's folder, or lies in an earlier file. Nothing is
        // added then: below a missing folder everything is missing.
        public bool Claim(string path)
        {
            string[] parts = path.Split('/');
            int above = Root;
            for (int i = 0; i < parts.Length; i++)
            {
                bool last = i == parts.Length - 1;
                if (!places.TryGetValue((above, parts[i]), out int place))
                {
                    place = last ? File : places.Count + 1;
                    places.Add((above, parts[i]), place);
                }
                else if (last || place == File)
                {
                    return false;
                }

                above = place;
            }

            return true;
        }

        private sealed class PlaceComparer : IEqualityComparer<(int Above, string Name)>
        {
            private readonly StringComparer names;

            public PlaceComparer(StringComparer names)
            {
                this.names = names;
            }

            public bool Equals((int Above, string Name) x, (int Above, string Name) y) =>
                x.Above == y.Above && names.Equals(x.Name, y.Name);

            public int GetHashCode((int Above, string Name) place) =>
                HashCode.Combine(place.Above, names.GetHashCode(place.Name));
        }
    }

    // What a restore created, so that a failed one deletes exactly that.
    private sealed class Created
    {
        private readonly List<string> folders = [];
        private readonly HashSet<string> known;
        private readonly bool composes;

        public Created(StringComparer names, bool composes)
        {
            known = new HashSet<string>(names);
            this.composes = composes;
        }

        public List<string> Files { get; } = [];

        // Creates folder and the missing ones above it, up to root. One that is there but isn't from this restore, such
        // as a link, could lead out of the root: an error.
        public void AddFolders(string root, string folder)
        {
            Stack<string> missing = new Stack<string>();
            for (string at = folder; at.Length > root.Length && !known.Contains(Key(at)); at = Path.GetDirectoryName(at)!)
            {
                if (Path.Exists(at))
                {
                    throw new IOException("Not a folder of this restore.");
                }

                missing.Push(at);
            }

            while (missing.TryPop(out string? next))
            {
                PrivateFile.CreateFolder(next);
                folders.Add(next);
                known.Add(Key(next));
            }
        }

        private string Key(string folder) => composes ? Composed(folder) : folder;

        // Deletes all of it; false when something stays.
        public bool Delete()
        {
            bool all = true;
            foreach (string file in Files)
            {
                all &= Try(() => File.Delete(file));
            }

            foreach (string folder in Enumerable.Reverse(folders))
            {
                all &= Try(() => Directory.Delete(folder));
            }

            return all;
        }

        private static bool Try(Action delete)
        {
            try
            {
                delete();
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    // Ends a check or a restore; no error of the ZIP or the disk, so the read errors above never swallow it.
    private sealed class StoppedException : Exception
    {
        public StoppedException(GraphRestoreKind kind)
            : base(kind.ToString())
        {
            Kind = kind;
        }

        public GraphRestoreKind Kind { get; }
    }
}
