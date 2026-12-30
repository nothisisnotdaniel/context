using System.Globalization;
using System.IO.Compression;

namespace Context;

/// <summary>How <see cref="GraphBackup.WriteBackup"/> ended. Only <see cref="Done"/> leaves a ZIP behind.</summary>
internal enum GraphBackupKind
{
    /// <summary>The complete ZIP is in the backup folder under <see cref="GraphBackupResult.FileName"/>.</summary>
    Done,

    /// <summary>The backup folder is the data folder or inside it, directly or through a link.</summary>
    FolderInside,

    /// <summary>The backup folder is not there.</summary>
    FolderGone,

    /// <summary>A file or folder of the graph can't be read (<see cref="GraphBackupResult.Unreadable"/>).</summary>
    Unreadable,

    /// <summary>The graph's files changed during each of the <see cref="GraphBackup.MaxAttempts"/> attempts.</summary>
    KeptChanging,

    /// <summary>The ZIP can't be written to the backup folder.</summary>
    WriteFailed,
}

/// <summary>What <see cref="GraphBackup.WriteBackup"/> did. Names are raw outside text.</summary>
internal sealed record GraphBackupResult
{
    public GraphBackupResult(GraphBackupKind kind)
    {
        Kind = kind;
    }

    public GraphBackupKind Kind { get; }

    /// <summary>The ZIP's file name when <see cref="GraphBackupKind.Done"/>, otherwise empty.</summary>
    public string FileName { get; init; } = string.Empty;

    /// <summary>How many files the ZIP holds.</summary>
    public int Files { get; init; }

    /// <summary>How many links were left out.</summary>
    public int Links { get; init; }

    /// <summary>How many <c>.recovery-*</c> files were left out.</summary>
    public int RecoveryFiles { get; init; }

    /// <summary>True when the ZIP holds a sealed file (<c>.ctxs</c>), a note's or a kept version's.</summary>
    public bool HasSealed { get; init; }

    /// <summary>
    /// The path in the data folder, with <c>/</c>, that can't be read when <see cref="GraphBackupKind.Unreadable"/>;
    /// empty for the data folder itself.
    /// </summary>
    public string Unreadable { get; init; } = string.Empty;

    /// <summary>Only the type name, like the view records.</summary>
    public override string ToString() => nameof(GraphBackupResult);
}

/// <summary>
/// The backup of one graph (job 1079, <c>docs/backup.md</c>): every regular file of the data folder in one ZIP, except
/// what <see cref="IsExcluded"/> names. The files are copied as they are, sealed notes included; nothing in the data
/// folder is written and no link is followed: links are left out at the listing, and each opened file's real path is
/// read from its handle, so a folder swapped for a link in between can't lead outside. The ZIP is written under a
/// temporary name and gets its final name only when it is complete and the files are the same as before it was written.
/// </summary>
internal static class GraphBackup
{
    /// <summary>How often a backup is started when files change while it runs.</summary>
    public const int MaxAttempts = 3;

    // The names left out at the top of the data folder: the calendar link (a secret), the index and the graph registry,
    // which are made again, the decision numbers (an old counter would look valid after a restore; without it the restored
    // folder takes a new prefix), and the locks.
    private static readonly string[] RootFiles =
    [
        CalendarLink.FileName, CalendarFeed.CacheFileName, TagIndex.FileName, DecisionNumberFile.FileName, GraphRegistry.FileName,
        TodoStore.LockFileName, AiCosts.LockFileName,
    ];

    // The folders left out at the top of the data folder: locks and requests, logs, and screenshots in flight.
    private static readonly string[] RootFolders = [".desktop", ".logs", ".tmp"];

    private static readonly string[] TempEndings = [".tmp", ".tmp.md", ".reserved"];

    // The old plain note copies of the todo conversion (the marker files next to it go in).
    private const string OldCopies = TodoMarkerConversion.FolderName + "/" + TodoNotationMigration.BackupName;

    private const string RecoveryPrefix = ".recovery-";

