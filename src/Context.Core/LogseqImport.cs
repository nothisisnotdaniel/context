using System.Globalization;
using System.Text;

namespace Context;

/// <summary>Why <see cref="LogseqImport.Scan"/> refused a folder; <see cref="None"/> when it planned an import.</summary>
internal enum LogseqRefusal
{
    None,

    /// <summary>Neither a real <c>pages/</c> nor a real <c>journals/</c> folder (or a path that is not fully qualified).</summary>
    NotGraph,

    /// <summary>The folder is inside the Context folder or holds it.</summary>
    InsideContext,

    /// <summary>More than <see cref="LogseqImport.MaxFiles"/> page and journal files.</summary>
    TooManyFiles,
}

/// <summary>What a planned note is made from.</summary>
internal enum LogseqNoteKind
{
    /// <summary>A file in <c>pages/</c>.</summary>
    Page,

    /// <summary>A file in <c>journals/</c>: a daily note.</summary>
    Journal,

    /// <summary>A missing namespace ancestor: only its heading.</summary>
    Parent,
}

/// <summary>Why a graph file is not imported (a skipped file or a name clash).</summary>
internal enum LogseqSkipKind
{
    /// <summary>A journal file whose name is no <c>yyyy_MM_dd.md</c> of a real date.</summary>
    NotJournalDate,

    /// <summary>A file in <c>pages/</c> that doesn't end in <c>.md</c>.</summary>
    NotMarkdown,

    /// <summary>A symbolic link or another file that is not a regular file.</summary>
    NotRegular,

    /// <summary>The name is no valid note name; <see cref="LogseqSkip.Detail"/> holds the reason.</summary>
    InvalidName,

    /// <summary>The bytes are not strict UTF-8.</summary>
    NotUtf8,

    /// <summary>Over 5 MB, as read or once its heading and global todos are added.</summary>
    TooLarge,

    /// <summary>The file can't be read.</summary>
    Unreadable,

    /// <summary>A parent in its name is a sensitive note, which can't hold subpages.</summary>
    ParentSensitive,

    /// <summary>A clash: Context already has a note with this name (ignoring case, sensitive notes too).</summary>
    AlreadyInContext,

    /// <summary>A clash: an earlier graph file (<see cref="LogseqSkip.Detail"/>) has the same name.</summary>
    SameName,

    /// <summary>
    /// Job 1181: the page would be a second template for daily notes in <c>templates/</c>; <see cref="LogseqSkip.Detail"/>
    /// holds the name of the template already for daily notes (in Context or planned earlier).
    /// </summary>
    SecondDailyTemplate,
}

/// <summary>Why a planned note was not created by <see cref="LogseqImport.ImportGraph"/>.</summary>
internal enum LogseqFailureKind
{
    /// <summary>A note with its name appeared after the preview; it was not touched.</summary>
    Exists,

    /// <summary>The source no longer reads (missing, not UTF-8, too large, not regular).</summary>
    Unreadable,

    /// <summary>The note couldn't be written (also: its parent is missing).</summary>
    Failed,

    /// <summary>The note was created, but storing its assets failed; it keeps the graph's links.</summary>
    AssetsFailed,

    /// <summary>
    /// Job 927: one asset of a created note was not read, as it would take the import over
    /// <see cref="NoteStore.MaxImportTotalBytes"/>; <see cref="LogseqFailure.Name"/> is the asset's path relative to
    /// the graph with <c>/</c> (<c>assets/x.png</c>), and the note keeps that link as written.
    /// </summary>
    OverTotal,
}

/// <summary>One note the import will create. Raw names and paths: the front end cleans them.</summary>
internal sealed record LogseqPlannedNote
{
    public LogseqPlannedNote(LogseqNoteKind kind, string name, string title, string? parent, string? source, string file,
        IReadOnlyList<string> assets)
    {
        Kind = kind;
        Name = name;
        Title = title;
        Parent = parent;
        Source = source;
        File = file;
        Assets = assets;
    }

    public LogseqNoteKind Kind { get; }

    /// <summary>The note's full name (<c>a/b/c</c>).</summary>
    public string Name { get; }

