using System.Text.Json;

namespace Context;

/// <summary>One registered graph: its name and the absolute folder path it was registered with (raw).</summary>
internal sealed record GraphEntry
{
    public GraphEntry(string name, string path)
    {
        Name = name;
        Path = path;
    }

    public string Name { get; }

    public string Path { get; }

    /// <summary>Only the type name, like the view records.</summary>
    public override string ToString() => nameof(GraphEntry);
}

/// <summary>How reading <c>graphs.json</c> went.</summary>
internal enum GraphFileKind
{
    /// <summary>There is no <c>graphs.json</c>: only <c>default</c> exists and it is the saved choice.</summary>
    Missing,

    /// <summary>The file was read and is valid.</summary>
    Read,

    /// <summary>The file can't be read, is too large or is not a valid registry.</summary>
    Unreadable,
}

/// <summary>Who can open a graph's folder (job 666, review-security 2).</summary>
internal enum GraphFolderAccess
{
    /// <summary>Only the user: theirs, with no group or other bits (always on Windows).</summary>
    Private,

    /// <summary>A group or other permission bit is set.</summary>
    OpenToOthers,

    /// <summary>The user can't open it: another user's folder.</summary>
    NotOwned,
}

/// <summary>What <c>graphs.json</c> holds: the registered graphs in registry order and the saved choice.</summary>
internal sealed record GraphFile
{
    public GraphFile(GraphFileKind kind, IReadOnlyList<GraphEntry> graphs, string saved, byte[]? bytes)
    {
        Kind = kind;
        Graphs = graphs;
        Saved = saved;
        Bytes = bytes;
    }

    public GraphFileKind Kind { get; }

    /// <summary>The registered graphs (never <c>default</c>) in registry order; empty unless <see cref="GraphFileKind.Read"/>.</summary>
    public IReadOnlyList<GraphEntry> Graphs { get; }

    /// <summary>The saved choice as stored in the registry (or <c>default</c>); <c>default</c> unless read.</summary>
    public string Saved { get; }

    /// <summary>The bytes read (null when missing or unreadable): a write goes ahead only while the file still holds them.</summary>
    internal byte[]? Bytes { get; }