    /// <summary>
    /// <see cref="GraphBackupKind.Done"/> when <paramref name="folder"/> can take a backup of <paramref name="notes"/>,
    /// otherwise <see cref="GraphBackupKind.FolderGone"/> or <see cref="GraphBackupKind.FolderInside"/> (links are
    /// resolved first). Writes nothing.
    /// </summary>
    public static GraphBackupKind CheckFolder(NoteStore notes, string folder)
    {
        try
        {
            if (!Directory.Exists(folder))
            {
                return GraphBackupKind.FolderGone;
            }

            return notes.Contains(folder) ? GraphBackupKind.FolderInside : GraphBackupKind.Done;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return GraphBackupKind.FolderGone;
        }
    }

    /// <summary>
    /// Writes the graph of <paramref name="notes"/> as <c>Context-&lt;graph&gt;-&lt;yyyy-MM-dd&gt;-&lt;HHmm&gt;.zip</c>
    /// into <paramref name="folder"/> (a taken name gets <c>-2</c>, <c>-3</c> and so on; nothing is overwritten).
    /// Starts over when a file that goes in was added, removed or changed meanwhile, at most
    /// <see cref="MaxAttempts"/> times in all. Unless it is <see cref="GraphBackupKind.Done"/>, no file is left.
    /// </summary>
    /// <param name="notes">The open graph's notes; its root is backed up.</param>
    /// <param name="folder">The chosen folder, checked with <see cref="CheckFolder"/>.</param>
    /// <param name="graph">The graph's name.</param>
    /// <param name="localNow">The local time in the name.</param>
    /// <param name="realPaths">Reads the data folder's and each opened file's real path.</param>
    /// <param name="beforeOpen">Test seam: runs before each file is opened, with its path in the ZIP.</param>
    /// <param name="beforeMove">Test seam: runs when the ZIP is complete, before it gets its final name.</param>
    public static GraphBackupResult WriteBackup(
        NoteStore notes,
        string folder,
        string graph,
        DateTime localNow,
        RealPathReader realPaths,
        Action<string>? beforeOpen = null,
        Action? beforeMove = null)
    {
        GraphBackupKind usable = CheckFolder(notes, folder);
        if (usable != GraphBackupKind.Done)
        {
            return new GraphBackupResult(usable);
        }

        string stem = "Context-" + graph + "-" + localNow.ToString("yyyy-MM-dd-HHmm", CultureInfo.InvariantCulture);
        for (int attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            try
            {
                return Attempt(notes.Root, folder, stem, realPaths, beforeOpen, beforeMove);
            }
            catch (FilesChangedException)
            {
                // The temporary file is gone; the next attempt lists the files again.
            }
            catch (UnreadableException ex)
            {
                return new GraphBackupResult(GraphBackupKind.Unreadable) { Unreadable = ex.Path };
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new GraphBackupResult(GraphBackupKind.WriteFailed);
            }
        }

        return new GraphBackupResult(GraphBackupKind.KeptChanging);
    }