    /// <summary>The last segment of <see cref="Name"/>.</summary>
    public string Title { get; }

    /// <summary>The parent's full name, or <c>null</c> for a top-level note.</summary>
    public string? Parent { get; }

    /// <summary>The full path of the graph file, or <c>null</c> for a <see cref="LogseqNoteKind.Parent"/>.</summary>
    public string? Source { get; }

    /// <summary>The graph file relative to the graph (<c>pages/a___b.md</c>), empty for a parent.</summary>
    public string File { get; }

    /// <summary>The full paths of the asset files the note will take (distinct, in text order).</summary>
    public IReadOnlyList<string> Assets { get; }

    public override string ToString() => nameof(LogseqPlannedNote);
}

/// <summary>A graph file that is not imported: its relative path, the planned name (when known) and why.</summary>
internal sealed record LogseqSkip
{
    public LogseqSkip(LogseqSkipKind kind, string file, string? name, string? detail)
    {
        Kind = kind;
        File = file;
        Name = name;
        Detail = detail;
    }

    public LogseqSkipKind Kind { get; }

    /// <summary>The file relative to the graph (<c>pages/x.md</c>).</summary>
    public string File { get; }

    /// <summary>The note name it would have had, when known.</summary>
    public string? Name { get; }

    /// <summary>
    /// The <see cref="NoteStore.ValidateTitle"/> text, the earlier file of a <see cref="LogseqSkipKind.SameName"/>, or
    /// the first template's name of a <see cref="LogseqSkipKind.SecondDailyTemplate"/>.
    /// </summary>
    public string? Detail { get; }

    public override string ToString() => nameof(LogseqSkip);
}

/// <summary>The answer of <see cref="LogseqImport.Scan"/>: a refusal, or the notes, clashes and skipped files.</summary>
internal sealed record LogseqImportPlan
{
    public LogseqImportPlan(string graph, LogseqRefusal refusal, IReadOnlyList<LogseqPlannedNote> notes,
        IReadOnlyList<LogseqSkip> clashes, IReadOnlyList<LogseqSkip> skipped)
    {
        Graph = graph;
        Refusal = refusal;
        Notes = notes;
        Clashes = clashes;
        Skipped = skipped;
    }

    /// <summary>The graph folder as a full path.</summary>
    public string Graph { get; }

    public LogseqRefusal Refusal { get; }

    /// <summary>The notes to create, parents before their subpages.</summary>
    public IReadOnlyList<LogseqPlannedNote> Notes { get; }

    /// <summary>Files not imported because of a name clash, in file order.</summary>
    public IReadOnlyList<LogseqSkip> Clashes { get; }

    /// <summary>Files not imported for another reason, in file order.</summary>
    public IReadOnlyList<LogseqSkip> Skipped { get; }

    /// <summary>The notes to create that are no daily notes (pages and missing parents).</summary>
    public int PageCount => Notes.Count(n => n.Kind != LogseqNoteKind.Journal);

    /// <summary>The daily notes to create.</summary>
    public int JournalCount => Notes.Count(n => n.Kind == LogseqNoteKind.Journal);

    /// <summary>The asset files to copy, counted once per note.</summary>
    public int AssetCount => Notes.Sum(n => n.Assets.Count);

    public override string ToString() => nameof(LogseqImportPlan);
}

/// <summary>One planned note <see cref="LogseqImport.ImportGraph"/> did not create (or created without its assets).</summary>
internal sealed record LogseqFailure
{
    public LogseqFailure(LogseqFailureKind kind, string name)
    {
        Kind = kind;
        Name = name;
    }

    public LogseqFailureKind Kind { get; }

    public string Name { get; }

    public override string ToString() => nameof(LogseqFailure);
}

/// <summary>The answer of <see cref="LogseqImport.ImportGraph"/>.</summary>
internal sealed record LogseqImportResult
{
    public LogseqImportResult(int pages, int journals, int copied, int assets, IReadOnlyList<LogseqFailure> failures)
    {
        Pages = pages;
        Journals = journals;
        Copied = copied;
        Assets = assets;
        Failures = failures;
    }

    /// <summary>Notes created that are no daily notes.</summary>
    public int Pages { get; }

