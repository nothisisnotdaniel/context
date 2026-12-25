namespace Context;

/// <summary>
/// The copies the Logseq-notation migration (job 602) left of notes at
/// <c>&lt;root&gt;/.migrations/todo-logseq-backup/&lt;note path relative to root&gt;</c>
/// (<see cref="TodoNotationMigration.BackupPath"/>): removed when their note is deleted or sealed, and moved with it on a
/// rename or move (#602). Nothing is ever removed or moved through a link: each copy goes through the same link walk as
/// the backup (<see cref="TodoMarkerConversion.HasLink"/>), is opened without following a link
/// (<see cref="RegularFile.Open"/>) and its handle's real path, read by the <see cref="RealPathReader"/> (the desktop's
/// native one), must be the expected one below the data folder's real path; only then is it removed, by handle
/// (<see cref="RealPathReader.RemoveCreated"/>). Emptied folders up to (not including) the backup folder go too, only a
/// real folder with no link on the way. A missing backup folder or copy counts as done and opens nothing; nothing under
/// <c>.migrations</c> is created then. Never throws for a read or write failure.
/// </summary>
internal static class TodoBackupCopies
{
    /// <summary>
    /// Removes the copy of each note in <paramref name="relativePaths"/> (note file paths relative to
    /// <paramref name="root"/>, like <c>B.md</c> and <c>B/Sub.md</c>), then the folders that are now empty. True when every
    /// copy that existed was removed; false when one is left (under a link, at another real path, not a regular file,
    /// or the removal failed).
    /// </summary>
    internal static bool Remove(string root, IEnumerable<string> relativePaths, RealPathReader realPaths)
    {
        string folder = TodoNotationMigration.BackupPath(root);
        if (!Exists(folder))
        {
            return true;
        }

        bool all = true;
        string? realRoot = null;
        HashSet<string> levels = new HashSet<string>(StringComparer.Ordinal);
        foreach (string relative in relativePaths)
        {
            if (!IsInside(relative))
            {
                all = false;
                continue;
            }

            string copy = Path.Combine(folder, relative);
            if (!Exists(copy))
            {
                continue;
            }

            all &= RemoveOne(root, copy, relative, realPaths, ref realRoot);
            levels.Add(Path.GetDirectoryName(copy)!);
        }

        RemoveEmptyFolders(root, folder, levels);
        return all;
    }