    /// <summary>
    /// True when the entry at <paramref name="path"/> (relative to the data folder, with <c>/</c>) stays out of a
    /// backup. Names ignore case. A new file that holds a secret or a lock must be added here and in
    /// <c>docs/backup.md</c>: everything not named goes in.
    /// </summary>
    internal static bool IsExcluded(string path, bool isFolder)
    {
        string name = path[(path.LastIndexOf('/') + 1)..];
        if (IsRecovery(name)
            || (name.StartsWith('.') && TempEndings.Any(e => name.EndsWith(e, StringComparison.OrdinalIgnoreCase))))
        {
            return true;
        }

        if (isFolder)
        {
            return RootFolders.Contains(path, StringComparer.OrdinalIgnoreCase)
                || string.Equals(path, OldCopies, StringComparison.OrdinalIgnoreCase);
        }

        return RootFiles.Contains(path, StringComparer.OrdinalIgnoreCase)
            || (name.Length == path.Length && name.StartsWith(TagIndex.FileName + "-", StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsRecovery(string name) => name.StartsWith(RecoveryPrefix, StringComparison.OrdinalIgnoreCase);

    private static GraphBackupResult Attempt(
        string root,
        string folder,
        string stem,
        RealPathReader realPaths,
        Action<string>? beforeOpen,
        Action? beforeMove)
    {
        string realRoot;
        try
        {
            realRoot = realPaths.Folder(root);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new UnreadableException(string.Empty);
        }

        Listing before = List(realRoot);
        string temp = Path.Combine(folder, $".context-backup-{Guid.NewGuid():N}.tmp");
        bool created = false;
        try
        {
            int files = 0;
            bool hasSealed = false;
            using (FileStream target = PrivateFile.OpenNew(temp))
            {
                created = true;
                using (ZipArchive zip = new ZipArchive(target, ZipArchiveMode.Create, leaveOpen: true))
                {
                    foreach (ListedFile file in before.Files)
                    {
                        beforeOpen?.Invoke(file.Path);
                        if (CopyInto(zip, realRoot, file, realPaths))
                        {
                            files++;
                            hasSealed |= file.Path.EndsWith(NoteStore.SensitiveExtension, StringComparison.OrdinalIgnoreCase);
                        }
                    }
                }

                target.Flush(flushToDisk: true);
            }

            if (!before.SameAs(List(realRoot)))
            {
                throw new FilesChangedException();
            }

            beforeMove?.Invoke();
            string name = MoveToFreeName(temp, folder, stem);
            created = false;
            return new GraphBackupResult(GraphBackupKind.Done)
            {
                FileName = name,
                Files = files,
                Links = before.Links,
                RecoveryFiles = before.RecoveryFiles,
                HasSealed = hasSealed,
            };
        }
        finally
        {
            if (created)
            {
                TryDelete(temp);
            }
        }
    }

    // Copies one listed file; false when it is no regular file (a FIFO, a socket, a device), which has nothing to back
    // up. A file that is gone, became a link or lies elsewhere than listed means the graph changed.
    private static bool CopyInto(ZipArchive zip, string realRoot, ListedFile file, RealPathReader realPaths)
    {
        string path = Path.Combine(realRoot, file.Path.Replace('/', Path.DirectorySeparatorChar));
        FileStream source;
        try
        {
            source = RegularFile.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, null);
        }
        catch (NotRegularFileException)
        {
            if (Directory.Exists(path) || NoteStore.IsLink(new FileInfo(path)))
            {
                throw new FilesChangedException();
            }

            return false;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new FilesChangedException();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new UnreadableException(file.Path);
        }

        using (source)
        {
            string actual;
            try
            {
                actual = realPaths.File(source.SafeFileHandle);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new UnreadableException(file.Path);
            }

            if (!IsListedPath(actual, realRoot, file.Path.Replace('/', Path.DirectorySeparatorChar)))
            {
                throw new FilesChangedException();
            }

            ZipArchiveEntry entry = zip.CreateEntry(file.Path, CompressionLevel.Optimal);
            entry.LastWriteTime = ZipTime(file.ModifiedUtc);
            if (!OperatingSystem.IsWindows())
            {
                // A regular file, 0600: what a restore with an unzip tool gives the file.
                entry.ExternalAttributes = unchecked((int)0x81800000);
            }

            using Stream packed = entry.Open();
            byte[] buffer = new byte[81920];
            for (int read = ReadSome(source, buffer, file.Path); read > 0; read = ReadSome(source, buffer, file.Path))
            {
                packed.Write(buffer, 0, read);
            }
        }

        return true;
    }

    // Kept apart from the writes, so a read error names the file and a write error the backup folder.
    private static int ReadSome(FileStream source, byte[] buffer, string path)
    {
        try
        {
            return source.Read(buffer, 0, buffer.Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new UnreadableException(path);
        }
    }

    // macOS finds a name in either Unicode spelling, so there both are compared as NFC.
    private static bool IsListedPath(string actual, string realRoot, string relative)
    {
        if (RealPathReader.Same(actual, realRoot, relative))
        {
            return true;
        }

        try
        {
            return OperatingSystem.IsMacOS()
                && RealPathReader.Same(actual.Normalize(), realRoot.Normalize(), relative.Normalize());
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    // A ZIP entry holds the years 1980 to 2107 only.
    private static DateTimeOffset ZipTime(DateTime utc)
    {
        DateTime local = utc.ToLocalTime();
        return local.Year is >= 1980 and <= 2107 ? local : new DateTimeOffset(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
    }

    // Moves without overwriting; a name taken before or during the move gets the next number.
    private static string MoveToFreeName(string temp, string folder, string stem)
    {
        for (int number = 1; ; number++)
        {
            string name = number == 1
                ? stem + ".zip"
                : stem + "-" + number.ToString(CultureInfo.InvariantCulture) + ".zip";
            string path = Path.Combine(folder, name);
            if (IsTaken(path))
            {
                continue;
            }

            try
            {
                File.Move(temp, path, overwrite: false);
                return name;
            }
            catch (IOException) when (File.Exists(temp) && IsTaken(path))
            {
                // Taken since the check: the next number.
            }
        }
    }

    // A link counts too, also one that leads nowhere.
    private static bool IsTaken(string path) => Path.Exists(path) || new FileInfo(path).LinkTarget is not null;

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The backup folder is gone or refuses it; the result already says that no backup was made.
        }
    }

    // Lists what goes in, sorted by path, and counts the links and recovery files left out. Enters no link.
    private static Listing List(string realRoot)
    {
        EnumerationOptions everything = new EnumerationOptions
        {
            AttributesToSkip = FileAttributes.None,
            IgnoreInaccessible = false,
        };
        List<ListedFile> files = [];
        int links = 0;
        int recoveryFiles = 0;
        Stack<string> folders = new Stack<string>();
        folders.Push(string.Empty);
        while (folders.Count > 0)
        {
            string folder = folders.Pop();
            string path = folder;
            try
            {
                DirectoryInfo listed = new DirectoryInfo(
                    Path.Combine(realRoot, folder.Replace('/', Path.DirectorySeparatorChar)));
                foreach (FileSystemInfo entry in listed.EnumerateFileSystemInfos("*", everything))
                {
                    path = folder.Length == 0 ? entry.Name : folder + "/" + entry.Name;
                    bool isLink = NoteStore.IsLink(entry);
                    bool isFolder = entry is DirectoryInfo && !isLink;
                    if (IsExcluded(path, isFolder))
                    {
                        recoveryFiles += IsRecovery(entry.Name) ? 1 : 0;
                    }
                    else if (isLink)
                    {
                        links++;
                    }
                    else if (isFolder)
                    {
                        folders.Push(path);
                    }
                    else if (entry is FileInfo file)
                    {
                        files.Add(new ListedFile(path, file.Length, file.LastWriteTimeUtc));
                    }
                }
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                throw new FilesChangedException();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new UnreadableException(path);
            }
        }

        files.Sort((a, b) => string.CompareOrdinal(a.Path, b.Path));
        return new Listing(files, links, recoveryFiles);
    }

    private readonly record struct ListedFile
    {
        public ListedFile(string path, long length, DateTime modifiedUtc)
        {
            Path = path;
            Length = length;
            ModifiedUtc = modifiedUtc;
        }

        public string Path { get; }

        public long Length { get; }

        public DateTime ModifiedUtc { get; }
    }

    private sealed class Listing
    {
        public Listing(IReadOnlyList<ListedFile> files, int links, int recoveryFiles)
        {
            Files = files;
            Links = links;
            RecoveryFiles = recoveryFiles;
        }

        public IReadOnlyList<ListedFile> Files { get; }

        public int Links { get; }

        public int RecoveryFiles { get; }

        // Only what goes in counts: left-out files, such as the index, may change meanwhile.
        public bool SameAs(Listing other) => Files.SequenceEqual(other.Files);
    }

    // A file that goes in was added, removed, changed or swapped while the backup ran.
    private sealed class FilesChangedException : Exception
    {
    }

    private sealed class UnreadableException : Exception
    {
        public UnreadableException(string path)
        {
            Path = path;
        }

        public string Path { get; }
    }
}