    /// <summary>Daily notes created.</summary>
    public int Journals { get; }

    /// <summary>Asset files stored as attachments.</summary>
    public int Copied { get; }

    /// <summary>The planned asset files (<see cref="LogseqImportPlan.AssetCount"/>).</summary>
    public int Assets { get; }

    public IReadOnlyList<LogseqFailure> Failures { get; }

    public override string ToString() => nameof(LogseqImportResult);
}

/// <summary>
/// Job 662: imports a LogSeq graph folder. <see cref="Scan"/> only reads (the page and journal files, and the asset
/// files' metadata); <see cref="ImportGraph"/> creates the notes with create-only calls and copies the referenced assets
/// through <see cref="NoteAttachments.Add"/>. Nothing in the graph folder is ever written.
/// </summary>
internal static class LogseqImport
{
    /// <summary>The most page and journal files a graph may have.</summary>
    public const int MaxFiles = 5000;

    public const string PagesFolder = "pages";

    public const string JournalsFolder = "journals";

    public const string AssetsFolder = "assets";

    private const string Extension = ".md";

    private const string NameTooLong = "A note's full name can be at most 400 characters.";

    private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, throwOnInvalidBytes: true);

    private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

    private static readonly string[] AssetExtensions = ["png", "jpg", "jpeg", "gif", "webp", "pdf", NoteAttachments.DrawingExtension];

    private static readonly EnumerationOptions TopLevel = new EnumerationOptions
    {
        RecurseSubdirectories = false,
        AttributesToSkip = 0,
        IgnoreInaccessible = true,
        MatchType = MatchType.Simple,
    };

    /// <summary>
    /// Plans the import of <paramref name="graphFolder"/> into <paramref name="notes"/>. Reads only, never writes.
    /// </summary>
    public static LogseqImportPlan Scan(string graphFolder, NoteStore notes)
    {
        if (string.IsNullOrWhiteSpace(graphFolder) || !Path.IsPathFullyQualified(graphFolder))
        {
            return Refused(graphFolder ?? string.Empty, LogseqRefusal.NotGraph);
        }

        string graph = Path.TrimEndingDirectorySeparator(Path.GetFullPath(graphFolder));
        if (notes.Contains(graph) || new NoteStore(graph).Contains(notes.Root))
        {
            return Refused(graph, LogseqRefusal.InsideContext);
        }

        string pages = Path.Combine(graph, PagesFolder);
        string journals = Path.Combine(graph, JournalsFolder);
        bool hasPages = IsRealFolder(pages);
        bool hasJournals = IsRealFolder(journals);
        if (!hasPages && !hasJournals)
        {
            return Refused(graph, LogseqRefusal.NotGraph);
        }

        List<(string Rel, FileInfo Info, bool Journal)> files = [];
        foreach ((string folder, bool present, bool journal) in new[] { (journals, hasJournals, true), (pages, hasPages, false) })
        {
            if (!present)
            {
                continue;
            }

            string prefix = journal ? JournalsFolder : PagesFolder;
            foreach (FileInfo info in new DirectoryInfo(folder).EnumerateFiles("*", TopLevel))
            {
                files.Add((prefix + "/" + info.Name, info, journal));
                if (files.Count > MaxFiles)
                {
                    return Refused(graph, LogseqRefusal.TooManyFiles);
                }
            }
        }

        files.Sort((a, b) => string.CompareOrdinal(a.Rel, b.Rel));
        List<LogseqSkip> skipped = [];
        List<Candidate> candidates = [];
        foreach ((string rel, FileInfo info, bool journal) in files)
        {
            if (info.Name.StartsWith('.'))
            {
                continue;
            }

            if (NoteStore.IsLink(info) || !NoteStore.IsPlainFile(info))
            {
                skipped.Add(new LogseqSkip(LogseqSkipKind.NotRegular, rel, null, null));
                continue;
            }

            string? fromName;
            if (journal)
            {
                fromName = JournalName(info.Name);
                if (fromName is null)
                {
                    skipped.Add(new LogseqSkip(LogseqSkipKind.NotJournalDate, rel, null, null));
                    continue;
                }
            }
            else if (!info.Name.EndsWith(Extension, StringComparison.OrdinalIgnoreCase))
            {
                skipped.Add(new LogseqSkip(LogseqSkipKind.NotMarkdown, rel, null, null));
                continue;
            }
            else
            {
                fromName = PageName(info.Name[..^Extension.Length]);
            }

            (string? body, LogseqSkipKind? unreadable) = ReadBody(info.FullName);
            if (body is null)
            {
                skipped.Add(new LogseqSkip(unreadable ?? LogseqSkipKind.Unreadable, rel, null, null));
                continue;
            }

            string name = journal ? fromName : TitleProperty(body) ?? fromName;
            string[] segments = name.Split('/').Select(NoteStore.NormalizeTitle).ToArray();
            string joined = string.Join('/', segments);
            string? invalid = segments.Select(NoteStore.ValidateTitle).FirstOrDefault(e => e is not null);
            if (invalid is not null)
            {
                skipped.Add(new LogseqSkip(LogseqSkipKind.InvalidName, rel, joined, invalid));
                continue;
            }

            string global = TodoNotation.ToGlobal(body);
            if (Encoding.UTF8.GetByteCount(Heading(segments[^1])) + (long)Encoding.UTF8.GetByteCount(global) > NoteStore.MaxEditBytes)
            {
                skipped.Add(new LogseqSkip(LogseqSkipKind.TooLarge, rel, joined, null));
                continue;
            }

            // Only the asset paths are kept, never the text: the import reads each file again.
            List<string> assets = FindAssets(graph, info.FullName, global).Select(a => a.Path).Distinct(StringComparer.Ordinal).ToList();
            candidates.Add(new Candidate(rel, info.FullName, journal, segments, assets, DailyNoteTemplate.Declares(global)));
        }

        return Plan(graph, notes, candidates, skipped);
    }

    /// <summary>
    /// Creates the notes of <paramref name="plan"/> in order, each with a create-only call, and stores the asset files
    /// each one references through <paramref name="attachments"/>. A note that exists by now is not touched. Never
    /// writes in the graph folder; never throws for one note's failure. Job 927: the call reads at most
    /// <see cref="NoteStore.MaxImportTotalBytes"/> of assets, in order; an asset that would go over it is not read and
    /// gives one <see cref="LogseqFailureKind.OverTotal"/> per note, and later assets that fit are still stored.
    /// </summary>
    public static LogseqImportResult ImportGraph(LogseqImportPlan plan, NoteStore notes, NoteAttachments attachments)
    {
        int pages = 0;
        int journals = 0;
        int copied = 0;
        List<LogseqFailure> failures = [];
        ImportBudget budget = new ImportBudget(NoteStore.MaxImportTotalBytes);
        if (plan.Refusal != LogseqRefusal.None)
        {
            return new LogseqImportResult(0, 0, 0, 0, failures);
        }

        foreach (LogseqPlannedNote planned in plan.Notes)
        {
            string body = string.Empty;
            if (planned.Source is { } source)
            {
                (string? read, LogseqSkipKind? _) = ReadBody(source);
                if (read is null)
                {
                    failures.Add(new LogseqFailure(LogseqFailureKind.Unreadable, planned.Name));
                    continue;
                }

                body = TodoNotation.ToGlobal(read);
                if (Encoding.UTF8.GetByteCount(Heading(planned.Title)) + (long)Encoding.UTF8.GetByteCount(body) > NoteStore.MaxEditBytes)
                {
                    failures.Add(new LogseqFailure(LogseqFailureKind.Unreadable, planned.Name));
                    continue;
                }
            }

            NoteInfo created;
            try
            {
                created = planned.Parent is { } parent
                    ? notes.CreateChild(parent, planned.Title, body)
                    : notes.CreateWithText(planned.Title, Heading(planned.Title) + body);
            }
            catch (NoteExistsException)
            {
                failures.Add(new LogseqFailure(LogseqFailureKind.Exists, planned.Name));
                continue;
            }
            catch (Exception)
            {
                failures.Add(new LogseqFailure(LogseqFailureKind.Failed, planned.Name));
                continue;
            }

            if (planned.Kind == LogseqNoteKind.Journal)
            {
                journals++;
            }
            else
            {
                pages++;
            }

            if (planned.Source is { } from && body.Length > 0)
            {
                List<string> overTotal = [];
                int stored = CopyAssets(plan.Graph, from, created, planned.Title, body, notes, attachments, budget, overTotal);
                if (stored < 0)
                {
                    failures.Add(new LogseqFailure(LogseqFailureKind.AssetsFailed, created.Name));
                }
                else
                {
                    copied += stored;
                    foreach (string skipped in overTotal)
                    {
                        string name = Path.GetRelativePath(plan.Graph, skipped).Replace(Path.DirectorySeparatorChar, '/');
                        failures.Add(new LogseqFailure(LogseqFailureKind.OverTotal, name));
                    }
                }
            }
        }

        return new LogseqImportResult(pages, journals, copied, plan.AssetCount, failures);
    }

    /// <summary>
    /// The note name of a page file's stem: <c>___</c> becomes <c>/</c>, then <c>%XX</c> sequences are decoded as UTF-8
    /// (the stem as written when that fails).
    /// </summary>
    public static string PageName(string stem) => PercentDecode(stem.Replace("___", "/", StringComparison.Ordinal));

    /// <summary>
    /// The daily note name (<c>yyyy-MM-dd</c>) of a journal file name <c>yyyy_MM_dd.md</c> (ASCII digits, a real date,
    /// <c>.md</c> in any case), or <c>null</c>.
    /// </summary>
    public static string? JournalName(string fileName)
    {
        if (fileName.Length != 13 || !fileName.EndsWith(Extension, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string stem = fileName[..10];
        for (int k = 0; k < stem.Length; k++)
        {
            bool ok = k is 4 or 7 ? stem[k] == '_' : char.IsAsciiDigit(stem[k]);
            if (!ok)
            {
                return null;
            }
        }

        return DateOnly.TryParseExact(stem, "yyyy_MM_dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly day)
            ? day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : null;
    }

    /// <summary>
    /// The value of a <c>title::</c> line (key in any case) among the leading column-0 <c>key:: value</c> lines of
    /// <paramref name="body"/>, trimmed; <c>null</c> when there is none or it is empty.
    /// </summary>
    public static string? TitleProperty(string body)
    {
        foreach (string raw in body.Split('\n'))
        {
            string line = raw.TrimEnd('\r');
            IReadOnlyList<PageAttribute> parsed = AttributeParser.Parse(line);
            if (parsed.Count == 0)
            {
                return null;
            }

            if (parsed[0].Key == "title")
            {
                int separator = line.IndexOf("::", StringComparison.Ordinal);
                string value = line[(separator + 2)..].Trim();
                return value.Length == 0 ? null : value;
            }
        }

        return null;
    }

    // The first line of every imported note.
    private static string Heading(string title) => $"# {title}\n";

    private static LogseqImportPlan Refused(string graph, LogseqRefusal refusal) => new(graph, refusal, [], [], []);

    // A folder that exists and is no link (the link check first, job 927: Exists stats a link's target).
    private static bool IsRealFolder(string path)
    {
        DirectoryInfo info = new DirectoryInfo(path);
        return !NoteStore.IsLink(info) && info.Exists;
    }

    // The text of a page or journal file without its BOM, or null and why. An empty file is an empty page (it is never
    // opened, so a FIFO never blocks).
    private static (string? Body, LogseqSkipKind? Why) ReadBody(string path)
    {
        byte[] bytes;
        try
        {
            FileInfo info = new FileInfo(path);
            if (NoteStore.IsLink(info) || !NoteStore.IsPlainFile(info))
            {
                return (null, LogseqSkipKind.NotRegular);
            }

            bytes = NoteStore.ReadImport(path);
        }
        catch (SpecialImportFileException)
        {
            return (string.Empty, null);
        }
        catch (InvalidDataException)
        {
            return (null, LogseqSkipKind.TooLarge);
        }
        catch (Exception)
        {
            return (null, LogseqSkipKind.Unreadable);
        }

        ReadOnlySpan<byte> body = bytes;
        if (body.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
        {
            body = body[3..];
        }

        try
        {
            return (StrictUtf8.GetString(body), null);
        }
        catch (DecoderFallbackException)
        {
            return (null, LogseqSkipKind.NotUtf8);
        }
    }

    // Drops clashes, then gives every candidate its parent (existing, planned or a new heading-only note), parents first.
    private static LogseqImportPlan Plan(string graph, NoteStore notes, List<Candidate> candidates, List<LogseqSkip> skipped)
    {
        Dictionary<string, (string Name, bool Sensitive)> existing = new(StringComparer.OrdinalIgnoreCase);
        foreach (NoteInfo note in notes.ListSensitive())
        {
            existing.TryAdd(note.Name, (note.Name, true));
        }

        foreach (NoteInfo note in notes.List())
        {
            existing.TryAdd(note.Name, (note.Name, false));
        }

        List<LogseqSkip> clashes = [];
        Dictionary<string, Candidate> kept = new(StringComparer.OrdinalIgnoreCase);
        foreach (Candidate candidate in candidates)
        {
            string key = candidate.Key;
            if (existing.ContainsKey(key))
            {
                clashes.Add(new LogseqSkip(LogseqSkipKind.AlreadyInContext, candidate.Rel, key, null));
            }
            else if (kept.TryGetValue(key, out Candidate? first))
            {
                clashes.Add(new LogseqSkip(LogseqSkipKind.SameName, candidate.Rel, key, first.Rel));
            }
            else
            {
                kept[key] = candidate;
            }
        }

        // Job 1181: the template for daily notes a declaring page under templates/ would be the second of; looked up
        // once, only when such a page is planned.
        Lazy<string?> firstTemplate = new Lazy<string?>(
            () => DailyNoteTemplate.FirstDeclaring(notes, new HashSet<string>(StringComparer.OrdinalIgnoreCase)));
        string? plannedTemplate = null;

        // Final names by the as-written key: an existing note's, a planned page's or a new parent's spelling.
        Dictionary<string, string> named = new(StringComparer.OrdinalIgnoreCase);
        List<LogseqPlannedNote> planned = [];
        foreach (Candidate candidate in kept.Values
            .OrderBy(c => c.Segments.Length)
            .ThenBy(c => c.Rel, StringComparer.Ordinal))
        {
            string? parent = null;
            bool refused = false;
            for (int depth = 1; depth < candidate.Segments.Length && !refused; depth++)
            {
                string key = string.Join('/', candidate.Segments.Take(depth));
                if (existing.TryGetValue(key, out (string Name, bool Sensitive) found))
                {
                    refused = found.Sensitive;
                    parent = found.Name;
                }
                else if (named.TryGetValue(key, out string? known))
                {
                    parent = known;
                }
                else if (kept.ContainsKey(key))
                {
                    // A planned page at this level that was itself refused: its subpages can't go anywhere.
                    refused = true;
                }
                else
                {
                    string title = candidate.Segments[depth - 1];
                    string full = parent is null ? title : parent + "/" + title;
                    if (full.Length > NoteStore.MaxNameLength)
                    {
                        refused = true;
                        break;
                    }

                    planned.Add(new LogseqPlannedNote(LogseqNoteKind.Parent, full, title, parent, null, string.Empty, []));
                    named[key] = full;
                    parent = full;
                }
            }

            if (refused)
            {
                bool sensitive = existing.TryGetValue(candidate.Segments[0], out (string Name, bool Sensitive) top) && top.Sensitive;
                skipped.Add(sensitive
                    ? new LogseqSkip(LogseqSkipKind.ParentSensitive, candidate.Rel, candidate.Key, null)
                    : new LogseqSkip(LogseqSkipKind.InvalidName, candidate.Rel, candidate.Key, NameTooLong));
                continue;
            }

            string leaf = candidate.Segments[^1];
            string name = parent is null ? leaf : parent + "/" + leaf;
            if (name.Length > NoteStore.MaxNameLength)
            {
                skipped.Add(new LogseqSkip(LogseqSkipKind.InvalidName, candidate.Rel, candidate.Key, NameTooLong));
                continue;
            }

            if (candidate.Declares && DailyNoteTemplate.TemplateTitle(name) is { } templateTitle)
            {
                if ((plannedTemplate ?? firstTemplate.Value) is { } first)
                {
                    skipped.Add(new LogseqSkip(LogseqSkipKind.SecondDailyTemplate, candidate.Rel, candidate.Key, first));
                    continue;
                }

                plannedTemplate = templateTitle;
            }

            named[candidate.Key] = name;
            LogseqNoteKind kind = candidate.Journal ? LogseqNoteKind.Journal : LogseqNoteKind.Page;
            planned.Add(new LogseqPlannedNote(kind, name, leaf, parent, candidate.Source, candidate.Rel, candidate.Assets));
        }

        skipped.Sort((a, b) => string.CompareOrdinal(a.File, b.File));
        return new LogseqImportPlan(graph, LogseqRefusal.None, planned, clashes, skipped);
    }

    // The references of the body (inline images and links) whose destination is an asset file that may be taken, with
    // that file's full path; at most NoteAttachments.MaxLinkedNames distinct files. Reads only metadata.
    private static List<(ImportImageReference Reference, string Path)> FindAssets(string graph, string source, string body)
    {
        List<(ImportImageReference, string)> found = [];
        HashSet<string> files = new(StringComparer.Ordinal);
        string folder = Path.GetDirectoryName(source) ?? graph;
        foreach (ImportImageReference reference in ImportImages.Find(Utf8NoBom.GetBytes(body), links: true))
        {
            string? path = AssetPath(graph, folder, reference.Destination);
            if (path is null || (!files.Contains(path) && files.Count >= NoteAttachments.MaxLinkedNames))
            {
                continue;
            }

            files.Add(path);
            found.Add((reference, path));
        }

        return found;
    }

    /// <summary>
    /// The full path of an asset destination, or <c>null</c> when it may not be taken: resolved by string work against
    /// <paramref name="folder"/> (never a rooted path), it must lie inside <c>&lt;graph&gt;/assets/</c>; then every
    /// segment below the graph must be no link, the file a regular file of 1 byte to <see cref="NoteAttachments.MaxBytes"/>
    /// whose extension <see cref="NoteAttachments.Sniff"/> knows. Opens no file.
    /// </summary>
    public static string? AssetPath(string graph, string folder, string destination)
    {
        try
        {
            if (destination.Length == 0 || Path.IsPathRooted(destination) || ImportImages.HasScheme(destination)
                || destination.Contains('\\', StringComparison.Ordinal))
            {
                return null;
            }

            string assets = Path.Combine(graph, AssetsFolder);
            string full = Path.GetFullPath(Path.Combine(folder, destination));
            if (!full.StartsWith(assets + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                return null;
            }

            string extension = Path.GetExtension(full).TrimStart('.').ToLowerInvariant();
            if (!AssetExtensions.Contains(extension, StringComparer.Ordinal))
            {
                return null;
            }

            string[] below = full[(assets.Length + 1)..].Split(Path.DirectorySeparatorChar);
            string current = assets;
            if (!IsRealFolder(current))
            {
                return null;
            }

            for (int k = 0; k < below.Length - 1; k++)
            {
                current = Path.Combine(current, below[k]);
                if (!IsRealFolder(current))
                {
                    return null;
                }
            }

            FileInfo file = new FileInfo(full);
            if (NoteStore.IsLink(file) || !NoteStore.IsPlainFile(file) || file.Length == 0 || file.Length > NoteAttachments.MaxBytes)
            {
                return null;
            }

            return full;
        }
        catch (Exception)
        {
            return null;
        }
    }

    // Stores each asset the created note references (checked again right before its read) and saves the text with only
    // those destinations rewritten. Returns how many files were stored, or -1 when storing or the save failed (the files
    // stored here are deleted again and the note keeps the graph's links). Each file is read within budget; the paths
    // of the files that would go over it (job 927) are added to overTotal, once each, and keep their links.
    private static int CopyAssets(string graph, string source, NoteInfo created, string title, string body, NoteStore notes,
        NoteAttachments attachments, ImportBudget budget, List<string> overTotal)
    {
        List<(ImportImageReference Reference, string Path)> found = FindAssets(graph, source, body);
        if (found.Count == 0)
        {
            return 0;
        }

        Dictionary<ImportImageReference, string> map = [];
        Dictionary<string, string?> stored = new(StringComparer.Ordinal);
        try
        {
            foreach ((ImportImageReference reference, string path) in found)
            {
                if (!stored.TryGetValue(path, out string? src))
                {
                    src = StoreAsset(created, path, attachments, budget, out bool over);
                    stored[path] = src;
                    if (over)
                    {
                        overTotal.Add(path);
                    }
                }

                if (src is not null)
                {
                    map[reference] = src;
                }
            }

            if (map.Count == 0)
            {
                return 0;
            }

            byte[] rewritten = ImportImages.Rewrite(Utf8NoBom.GetBytes(body), map);
            EditableNote opened = notes.ReadForEdit(created);
            NoteSaveResult saved = notes.SaveIfUnchanged(opened, Heading(title) + Utf8NoBom.GetString(rewritten), out _);
            if (saved != NoteSaveResult.Saved)
            {
                throw new IOException("Not saved.");
            }

            return stored.Values.Count(v => v is not null);
        }
        catch (Exception)
        {
            foreach (string? src in stored.Values)
            {
                if (src is null)
                {
                    continue;
                }

                try
                {
                    File.Delete(Path.Combine(NoteAttachments.Folder(created), src[NoteAttachments.SrcPrefix.Length..]));
                }
                catch (Exception)
                {
                    // Best effort: the note still holds the graph's links.
                }
            }

            return -1;
        }
    }

    // Reads one asset (bounded, no-follow, within the import's budget), sniffs it and stores it with the note; its src,
    // or null when it is not taken (over is true when it was not read because of the budget).
    private static string? StoreAsset(NoteInfo created, string path, NoteAttachments attachments, ImportBudget budget,
        out bool over)
    {
        over = false;
        byte[] bytes;
        try
        {
            bytes = NoteStore.ReadImportImage(path, budget);
        }
        catch (ImportOverTotalException)
        {
            over = true;
            return null;
        }
        catch (Exception)
        {
            return null;
        }

        if (NoteAttachments.Sniff(NoteAttachments.CleanName(path), bytes) == AttachmentType.Unsupported)
        {
            return null;
        }

        AttachmentAdd added = attachments.Add(created.Reference, path, bytes);
        return added.Kind == AttachmentAddKind.Added ? added.Src : null;
    }

    // %XX sequences as UTF-8; the text as written when a sequence is malformed or the bytes aren't valid UTF-8.
    private static string PercentDecode(string text)
    {
        if (!text.Contains('%', StringComparison.Ordinal))
        {
            return text;
        }

        List<byte> bytes = [];
        for (int k = 0; k < text.Length; k++)
        {
            char c = text[k];
            if (c == '%')
            {
                if (k + 2 >= text.Length || !char.IsAsciiHexDigit(text[k + 1]) || !char.IsAsciiHexDigit(text[k + 2]))
                {
                    return text;
                }

                bytes.Add(Convert.ToByte(text.Substring(k + 1, 2), 16));
                k += 2;
                continue;
            }

            bytes.AddRange(Encoding.UTF8.GetBytes(c.ToString()));
        }

        try
        {
            return StrictUtf8.GetString(bytes.ToArray());
        }
        catch (DecoderFallbackException)
        {
            return text;
        }
    }

    // One page or journal file that may become a note.
    private sealed class Candidate
    {
        public Candidate(string rel, string source, bool journal, string[] segments, IReadOnlyList<string> assets, bool declares)
        {
            Declares = declares;
            Rel = rel;
            Source = source;
            Journal = journal;
            Segments = segments;
            Assets = assets;
        }

        public string Rel { get; }

        public string Source { get; }

        public bool Journal { get; }

        public string[] Segments { get; }

        public IReadOnlyList<string> Assets { get; }

        /// <summary>Job 1181: the page's text declares a template for daily notes.</summary>
        public bool Declares { get; }

        public string Key => string.Join('/', Segments);
    }
}