    /// <summary>The registered graph named <paramref name="name"/> (ignoring case), or null.</summary>
    public GraphEntry? Find(string name) =>
        Graphs.FirstOrDefault(g => string.Equals(g.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Only the type name, like the view records.</summary>
    public override string ToString() => nameof(GraphFile);
}

/// <summary>How a graph choice was resolved.</summary>
internal enum GraphResolveKind
{
    /// <summary>The graph opens: <see cref="GraphResolution.Name"/> and <see cref="GraphResolution.Root"/> are set.</summary>
    Opened,

    /// <summary>The name is not registered (or is no valid name): <c>Unknown graph. Run 'context graphs'.</c></summary>
    Unknown,

    /// <summary><c>graphs.json</c> can't be read: <c>Can't read graphs.json.</c></summary>
    Unreadable,

    /// <summary>A registered graph failed a check: <c>Can't open graph &lt;name&gt;: &lt;reason&gt;.</c></summary>
    Failed,
}

/// <summary>
/// The outcome of <see cref="GraphRegistry.Resolve"/>: the graph's name (as registered) and root folder, or one fixed
/// error. A failure never names another graph to use instead.
/// </summary>
internal sealed record GraphResolution
{
    public GraphResolution(GraphResolveKind kind, string? name, string? root, string? reason, string? saved)
    {
        Kind = kind;
        Name = name;
        Root = root;
        Reason = reason;
        Saved = saved;
    }

    public GraphResolveKind Kind { get; }

    /// <summary>The chosen graph's name as registered (<see cref="GraphResolveKind.Opened"/> and <see cref="GraphResolveKind.Failed"/>).</summary>
    public string? Name { get; }

    /// <summary>The graph's folder when opened.</summary>
    public string? Root { get; }

    /// <summary>The fixed reason of <see cref="GraphResolveKind.Failed"/> (lower case, no full stop).</summary>
    public string? Reason { get; }

    /// <summary>
    /// The saved choice when <c>graphs.json</c> was read or is missing (<c>default</c> then); null when it could not be
    /// read.
    /// </summary>
    public string? Saved { get; }

    /// <summary>The one error line for the command line, or null when opened.</summary>
    public string? ErrorText => Kind switch
    {
        GraphResolveKind.Unknown => GraphRegistry.UnknownText,
        GraphResolveKind.Unreadable => GraphRegistry.UnreadableText,
        GraphResolveKind.Failed => $"Can't open graph {Name}: {Reason}.",
        _ => null,
    };

    /// <summary>Only the type name, like the view records.</summary>
    public override string ToString() => nameof(GraphResolution);
}

/// <summary>How a registry change ended.</summary>
internal enum GraphChangeKind
{
    /// <summary>The registry was written.</summary>
    Done,

    /// <summary>A check said no; the registry is unchanged.</summary>
    Refused,

    /// <summary>The write failed; the registry is unchanged.</summary>
    Failed,
}

/// <summary>The result of a registry change: a kind and a fixed text (never an exception message).</summary>
internal sealed record GraphChange
{
    public GraphChange(GraphChangeKind kind, string text)
    {
        Kind = kind;
        Text = text;
    }

    public GraphChangeKind Kind { get; }

    public string Text { get; }

    /// <summary>Only the type name, like the view records.</summary>
    public override string ToString() => nameof(GraphChange);
}

/// <summary>
/// Several data folders ("graphs", job 666). The app folder (<see cref="NoteStore.DefaultFolder"/>) is the folder of
/// the built-in graph <c>default</c> and holds <c>graphs.json</c>:
/// <c>{"version":1,"graphs":[{"name":"work","path":"/abs"}],"saved":"work"}</c>. It is read through
/// <see cref="BoundedFile"/> (<see cref="MaxBytes"/>) and written through <see cref="PrivateFile"/> (a temp file and a
/// move, <c>0600</c> off Windows), each write only while the file still holds the bytes read. A name is only ever looked
/// up in the registry, never made into a path. A registered folder is checked when it is registered and on every open:
/// absolute, an existing folder, no link itself, and its real path neither the same as, inside nor around the real path
/// of <c>default</c> or any other registered graph.
/// </summary>
internal sealed class GraphRegistry
{
    /// <summary>The built-in graph: the app folder itself.</summary>
    public const string DefaultName = "default";

    /// <summary>The registry's file in the app folder.</summary>
    public const string FileName = "graphs.json";

    /// <summary>The most bytes of <c>graphs.json</c> that are read.</summary>
    public const int MaxBytes = 64 * 1024;

    /// <summary>The most registered graphs (<c>default</c> not counted).</summary>
    public const int MaxGraphs = 20;

    /// <summary>The longest name.</summary>
    public const int MaxNameLength = 32;

    /// <summary>The most links followed while resolving one path.</summary>
    public const int MaxLinkHops = 40;

    public const string UnknownText = "Unknown graph. Run 'context graphs'.";
    public const string UnreadableText = "Can't read graphs.json.";
    public const string ChangedText = "graphs.json changed. Try again.";
    public const string WriteFailedText = "Can't write graphs.json.";
    public const string InvalidNameText = "A graph name has 1 to 32 letters, digits, - or _.";
    public const string ReservedNameText = "The name default is taken by the built-in graph.";
    public const string DuplicateNameText = "A graph with that name already exists.";
    public const string FullText = "There are already 20 graphs. Remove one first.";
    public const string RelativeText = "Choose the folder by its full path.";
    public const string MissingText = "That folder doesn't exist.";
    public const string NotFolderText = "That is not a folder.";
    public const string LinkText = "That folder is a link. Choose the folder itself.";
    public const string OverlapText = "That folder is the same as, inside or around another graph's folder.";
    public const string UnresolvableText = "That folder's path can't be resolved.";
    public const string OpenToOthersText = "Other users can open that folder. Run chmod 700 on it, or choose a folder only you can open.";
    public const string NotOwnedText = "That folder isn't yours to open. Choose one of your own folders.";
    public const string SavedGraphText = "The saved graph can't be removed. Switch to another graph first.";

    /// <summary>Why no graph can be added with <see cref="OnlyDefault"/>.</summary>
    public const string OnlyDefaultText = "Context runs on a test folder, so it can't add a graph.";

    // The reasons of a failed open, after "Can't open graph <name>: ".
    public const string MissingReason = "the folder is missing";
    public const string NotFolderReason = "it is not a folder";
    public const string RelativeReason = "its path is not absolute";
    public const string LinkReason = "the folder is a link";
    public const string OverlapReason = "the folder is the same as, inside or around another graph's folder";
    public const string UnresolvableReason = "its path can't be resolved";
    public const string OpenToOthersReason = "other users can open the folder";
    public const string NotOwnedReason = "the folder isn't yours to open";

    private readonly string appFolder;

    /// <param name="appFolder">The app folder (<see cref="NoteStore.DefaultFolder"/>; tests pass a temp folder).</param>
    public GraphRegistry(string appFolder)
    {
        this.appFolder = Path.GetFullPath(appFolder);
        IgnoresCase = NoteStore.FolderIgnoresCase;
        Access = ProbeAccess;
    }

    /// <summary>The app folder: <c>default</c>'s folder and the folder of <c>graphs.json</c>.</summary>
    public string AppFolder => appFolder;

    /// <summary>
    /// Job 1173: true in the desktop's test start, where every other graph lies outside the test folder. The registry then
    /// reads as if there were no <c>graphs.json</c>, so only <c>default</c> is listed and opens and no other graph's
    /// folder is looked at, and every check of a new graph refuses with <see cref="OnlyDefaultText"/>.
    /// </summary>
    public bool OnlyDefault { get; init; }

    /// <summary>The path of <c>graphs.json</c>.</summary>
    public string FilePath => Path.Combine(appFolder, FileName);

    /// <summary>
    /// Test seam: true when the file system holding the given (real) path ignores case; by default
    /// <see cref="NoteStore.FolderIgnoresCase"/>. Two paths are compared ignoring case when it says so for either.
    /// </summary>
    internal Func<string, bool> IgnoresCase { get; set; }

    /// <summary>
    /// Test seam: who can open the given (real) graph folder; by default <see cref="ProbeAccess"/>. Anything but
    /// <see cref="GraphFolderAccess.Private"/> refuses the folder when registering and fails it on every open.
    /// </summary>
    internal Func<string, GraphFolderAccess> Access { get; set; }

    /// <summary>Test seam: runs after the registry was read and before it is written.</summary>
    internal Action? BeforeWrite { get; set; }

    /// <summary>True when <paramref name="name"/> is 1-32 characters of <c>A-Z a-z 0-9 - _</c>.</summary>
    public static bool IsValidName(string? name) =>
        name is { Length: > 0 and <= MaxNameLength } && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    /// <summary>True when <paramref name="name"/> is <c>default</c> (ignoring case).</summary>
    public static bool IsDefault(string? name) => string.Equals(name, DefaultName, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Reads <c>graphs.json</c>. Never throws and never creates anything: a missing file is
    /// <see cref="GraphFileKind.Missing"/>; one that can't be read, is over <see cref="MaxBytes"/> or holds anything
    /// invalid (a bad or duplicate name, <c>default</c>, a relative path, more than <see cref="MaxGraphs"/>, a saved
    /// choice that is not registered) is <see cref="GraphFileKind.Unreadable"/> as a whole.
    /// </summary>
    public GraphFile Read()
    {
        if (OnlyDefault)
        {
            return new GraphFile(GraphFileKind.Missing, [], DefaultName, null);
        }

        byte[] bytes;
        try
        {
            if (Directory.Exists(FilePath))
            {
                return Unreadable();
            }

            bytes = BoundedFile.Read(FilePath, MaxBytes);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return new GraphFile(GraphFileKind.Missing, [], DefaultName, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException)
        {
            return Unreadable();
        }

        return Parse(bytes) ?? Unreadable();
    }

    /// <summary>
    /// Picks the graph: <paramref name="flag"/> (<c>--graph</c>), then <paramref name="variable"/>
    /// (<c>CONTEXT_GRAPH</c>, empty counts as unset), then the saved choice, then <c>default</c>. A name from the flag or
    /// the variable that is no valid name is <see cref="GraphResolveKind.Unknown"/> without touching the file system;
    /// <c>default</c> from either opens the app folder without reading <c>graphs.json</c>. A registered graph is checked
    /// (<see cref="Check"/>) before it opens. Never creates a file or folder and never throws.
    /// </summary>
    public GraphResolution Resolve(string? flag, string? variable)
    {
        string? asked = flag ?? (string.IsNullOrEmpty(variable) ? null : variable);
        if (asked is not null)
        {
            if (!IsValidName(asked))
            {
                return new GraphResolution(GraphResolveKind.Unknown, null, null, null, null);
            }

            if (IsDefault(asked))
            {
                GraphFile peek = Read();
                return Opened(DefaultName, appFolder, peek.Kind == GraphFileKind.Unreadable ? null : peek.Saved);
            }
        }

        GraphFile file = Read();
        if (file.Kind == GraphFileKind.Unreadable)
        {
            return new GraphResolution(GraphResolveKind.Unreadable, null, null, null, null);
        }

        string wanted = asked ?? file.Saved;
        if (IsDefault(wanted))
        {
            return Opened(DefaultName, appFolder, file.Saved);
        }

        GraphEntry? entry = file.Find(wanted);
        if (entry is null)
        {
            return new GraphResolution(GraphResolveKind.Unknown, null, null, null, file.Saved);
        }

        string? reason = Check(file, entry);
        if (reason is not null)
        {
            return new GraphResolution(GraphResolveKind.Failed, entry.Name, null, reason, file.Saved);
        }

        return Opened(entry.Name, entry.Path, file.Saved);
    }

    /// <summary>
    /// The open check of the registered <paramref name="entry"/> (job 666, AC-6): null when it may open, else the fixed
    /// reason. The same checks as <see cref="Register"/>: absolute, an existing folder, no link, no overlap with
    /// <c>default</c> or any other registered graph, and closed to other users.
    /// </summary>
    internal string? Check(GraphFile file, GraphEntry entry)
    {
        PathProblem problem = CheckFolder(entry.Path, file.Graphs.Where(g => !ReferenceEquals(g, entry)));
        return problem switch
        {
            PathProblem.None => null,
            PathProblem.Relative => RelativeReason,
            PathProblem.Missing => MissingReason,
            PathProblem.NotFolder => NotFolderReason,
            PathProblem.Link => LinkReason,
            PathProblem.Overlap => OverlapReason,
            PathProblem.OpenToOthers => OpenToOthersReason,
            PathProblem.NotOwned => NotOwnedReason,
            _ => UnresolvableReason,
        };
    }

    /// <summary>
    /// Registers <paramref name="name"/> for the folder <paramref name="path"/>. Refused (fixed text, registry unchanged):
    /// an invalid, reserved or duplicate name, a 21st graph, a relative, missing or non-folder path, a link, and a real
    /// path the same as, inside or around the real path of <c>default</c> or any registered graph, and (off Windows) a
    /// folder that isn't the user's or that group or others can open (<see cref="Access"/>). Creates
    /// <c>graphs.json</c> when it is missing. Never throws.
    /// </summary>
    public GraphChange Register(string name, string path)
    {
        if (NameRefusal(name, out GraphFile file) is { } refused)
        {
            return Refused(refused);
        }

        if (FolderRefusal(path, file, closedLater: false) is { } unusable)
        {
            return Refused(unusable);
        }

        string stored = Path.TrimEndingDirectorySeparator(path);
        return Write(file, [.. file.Graphs, new GraphEntry(name, stored)], file.Saved);
    }

    /// <summary>
    /// The checks <see cref="Register"/> makes on a name, writing nothing (job 1088): Done with an empty text, or Refused
    /// with the same text. Never throws.
    /// </summary>
    public GraphChange CheckNewName(string name) => Checked(NameRefusal(name, out _));

    /// <summary>
    /// The checks <see cref="Register"/> makes on a folder and on the number of graphs, writing nothing (job 1088): Done
    /// with an empty text, or Refused with the same text. A folder that group or others can open passes: a restore closes
    /// it once the user confirms. Never throws.
    /// </summary>
    public GraphChange CheckNewFolder(string path)
    {
        if (OnlyDefault)
        {
            return Refused(OnlyDefaultText);
        }

        GraphFile file = Read();
        return Checked(FileRefusal(file) ?? FolderRefusal(path, file, closedLater: true));
    }

    private static GraphChange Checked(string? refusal) =>
        refusal is null ? new GraphChange(GraphChangeKind.Done, string.Empty) : Refused(refusal);

    // Why name can't be registered, or null; file is the registry as read (empty when the name alone is refused).
    private string? NameRefusal(string name, out GraphFile file)
    {
        file = Unreadable();
        if (OnlyDefault)
        {
            return OnlyDefaultText;
        }

        if (!IsValidName(name))
        {
            return InvalidNameText;
        }

        if (IsDefault(name))
        {
            return ReservedNameText;
        }

        file = Read();
        return file.Kind != GraphFileKind.Unreadable && file.Find(name) is not null ? DuplicateNameText : FileRefusal(file);
    }

    // Why no graph can be added to file, or null.
    private static string? FileRefusal(GraphFile file) =>
        file.Kind == GraphFileKind.Unreadable ? UnreadableText
        : file.Graphs.Count >= MaxGraphs ? FullText
        : null;

    // Why the folder can't be registered, or null. With closedLater a folder open to others is no reason.
    private string? FolderRefusal(string path, GraphFile file, bool closedLater) => CheckFolder(path, file.Graphs) switch
    {
        PathProblem.None => null,
        PathProblem.OpenToOthers when closedLater => null,
        PathProblem.Relative => RelativeText,
        PathProblem.Missing => MissingText,
        PathProblem.NotFolder => NotFolderText,
        PathProblem.Link => LinkText,
        PathProblem.Overlap => OverlapText,
        PathProblem.OpenToOthers => OpenToOthersText,
        PathProblem.NotOwned => NotOwnedText,
        _ => UnresolvableText,
    };

    /// <summary>
    /// Removes the registry entry <paramref name="name"/>; no file or folder of the graph is touched. Refused for
    /// <c>default</c>, an unknown name and the saved graph. Never throws.
    /// </summary>
    public GraphChange Unregister(string name)
    {
        if (!IsValidName(name) || IsDefault(name))
        {
            return Refused(UnknownText);
        }

        GraphFile file = Read();
        if (file.Kind == GraphFileKind.Unreadable)
        {
            return Refused(UnreadableText);
        }

        GraphEntry? entry = file.Find(name);
        if (entry is null)
        {
            return Refused(UnknownText);
        }

        if (string.Equals(file.Saved, entry.Name, StringComparison.OrdinalIgnoreCase))
        {
            return Refused(SavedGraphText);
        }

        return Write(file, [.. file.Graphs.Where(g => !ReferenceEquals(g, entry))], file.Saved);
    }

    /// <summary>
    /// Saves <paramref name="name"/> (<c>default</c> or a registered graph) as the choice the desktop opens next. Saving
    /// <c>default</c> while there is no <c>graphs.json</c> writes nothing. Refused for an unknown name and an unreadable
    /// file. Never throws.
    /// </summary>
    public GraphChange SaveChoice(string name)
    {
        if (!IsValidName(name))
        {
            return Refused(UnknownText);
        }

        GraphFile file = Read();
        if (file.Kind == GraphFileKind.Unreadable)
        {
            return Refused(UnreadableText);
        }

        if (IsDefault(name))
        {
            if (file.Kind == GraphFileKind.Missing || IsDefault(file.Saved))
            {
                return new GraphChange(GraphChangeKind.Done, DefaultName);
            }

            return Write(file, file.Graphs, DefaultName);
        }

        GraphEntry? entry = file.Find(name);
        if (entry is null)
        {
            return Refused(UnknownText);
        }

        return Write(file, file.Graphs, entry.Name);
    }

    /// <summary>
    /// The real path of <paramref name="path"/>: every part that is a link (symbolic link or junction) is replaced by
    /// its final target, resolved again from its start, at most <see cref="MaxLinkHops"/> times; parts that don't exist
    /// are kept as they are. Throws <see cref="IOException"/> on a loop, too many links or a link that can't be read.
    /// </summary>
    internal static string RealPath(string path)
    {
        string full = Path.GetFullPath(path);
        string current = Path.GetPathRoot(full) ?? throw new IOException("No root.");
        List<string> rest = Parts(full, current);
        int hops = 0;
        while (rest.Count > 0)
        {
            string part = rest[0];
            rest.RemoveAt(0);
            string next = Path.Join(current, part);
            FileInfo entry = new FileInfo(next);
            if (entry.LinkTarget is null)
            {
                current = next;
                continue;
            }

            hops++;
            if (hops > MaxLinkHops)
            {
                throw new IOException("Too many links.");
            }

            FileSystemInfo target = entry.ResolveLinkTarget(returnFinalTarget: true)
                ?? throw new IOException("A link has no target.");
            string targetPath = Path.GetFullPath(target.FullName);
            string targetRoot = Path.GetPathRoot(targetPath) ?? throw new IOException("No root.");
            rest.InsertRange(0, Parts(targetPath, targetRoot));
            current = targetRoot;
        }

        return Path.TrimEndingDirectorySeparator(current);
    }

    /// <summary>
    /// True when the two real paths are the same or one is inside the other, ordinally, or ignoring case when
    /// <see cref="IgnoresCase"/> says so for either.
    /// </summary>
    internal bool Overlap(string first, string second)
    {
        if (AtOrInside(first, second, StringComparison.Ordinal) || AtOrInside(second, first, StringComparison.Ordinal))
        {
            return true;
        }

        bool caseFree = AtOrInside(first, second, StringComparison.OrdinalIgnoreCase)
            || AtOrInside(second, first, StringComparison.OrdinalIgnoreCase);
        return caseFree && (IgnoresCase(first) || IgnoresCase(second));
    }

    private static bool AtOrInside(string wanted, string folder, StringComparison comparison)
    {
        string withSeparator = Path.EndsInDirectorySeparator(folder) ? folder : folder + Path.DirectorySeparatorChar;
        return string.Equals(wanted, folder, comparison) || wanted.StartsWith(withSeparator, comparison);
    }

    private static List<string> Parts(string full, string root) =>
        [.. full[root.Length..].Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries)];

    private enum PathProblem
    {
        None,
        Relative,
        Missing,
        NotFolder,
        Link,
        Overlap,
        OpenToOthers,
        NotOwned,
        Unresolvable,
    }

    // The checks of a registered folder: absolute, an existing folder, no link itself, and its real path apart from
    // default's and from each of the others' (a missing or unresolvable other is compared by its full path).
    private PathProblem CheckFolder(string path, IEnumerable<GraphEntry> others)
    {
        // A "." or ".." part is refused too: the checks below see the lexically normalised path, while the stores would
        // open the stored one through any link before the "..".
        if (string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path) || path.Any(char.IsControl)
            || path.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]).Any(p => p is "." or ".."))
        {
            return PathProblem.Relative;
        }

        string real;
        try
        {
            string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            FileInfo entry = new FileInfo(full);
            if (entry.LinkTarget is not null)
            {
                return PathProblem.Link;
            }

            if (!Directory.Exists(full))
            {
                return File.Exists(full) ? PathProblem.NotFolder : PathProblem.Missing;
            }

            real = RealPath(full);
            if (Overlap(real, RealPath(appFolder)))
            {
                return PathProblem.Overlap;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException or System.Security.SecurityException)
        {
            return PathProblem.Unresolvable;
        }

        foreach (GraphEntry other in others)
        {
            if (Overlap(real, OtherRealPath(other.Path)))
            {
                return PathProblem.Overlap;
            }
        }

        // Last, so every other refusal keeps its own text: off Windows the folder must be the user's and closed to
        // group and others (review-security 2), as the app folder is.
        return Access(real) switch
        {
            GraphFolderAccess.Private => PathProblem.None,
            GraphFolderAccess.OpenToOthers => PathProblem.OpenToOthers,
            _ => PathProblem.NotOwned,
        };
    }

    /// <summary>
    /// Who can open <paramref name="folder"/>, read only and never throwing: on Windows always
    /// <see cref="GraphFolderAccess.Private"/>; elsewhere <see cref="GraphFolderAccess.OpenToOthers"/> when any group or
    /// other bit is set, and <see cref="GraphFolderAccess.NotOwned"/> when, with those bits clear, the user still can't
    /// list it (so it belongs to someone else); a folder that can't be looked at is <c>NotOwned</c> too.
    /// </summary>
    internal static GraphFolderAccess ProbeAccess(string folder)
    {
        if (OperatingSystem.IsWindows())
        {
            return GraphFolderAccess.Private;
        }

        try
        {
            if ((File.GetUnixFileMode(folder) & PrivateFile.GroupOrOther) != 0)
            {
                return GraphFolderAccess.OpenToOthers;
            }

            using IEnumerator<string> entries = Directory.EnumerateFileSystemEntries(folder).GetEnumerator();
            _ = entries.MoveNext();
            return GraphFolderAccess.Private;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException or System.Security.SecurityException)
        {
            return GraphFolderAccess.NotOwned;
        }
    }

    private static string OtherRealPath(string path)
    {
        try
        {
            return RealPath(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException or System.Security.SecurityException)
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        }
    }

    private static GraphResolution Opened(string name, string root, string? saved) =>
        new(GraphResolveKind.Opened, name, root, null, saved);

    private static GraphFile Unreadable() => new(GraphFileKind.Unreadable, [], DefaultName, null);

    private static GraphChange Refused(string text) => new(GraphChangeKind.Refused, text);

    private static GraphFile? Parse(byte[] bytes)
    {
        try
        {
            ReadOnlySpan<byte> json = bytes;
            if (json.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
            {
                json = json[3..];
            }

            using JsonDocument document = JsonDocument.Parse(
                json.ToArray(), new JsonDocumentOptions { AllowDuplicateProperties = false });
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("version", out JsonElement version)
                || version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out int number) || number != 1
                || !root.TryGetProperty("graphs", out JsonElement graphs) || graphs.ValueKind != JsonValueKind.Array
                || graphs.GetArrayLength() > MaxGraphs)
            {
                return null;
            }

            List<GraphEntry> entries = [];
            foreach (JsonElement graph in graphs.EnumerateArray())
            {
                if (graph.ValueKind != JsonValueKind.Object
                    || !graph.TryGetProperty("name", out JsonElement nameElement) || nameElement.ValueKind != JsonValueKind.String
                    || !graph.TryGetProperty("path", out JsonElement pathElement) || pathElement.ValueKind != JsonValueKind.String)
                {
                    return null;
                }

                string name = nameElement.GetString()!;
                string path = pathElement.GetString()!;
                if (!IsValidName(name) || IsDefault(name)
                    || entries.Any(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase))
                    || path.Length == 0 || !Path.IsPathFullyQualified(path) || path.Any(char.IsControl))
                {
                    return null;
                }

                entries.Add(new GraphEntry(name, path));
            }

            string saved = DefaultName;
            if (root.TryGetProperty("saved", out JsonElement savedElement) && savedElement.ValueKind != JsonValueKind.Null)
            {
                if (savedElement.ValueKind != JsonValueKind.String)
                {
                    return null;
                }

                string stored = savedElement.GetString()!;
                if (IsDefault(stored))
                {
                    saved = DefaultName;
                }
                else if (entries.FirstOrDefault(e => string.Equals(e.Name, stored, StringComparison.OrdinalIgnoreCase)) is { } match)
                {
                    saved = match.Name;
                }
                else
                {
                    return null;
                }
            }

            return new GraphFile(GraphFileKind.Read, entries, saved, bytes);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    // Writes the registry when graphs.json still holds the bytes read (or is still missing): a temp file in the app
    // folder, then a move over the file.
    private GraphChange Write(GraphFile read, IReadOnlyList<GraphEntry> graphs, string saved)
    {
        byte[] bytes = Serialize(graphs, saved);
        if (bytes.Length > MaxBytes)
        {
            return Refused(WriteFailedText);
        }

        string temp = Path.Combine(appFolder, $".{FileName}.{Guid.NewGuid():N}.tmp");
        try
        {
            BeforeWrite?.Invoke();
            if (!StillAsRead(read))
            {
                return Refused(ChangedText);
            }

            PrivateFile.CreateFolder(appFolder);
            using (FileStream stream = PrivateFile.OpenNew(temp))
            {
                stream.Write(bytes);
            }

            if (!StillAsRead(read))
            {
                return Refused(ChangedText);
            }

            File.Move(temp, FilePath, overwrite: true);
            return new GraphChange(GraphChangeKind.Done, saved);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException)
        {
            return new GraphChange(GraphChangeKind.Failed, WriteFailedText);
        }
        finally
        {
            try
            {
                if (File.Exists(temp))
                {
                    File.Delete(temp);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A leftover temp file is ignored by every read.
            }
        }
    }

    private bool StillAsRead(GraphFile read)
    {
        GraphFile now = Read();
        if (read.Kind == GraphFileKind.Missing)
        {
            return now.Kind == GraphFileKind.Missing;
        }

        return now.Kind == GraphFileKind.Read && now.Bytes is { } bytes && read.Bytes is { } before
            && bytes.AsSpan().SequenceEqual(before);
    }

    private static byte[] Serialize(IReadOnlyList<GraphEntry> graphs, string saved)
    {
        using MemoryStream stream = new MemoryStream();
        using (Utf8JsonWriter writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", 1);
            writer.WriteStartArray("graphs");
            foreach (GraphEntry graph in graphs)
            {
                writer.WriteStartObject();
                writer.WriteString("name", graph.Name);
                writer.WriteString("path", graph.Path);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteString("saved", saved);
            writer.WriteEndObject();
        }

        stream.WriteByte((byte)'\n');
        return stream.ToArray();
    }
}