    /// <summary>
    /// Moves the copy of the note <paramref name="fromRelative"/> (a note file path relative to <paramref name="root"/>,
    /// like <c>B.md</c>) to <paramref name="toRelative"/>, and every copy in the folder of its sub pages (<c>B/</c>) to
    /// the same place below the new folder (<c>C/</c>), bytes unchanged. Each target is created new
    /// (<see cref="PrivateFile.OpenNew(string, FileShare)"/>, never over a file) and its real path checked like the
    /// source's before the source is removed by handle; a copy that can't move stays where it was. Then the folders that
    /// are now empty go. True when every copy that existed was moved.
    /// </summary>
    internal static bool Move(string root, string fromRelative, string toRelative, RealPathReader realPaths)
    {
        string folder = TodoNotationMigration.BackupPath(root);
        if (!Exists(folder))
        {
            return true;
        }

        if (!IsInside(fromRelative) || !IsInside(toRelative))
        {
            return false;
        }

        bool all = true;
        List<(string From, string To)> pairs = [];
        if (Exists(Path.Combine(folder, fromRelative)))
        {
            pairs.Add((fromRelative, toRelative));
        }

        string fromStem = Stem(fromRelative);
        string toStem = Stem(toRelative);
        string subFolder = Path.Combine(folder, fromStem);
        try
        {
            if (Exists(subFolder))
            {
                if (TodoMarkerConversion.HasLink(root, subFolder) || !Directory.Exists(subFolder))
                {
                    all = false;
                }
                else
                {
                    all &= CollectSubpages(subFolder, fromStem, toStem, pairs);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            all = false;
        }

        string? realRoot = null;
        HashSet<string> levels = new HashSet<string>(StringComparer.Ordinal);
        foreach ((string from, string to) in pairs)
        {
            all &= MoveOne(root, folder, from, to, realPaths, ref realRoot);
            levels.Add(Path.GetDirectoryName(Path.Combine(folder, from))!);
            levels.Add(Path.GetDirectoryName(Path.Combine(folder, to))!);
        }

        RemoveEmptyFolders(root, folder, levels);
        return all;
    }

    // Adds a (from, to) pair for every file below the real folder `level` (the copies of the sub pages), relative to the
    // root. A link inside is left alone (false); its target is never read.
    private static bool CollectSubpages(string level, string fromLevel, string toLevel, List<(string From, string To)> pairs)
    {
        bool all = true;
        foreach (string entry in Directory.EnumerateFileSystemEntries(level))
        {
            string name = Path.GetFileName(entry);
            string from = Path.Combine(fromLevel, name);
            string to = Path.Combine(toLevel, name);
            if (new FileInfo(entry).LinkTarget is not null)
            {
                all = false;
            }
            else if (Directory.Exists(entry))
            {
                all &= CollectSubpages(entry, from, to, pairs);
            }
            else
            {
                pairs.Add((from, to));
            }
        }

        return all;
    }

    // Removes the copy at `copy` (`relative` below the backup folder) by handle, after the link walk and the real-path
    // check; false when it stays.
    private static bool RemoveOne(string root, string copy, string relative, RealPathReader realPaths, ref string? realRoot)
    {
        try
        {
            if (TodoMarkerConversion.HasLink(root, copy))
            {
                return false;
            }

            realRoot ??= realPaths.Folder(root);
            using FileStream stream = OpenCopy(copy);
            string actual = realPaths.File(stream.SafeFileHandle);
            if (!RealPathReader.Same(actual, realRoot, Tail(relative)))
            {
                return false;
            }

            realPaths.RemoveCreated(stream.SafeFileHandle, actual);
            return true;
        }
        catch (Exception ex) when (IsFailure(ex))
        {
            return false;
        }
    }

    // Moves one copy from `from` to `to` (both relative to the backup folder); false when it stays at `from`.
    private static bool MoveOne(
        string root, string folder, string from, string to, RealPathReader realPaths, ref string? realRoot)
    {
        string source = Path.Combine(folder, from);
        string target = Path.Combine(folder, to);
        try
        {
            if (TodoMarkerConversion.HasLink(root, source) || TodoMarkerConversion.HasLink(root, target)
                || Exists(target))
            {
                return false;
            }

            realRoot ??= realPaths.Folder(root);
            using FileStream copy = OpenCopy(source);
            string actualSource = realPaths.File(copy.SafeFileHandle);
            if (!RealPathReader.Same(actualSource, realRoot, Tail(from)))
            {
                return false;
            }

            byte[] bytes = BoundedFile.Read(copy, NoteStore.MaxEditBytes);
            PrivateFile.CreateFolder(Path.GetDirectoryName(target)!);
            // Created new, so it never overwrites a copy (or follows a link put in its place); shared for delete only, so
            // the desktop can remove it through its folder's handle on Windows.
            using FileStream moved = PrivateFile.OpenNew(target, FileShare.Delete);
            string actualTarget = realPaths.File(moved.SafeFileHandle);
            if (!RealPathReader.Same(actualTarget, realRoot, Tail(to)))
            {
                RemoveQuietly(realPaths, moved, actualTarget);
                return false;
            }

            try
            {
                moved.Write(bytes);
                moved.Flush(flushToDisk: true);
                realPaths.RemoveCreated(copy.SafeFileHandle, actualSource);
                return true;
            }
            catch (Exception ex) when (IsFailure(ex))
            {
                // The copy stays at its old path, so the new one goes again.
                RemoveQuietly(realPaths, moved, actualTarget);
                return false;
            }
        }
        catch (Exception ex) when (IsFailure(ex))
        {
            return false;
        }
    }

    // Opens an existing copy for reading without following a link (a FIFO or device never blocks), shared for delete
    // so the desktop can remove it through its folder's handle on Windows.
    private static FileStream OpenCopy(string path) =>
        RegularFile.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, null);

    // Best effort: removes the file this class created at `path` (its real path) by handle.
    private static void RemoveQuietly(RealPathReader realPaths, FileStream created, string path)
    {
        try
        {
            realPaths.RemoveCreated(created.SafeFileHandle, path);
        }
        catch (Exception ex) when (IsFailure(ex))
        {
            // The move has failed either way.
        }
    }

    // Removes each folder in `levels` and every one above it, up to (not including) the backup folder, while it is
    // empty and a real folder with no link on the way.
    private static void RemoveEmptyFolders(string root, string folder, IEnumerable<string> levels)
    {
        string prefix = folder + Path.DirectorySeparatorChar;
        foreach (string level in levels.OrderByDescending(l => l.Length))
        {
            string current = level;
            while (current.StartsWith(prefix, StringComparison.Ordinal))
            {
                try
                {
                    if (TodoMarkerConversion.HasLink(root, current) || !Directory.Exists(current)
                        || Directory.EnumerateFileSystemEntries(current).Any())
                    {
                        break;
                    }

                    Directory.Delete(current);
                }
                catch (Exception ex) when (IsFailure(ex))
                {
                    break;
                }

                current = Path.GetDirectoryName(current)!;
            }
        }
    }

    // True when something (a file, a folder or a link, also a dangling one) is at `path`.
    private static bool Exists(string path)
    {
        try
        {
            return File.Exists(path) || Directory.Exists(path) || new FileInfo(path).LinkTarget is not null;
        }
        catch (Exception ex) when (IsFailure(ex))
        {
            // Can't be checked: treat it as there, so it is never counted as gone.
            return true;
        }
    }

    // A relative note path that stays inside the root.
    private static bool IsInside(string relative) =>
        relative.Length > 0 && !Path.IsPathRooted(relative) && !relative.StartsWith("..", StringComparison.Ordinal);

    // The note file path without its extension: the folder of its sub pages.
    private static string Stem(string relative) => relative[..^Path.GetExtension(relative).Length];

    // The copy's path below the data folder.
    private static string Tail(string relative) =>
        Path.Combine(TodoMarkerConversion.FolderName, TodoNotationMigration.BackupName, relative);

    private static bool IsFailure(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;
}
