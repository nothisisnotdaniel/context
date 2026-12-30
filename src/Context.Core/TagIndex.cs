using Microsoft.Data.Sqlite;

namespace Context;

/// <summary>A tag and how many notes have it.</summary>
internal sealed record TagCount
{
    public TagCount(string tag, int count)
    {
        Tag = tag;
        Count = count;
    }

    public string Tag { get; }

    public int Count { get; }
}

/// <summary>A person mentioned with <c>@[Name]</c> and how many notes mention them.</summary>
internal sealed record PersonCount
{
    public PersonCount(string person, int count)
    {
        Person = person;
        Count = count;
    }

    /// <summary>
    /// Returns only the type name: the name is raw outside text, so formatting this record must never print it.
    /// </summary>
    public override string ToString() => nameof(PersonCount);

    /// <summary>
    /// The name shown for the person (raw): the title of their page under <c>people</c> when it exists, else the
    /// ordinal-first spelling among the mentions.
    /// </summary>
    public string Person { get; }

    /// <summary>The number of notes that mention the person, not counting the person's own page.</summary>
    public int Count { get; }
}

/// <summary>Which way the <c>[[note links]]</c> between two notes go, seen from the note asked about.</summary>
internal enum NoteLinkDirection
{
    /// <summary>No <c>[[link]]</c> either way: the notes only share tags.</summary>
    None,

    /// <summary>The note asked about links to <see cref="NoteLink.Note"/>.</summary>
    To,

    /// <summary><see cref="NoteLink.Note"/> links to the note asked about.</summary>
    From,

    /// <summary>Both notes link to each other.</summary>
    Both,
}

/// <summary>
/// A note linked to another note: by the tags the two share (sorted), by <c>[[note links]]</c>
/// (<see cref="Direction"/>), or both.
/// </summary>
internal sealed record NoteLink
{
    /// <summary>A link by shared tags only: <see cref="Direction"/> is <c>None</c>, <see cref="Missing"/> false.</summary>
    public NoteLink(string note, IReadOnlyList<string> sharedTags)
        : this(note, sharedTags, NoteLinkDirection.None, missing: false)
    {
    }

    public NoteLink(string note, IReadOnlyList<string> sharedTags, NoteLinkDirection direction, bool missing)
    {
        Note = note;
        SharedTags = sharedTags;
        Direction = direction;
        Missing = missing;
    }

    /// <summary>
    /// The other note's name (raw), or for a <see cref="Missing"/> note the link target as written.
    /// </summary>
    public string Note { get; }

    /// <summary>The tags the two notes share, sorted (ordinal); empty when they share none.</summary>
    public IReadOnlyList<string> SharedTags { get; }

    /// <summary>Which way the <c>[[note links]]</c> go; <c>None</c> when the notes only share tags.</summary>
    public NoteLinkDirection Direction { get; }

    /// <summary>
    /// True when the note asked about links to <see cref="Note"/> but no note has that name yet. Then
    /// <see cref="Direction"/> is <c>To</c> and <see cref="SharedTags"/> is empty. Once the note exists, the
    /// link resolves without the linking note being edited.
    /// </summary>
    public bool Missing { get; }
}

/// <summary>The indexed note names, for matching typed names and <c>[[link]]</c> targets in constant time.</summary>
internal sealed class NameLookup
{
    private readonly HashSet<string> exact = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> folded = new(StringComparer.OrdinalIgnoreCase);

    public NameLookup(IEnumerable<string> names)
    {
        foreach (string name in names)
        {
            exact.Add(name);
            folded.TryAdd(name, name);
        }
    }

    /// <summary>The note called <paramref name="wanted"/>: an exact match first, then one ignoring case.</summary>
    public string? Match(string wanted, bool exactOnly = false)
    {
        if (exact.Contains(wanted))
        {
            return wanted;
        }

        return !exactOnly && folded.TryGetValue(wanted, out string? name) ? name : null;
    }

    /// <summary>
    /// The note a <c>[[link]]</c> target names, like <c>/open</c>: the target as written, then with one trailing
    /// <c>.md</c> removed (ignoring case); each step is <see cref="Match"/>. <c>null</c> if no note matches.
    /// </summary>
    public string? Resolve(string target)
    {
        string? found = Match(target);
        if (found is null && target.EndsWith(".md", StringComparison.OrdinalIgnoreCase) && target.Length > 3)
        {
            found = Match(target[..^3]);
        }

        return found;
    }

    /// <summary>
    /// The note and heading a <c>[[link]]</c> target names: the whole target through <see cref="Resolve"/> first (so a
    /// title with a <c>#</c>, like <c>C# notes</c>, still works, with no heading), then the note part of
    /// <see cref="NoteLinkParser.Split"/> with its heading. <see cref="NoteLinkTarget.Note"/> is the resolved name.
    /// <c>null</c> if no note matches (an empty note part, as in <c>[[#Intro]]</c>, names none).
    /// </summary>
    public NoteLinkTarget? ResolveLink(string target)
    {
        if (Resolve(target) is { } whole)
        {
            return new NoteLinkTarget(whole, null);
        }

        NoteLinkTarget split = NoteLinkParser.Split(target);
        if (split.Note.Length == 0)
        {
            return null;
        }

        return Resolve(split.Note) is { } name ? new NoteLinkTarget(name, split.Heading) : null;
    }
}

/// <summary>
/// A decision row of the index (jobs 343, 349): the note, the marker's 1-based line, its key prefix and number (both
/// <c>null</c> when it has no number yet), the paragraph text (raw) and the note's stored last-write time (UTC).
/// </summary>
internal sealed record IndexedDecision(string Note, int Line, string? Prefix, int? Number, string Text, DateTime Modified)
{
    /// <summary>
    /// The other places that hold the same key with the same text (copies, job 349): (note, 1-based line), in note and
    /// line order; empty when there are none or the decision has no number.
    /// </summary>
    public IReadOnlyList<(string Note, int Line)> Places { get; init; } = [];

    /// <summary>Whether it is an open question (job 1110): a <c>?d</c> paragraph whose number was never saved as decided.</summary>
    public bool Open { get; init; }

    /// <summary>An open question's options (raw); <see cref="DecisionOptions.None"/> for a decision.</summary>
    public DecisionOptions Options { get; init; } = DecisionOptions.None;

    /// <summary>The first line of <see cref="Text"/>.</summary>
    public string Headline => Text.IndexOf('\n', StringComparison.Ordinal) is int end and >= 0 ? Text[..end] : Text;

    /// <summary>Returns only the type name: the text is raw note text.</summary>
    public override string ToString() => nameof(IndexedDecision);
}

/// <summary>
/// A <c>decision_folders</c> row (job 349): a foreign folder's GUID, the prefix its notes share with this folder, the
/// alias they show as here, and whether the clash line was shown.
/// </summary>
internal sealed record DecisionFolderAlias(string Guid, string Prefix, string Alias, bool Warned);

/// <summary>
/// Thrown when <c>context.db</c> can't be opened or isn't a valid database. The file is never
/// deleted or overwritten then.
/// </summary>
internal sealed class TagIndexException : IOException
{
    public TagIndexException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}

/// <summary>
/// The index of which note has which tag, kept in SQLite at <c>&lt;root&gt;/context.db</c>. The Markdown
/// files are the source of truth: <see cref="Sync"/> rebuilds the index from them, never the other way
/// round. Every value reaches SQL as a parameter.
/// </summary>
internal sealed class TagIndex
{
    /// <summary>The file name of the database inside the root.</summary>
    public const string FileName = "context.db";

    private const string DueFormat = "yyyy-MM-dd";

    private const string Schema = """
        CREATE TABLE IF NOT EXISTS notes(name TEXT NOT NULL PRIMARY KEY, modified INTEGER);
        CREATE TABLE IF NOT EXISTS note_tags(
            note TEXT NOT NULL,
            tag TEXT NOT NULL,
            PRIMARY KEY(note, tag));
        CREATE INDEX IF NOT EXISTS note_tags_tag ON note_tags(tag);
        CREATE TABLE IF NOT EXISTS note_links(
            note TEXT NOT NULL,
            target TEXT NOT NULL,
            heading TEXT,
            whole_key TEXT,
            part_key TEXT,
            PRIMARY KEY(note, target));
        CREATE TABLE IF NOT EXISTS note_people(
            note TEXT NOT NULL,
            person TEXT NOT NULL,
            spelling TEXT NOT NULL,
            PRIMARY KEY(note, person));
        CREATE INDEX IF NOT EXISTS note_people_person ON note_people(person);
        CREATE TABLE IF NOT EXISTS note_attributes(
            note TEXT NOT NULL,
            key TEXT NOT NULL,
            value_key TEXT NOT NULL,
            value TEXT NOT NULL,
            PRIMARY KEY(note, key, value_key));
        CREATE INDEX IF NOT EXISTS note_attributes_key_value ON note_attributes(key, value_key);
        CREATE TABLE IF NOT EXISTS note_decisions(
            note TEXT NOT NULL,
            line INTEGER NOT NULL,
            text TEXT NOT NULL,
            number INTEGER,
            prefix TEXT,
            open INTEGER NOT NULL DEFAULT 0,
            options TEXT,
            PRIMARY KEY(note, line));
        CREATE TABLE IF NOT EXISTS decision_owners(
            prefix TEXT NOT NULL,
            number INTEGER NOT NULL,
            note TEXT NOT NULL,
            PRIMARY KEY(prefix, number));
        CREATE TABLE IF NOT EXISTS decision_folders(
            guid TEXT NOT NULL,
            prefix TEXT NOT NULL,
            alias TEXT NOT NULL,
            warned INTEGER NOT NULL DEFAULT 0,
            PRIMARY KEY(guid, prefix));
        CREATE TABLE IF NOT EXISTS decision_counter(high INTEGER NOT NULL, prefix TEXT);
        CREATE TABLE IF NOT EXISTS decision_numbers(
            prefix TEXT NOT NULL,
            number INTEGER NOT NULL,
            decided INTEGER NOT NULL DEFAULT 0,
            PRIMARY KEY(prefix, number));
        CREATE TABLE IF NOT EXISTS decision_state(key TEXT NOT NULL PRIMARY KEY, value TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS note_todos(
            note TEXT NOT NULL,
            line INTEGER NOT NULL,
            due TEXT,
            text TEXT NOT NULL,
            raw TEXT NOT NULL,
            PRIMARY KEY(note, line));
        CREATE TABLE IF NOT EXISTS note_todo_children(
            note TEXT NOT NULL,
            line INTEGER NOT NULL,
            seq INTEGER NOT NULL,
            depth INTEGER NOT NULL,
            text TEXT NOT NULL,
            PRIMARY KEY(note, line, seq));
        CREATE TABLE IF NOT EXISTS note_done_todos(
            note TEXT NOT NULL,
            line INTEGER NOT NULL,
            text TEXT NOT NULL,
            PRIMARY KEY(note, line));
        CREATE TABLE IF NOT EXISTS note_topics(
            note TEXT NOT NULL,
            line INTEGER NOT NULL,
            person TEXT NOT NULL,
            text TEXT NOT NULL,
            raw TEXT NOT NULL,
            PRIMARY KEY(note, line));
        CREATE TABLE IF NOT EXISTS note_reviews(
            note TEXT NOT NULL,
            line INTEGER NOT NULL,
            due TEXT NOT NULL,
            raw TEXT NOT NULL,
            PRIMARY KEY(note));
        CREATE TABLE IF NOT EXISTS note_items(
            note TEXT NOT NULL,
            item INTEGER NOT NULL,
            PRIMARY KEY(note, item));
        CREATE TABLE IF NOT EXISTS note_glossary(
            note TEXT NOT NULL,
            line INTEGER NOT NULL,
            term TEXT NOT NULL,
            term_key TEXT NOT NULL,
            meaning TEXT NOT NULL,
            PRIMARY KEY(note, line));
        CREATE INDEX IF NOT EXISTS note_items_item ON note_items(item);
        CREATE VIRTUAL TABLE IF NOT EXISTS note_text USING fts5(note UNINDEXED, body, tokenize='trigram');
        CREATE TABLE IF NOT EXISTS note_text_rows(note TEXT PRIMARY KEY, row INTEGER NOT NULL);
        CREATE TABLE IF NOT EXISTS note_skipped(note TEXT PRIMARY KEY);
        """;

    /// <summary>
    /// The one read of <c>note_links</c> in <see cref="Links"/>: only the note's own rows and the rows whose whole target
    /// or note part could name it (<c>$k</c> = the note name upper-cased invariant, <c>$kmd</c> = <c>$k</c> + <c>.MD</c>),
    /// through the primary key and the <c>whole_key</c> and <c>part_key</c> indexes, never a scan of the table.
    /// </summary>
    internal const string LinksSql =
        "SELECT note, target FROM note_links "
            + "WHERE note = $note OR whole_key IN ($k, $kmd) OR part_key IN ($k, $kmd) ORDER BY note, target";

    /// <summary>
    /// The parser version the stored tags were made with, kept in <c>PRAGMA user_version</c>. When the
    /// database has an older one, <see cref="Sync"/> re-parses every note once. 1: <c>#[bracket tags]</c>.
    /// 2: <c>[[note links]]</c>. 3: subpages (full names, link targets up to <see cref="NoteLinkParser.MaxTargetLength"/>).
    /// 4: <c>@[person]</c> mentions (and <c>@[[x]]</c> is no link). 5: <c>key:: value</c> attributes. 6: a link target
    /// that runs into a code span is no link. 7: note text (the full-text table <c>note_text</c>). 8: <c>Decision:</c> lines
    /// (<c>note_decisions</c>). 9: open <c>- [ ]</c> todos (<c>note_todos</c>). 10: the heading of a
    /// <c>[[Note#Heading]]</c> link (<c>note_links.heading</c>). 11: <c>next: @[Name]</c> topics (<c>note_topics</c>),
    /// which are no longer note todos. 12: <c>review:yyyy-MM-dd</c> lines (<c>note_reviews</c>). 13: <c>#&lt;n&gt;</c> work item references
    /// (<c>note_items</c>). 14: <c>note_text_rows</c> (note -> <c>note_text</c> rowid), <c>note_skipped</c> (notes over
    /// <see cref="NoteStore.MaxNoteBytes"/>) and the link keys <c>note_links.whole_key</c>/<c>part_key</c>. 15: note
    /// todos are <c>- { }</c> lines (job 329); a <c>- [ ]</c> line is a note-local checkbox and no longer in <c>note_todos</c>.
    /// 16: an <c>affiliation::</c> value is a comma-separated list (job 332), one <c>note_attributes</c> row per part.
    /// 17: decisions are <c>#!d</c> paragraphs (job 343), one <c>note_decisions</c> row per paragraph with its
    /// <c>number</c> (NULL for a bare marker); <c>Decision:</c> lines are no longer read.
    /// 18: decisions are <c>!d</c> paragraphs with an optional <c>&lt;prefix&gt;-&lt;n&gt;</c> token (job 349);
    /// <c>note_decisions.prefix</c> is the key prefix (an alias for a clashing foreign folder, <c>decision_folders</c>),
    /// and <c>decision_owners</c> is keyed by <c>(prefix, number)</c>.
    /// 19: <c>Term:: meaning</c> glossary lines (job 380, <c>note_glossary</c>).
    /// 20: work item references also as <c>AB#&lt;n&gt;</c> (job 381, <c>note_items</c>).
    /// 21: done <c>- {x}</c> note todos (job 578, <c>note_done_todos</c>), which hide older meeting copies.
    /// 22: <c>@[Surname, Firstname]</c> is stored as <c>Firstname Surname</c> (job 609, <c>note_people</c>).
    /// 23: todos in Logseq notation (job 602): note todos are <c>- GLATER</c> / <c>- GNOW</c> lines, done ones
    /// <c>- GDONE</c>; the old boxes are no longer read.
    /// 24: the sub-bullets under an open note todo (job 675, <c>note_todo_children</c>).
    /// 25: a mention with an invisible character (<see cref="SafeText.IsInvisible"/>) is no mention (job 897,
    /// <c>note_people</c>).
    /// 26: <c>~~~</c> fences, closed only by a run of the same character at least as long as the opener, are skipped by
    /// every parser on <see cref="TagParser.LinesOutsideFences"/>, and a <c>@[..]</c> mention or <c>#[..]</c> tag that
    /// runs into a code span is none (job 943, <c>note_tags</c>, <c>note_people</c>, <c>note_links</c> and the rest).
    /// 27: <c>\[</c>, <c>\]</c> and <c>\\</c> are escapes inside a <c>[[link]]</c> (job 957, <see cref="NoteLinkText"/>):
    /// <c>[[Plan \[draft\]]]</c> links <c>Plan [draft]</c>, and <c>[[a\]]</c> is no link (<c>note_links</c>).
    /// 28: <c>?d</c> open questions with their options (job 1110, <c>note_decisions.open</c> and <c>options</c>), leading
    /// zeros in <c>ab12-0042</c>, <c>decision_numbers</c> (every number seen with an own prefix and whether it was decided;
    /// never pruned), the prefix <c>decision_counter</c> belongs to, and <c>decision_folders</c> by folder and prefix.
    /// </summary>
    public const int ParserVersion = 28;

    /// <summary>
    /// How long opening <c>context.db</c> and starting <see cref="Sync"/>'s write transaction wait while another
    /// process (the desktop app, another command line run) holds a lock on it, before giving up with a
    /// <see cref="TagIndexException"/>.
    /// </summary>
    public static readonly TimeSpan BusyTimeout = TimeSpan.FromSeconds(5);

    private readonly string root;

    // Job 349: whether the last Sync, DecisionFolderAliases or MarkDecisionFolderWarned saw a decision_folders row not
    // yet warned; an in-memory flag, so a caller can skip the query while nothing is left to show.
    private volatile bool unwarnedDecisionFolders;
    private readonly TimeSpan busyTimeout;
    private int reads;

    /// <param name="root">The folder <c>context.db</c> lives in.</param>
    public TagIndex(string root)
        : this(root, BusyTimeout)
    {
    }

    /// <summary>Like the public constructor with another busy timeout (tests use a short one).</summary>
    internal TagIndex(string root, TimeSpan busyTimeout)
    {
        this.root = Path.GetFullPath(root);
        this.busyTimeout = busyTimeout;
    }

    /// <summary>
    /// The random source of a new decision alias (job 349): an int below the bound. Cryptographic by default; tests set
    /// a fake.
    /// </summary>
    internal Func<int, int> AliasRandom { get; set; } = DecisionFolder.RandomBelow;

    /// <summary>The own folder's decision id (<c>decision-folder.json</c> in the root), or <c>null</c> when it can't be read.</summary>
    public DecisionFolder? OwnFolder => DecisionFolder.Read(root);

    /// <summary>The prefix new decisions get (<see cref="OwnFolder"/>), or <c>null</c> when it can't be read.</summary>
    public string? OwnPrefix => OwnFolder?.Prefix;

    /// <summary>How many times this instance opened the database (one per sync or query); for tests.</summary>
    internal int Reads => Volatile.Read(ref reads);

    /// <summary>The full path of <c>context.db</c>.</summary>
    public string FilePath => Path.Combine(root, FileName);

    /// <summary>
    /// Brings the index up to date with the notes in <paramref name="store"/>, in one transaction. Creates
    /// the root folder and the database if missing. A note is re-parsed (tags and <c>[[note links]]</c>) only
    /// when its last-write time (UTC ticks) differs from the stored one. Notes that are gone lose their rows.
    /// A note that can't be read or is over <see cref="NoteStore.MaxNoteBytes"/> is kept with no tags, no links,
    /// no text and no stored time, so it is retried on the next sync. The cap counts the bytes actually read from the
    /// file (<see cref="BoundedFile.Read"/> stops in its read loop), a UTF-8 BOM and invalid UTF-8 bytes included, never
    /// the length of the decoded text: a note of exactly <see cref="NoteStore.MaxNoteBytes"/> bytes is indexed, one byte
    /// more is not. A note over the cap gets a <c>note_skipped</c> row (<see cref="Skipped"/>), which goes once it is
    /// back under the cap, unreadable for another reason, or gone. Link targets are stored as written and resolved
    /// against note names only when queried. Each <c>note_text</c> row's rowid is kept in <c>note_text_rows</c> and the
    /// row is deleted by that rowid; a sync first drops every <c>note_text</c> row that is not its note's mapped row and
    /// every mapping whose row is gone or names another note (written by an older version, for example), and re-parses
    /// those notes. A re-parsed
    /// note's text is written to <c>note_text</c> again (no row for a note that can't be read or is over
    /// <see cref="NoteStore.MaxNoteBytes"/>); sensitive notes are never listed, so never indexed.
    /// Throws <see cref="TagIndexException"/> if the database can't be opened or isn't valid.
    /// </summary>
    public void Sync(NoteStore store)
    {
        PrivateFile.CreateFolder(root);
        IReadOnlyList<NoteInfo> notes = store.List();
        Run(connection =>
        {
            // BEGIN IMMEDIATE: take the write lock up front (waiting up to the busy timeout), so a sync never fails
            // half way when another process writes at the same time.
            using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
            long version;
            using (SqliteCommand pragma = Command(connection, transaction, "PRAGMA user_version"))
            {
                version = Convert.ToInt64(pragma.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
            }

            // Read inside the transaction: another process changes decision-folder.json only in one of its own.
            DecisionFolder? folder = DecisionFolder.Read(root);
            EnsureSecureDelete(connection, transaction);
            bool upgrade = version < ParserVersion;
            if (upgrade)
            {
                // Tags were parsed by an older parser: forget the stored times so every note is re-parsed. Every note
                // text is written again then, so the old rows go in one statement instead of one scan per note.
                Execute(connection, transaction, "UPDATE notes SET modified = NULL");
                Execute(connection, transaction, "DELETE FROM note_text");
                Execute(connection, transaction, "DELETE FROM note_text_rows");
                if (version > 0)
                {
                    // An older database always knew its counter, also before the first number; a new one doesn't.
                    Execute(
                        connection,
                        transaction,
                        "INSERT INTO decision_counter(high) SELECT 0 WHERE NOT EXISTS (SELECT 1 FROM decision_counter)");
                }
            }
            else
            {
                RepairText(connection, transaction);
            }

            if (folder is not null)
            {
                NoteDecisionFolder(connection, transaction, folder);
            }

            JoinDecisionNumberFile(connection, transaction);

            Dictionary<string, long?> stored = new(StringComparer.Ordinal);
            using (SqliteCommand select = Command(connection, transaction, "SELECT name, modified FROM notes"))
            using (SqliteDataReader reader = select.ExecuteReader())
            {
                while (reader.Read())
                {
                    stored[reader.GetString(0)] = reader.IsDBNull(1) ? null : reader.GetInt64(1);
                }
            }

            HashSet<string> current = new(StringComparer.Ordinal);
            foreach (NoteInfo note in notes)
            {
                current.Add(note.Name);
                long modified = File.GetLastWriteTimeUtc(note.Path).Ticks;
                if (stored.TryGetValue(note.Name, out long? known) && known == modified)
                {
                    continue;
                }

                IReadOnlyList<string> tags;
                IReadOnlyList<string> targets;
                IReadOnlyList<string> people;
                IReadOnlyList<PageAttribute> attributes;
                IReadOnlyList<ParsedDecision> decisions;
                IReadOnlyList<ParsedNoteTodo> noteTodos;
                IReadOnlyList<ParsedNoteTodo> doneTodos;
                IReadOnlyList<ParsedTopic> topics;
                IReadOnlyList<GlossaryLine> glossary;
                ParsedReview? review;
                IReadOnlyList<int> items;
                string? body;
                bool tooLarge = false;
                long? newModified = modified;
                try
                {
                    // A note over NoteStore.MaxNoteBytes throws FileTooLargeException and counts as unreadable.
                    string text = store.Read(note);
                    body = text;
                    tags = TagParser.Parse(text);
                    targets = NoteLinkParser.Parse(text);
                    people = PersonParser.Parse(text);
                    attributes = AttributeParser.Parse(text);
                    decisions = DecisionParser.Parse(text);
                    noteTodos = NoteTodoParser.Parse(text);
                    doneTodos = NoteTodoParser.ParseDone(text);
                    topics = TopicParser.Parse(text);
                    glossary = GlossaryParser.Parse(text);
                    review = ReviewDateParser.Parse(text);
                    items = WorkItemParser.Parse(text);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    tooLarge = ex is FileTooLargeException;
                    tags = [];
                    targets = [];
                    people = [];
                    attributes = [];
                    decisions = [];
                    noteTodos = [];
                    doneTodos = [];
                    topics = [];
                    glossary = [];
                    review = null;
                    items = [];
                    body = null;
                    newModified = null;
                }

                Execute(connection, transaction, "DELETE FROM note_tags WHERE note = $note", ("$note", note.Name));
                foreach (string tag in tags)
                {
                    Execute(
                        connection,
                        transaction,
                        "INSERT INTO note_tags(note, tag) VALUES($note, $tag)",
                        ("$note", note.Name),
                        ("$tag", tag));
                }

                Execute(connection, transaction, "DELETE FROM note_links WHERE note = $note", ("$note", note.Name));
                foreach (string target in targets)
                {
                    Execute(
                        connection,
                        transaction,
                        "INSERT INTO note_links(note, target, heading, whole_key, part_key) "
                            + "VALUES($note, $target, $heading, $whole, $part)",
                        ("$note", note.Name),
                        ("$target", target),
                        ("$heading", NoteLinkParser.Split(target).Heading),
                        ("$whole", LinkKey(target)),
                        ("$part", LinkKey(NoteLinkParser.Split(target).Note)));
                }

                Execute(connection, transaction, "DELETE FROM note_people WHERE note = $note", ("$note", note.Name));
                foreach (string person in people)
                {
                    Execute(
                        connection,
                        transaction,
                        "INSERT INTO note_people(note, person, spelling) VALUES($note, $person, $spelling)",
                        ("$note", note.Name),
                        ("$person", PersonParser.Key(person)),
                        ("$spelling", person));
                }

                Execute(connection, transaction, "DELETE FROM note_attributes WHERE note = $note", ("$note", note.Name));
                HashSet<string> affiliations = new(StringComparer.Ordinal);
                foreach (PageAttribute attribute in attributes)
                {
                    if (attribute.Key == PeopleAttributes.AffiliationKey)
                    {
                        // An affiliation is a list: one row per part, each value_key once per note (first spelling).
                        foreach (string part in AttributeParser.ListParts(attribute.Value))
                        {
                            string partKey = AttributeParser.ValueKey(part);
                            if (affiliations.Add(partKey))
                            {
                                InsertAttribute(connection, transaction, note.Name, attribute.Key, partKey, part);
                            }
                        }

                        continue;
                    }

                    InsertAttribute(
                        connection, transaction, note.Name, attribute.Key, AttributeParser.ValueKey(attribute.Value), attribute.Value);
                }

                Execute(connection, transaction, "DELETE FROM note_decisions WHERE note = $note", ("$note", note.Name));
                Guid? noteGuid = decisions.Count > 0 && body is not null ? DecisionFolder.NoteGuid(body) : null;
                List<int> openLines = [.. decisions.Where(d => d.Open).Select(d => d.Line)];
                IReadOnlyList<DecisionOptions> options =
                    openLines.Count > 0 && body is not null ? DecisionOptions.Read(body, openLines) : [];
                int question = 0;
                foreach (ParsedDecision decision in decisions)
                {
                    // A plain number is replaced by the next save: like a bare marker, it has no number yet. An own prefix
                    // that clashes (DecisionFolder.Clashes) shows as the alias of that folder and prefix.
                    string? prefix = decision.Prefix is string written && folder is not null && folder.Clashes(noteGuid, written)
                        ? DecisionAlias(connection, transaction, noteGuid!.Value, written, folder)
                        : decision.Prefix;
                    Execute(
                        connection,
                        transaction,
                        "INSERT INTO note_decisions(note, line, text, number, prefix, open, options) "
                            + "VALUES($note, $line, $text, $number, $prefix, $open, $options)",
                        ("$note", note.Name),
                        ("$line", decision.Line),
                        ("$text", decision.Text),
                        ("$number", prefix is null ? null : decision.Number),
                        ("$prefix", prefix),
                        ("$open", decision.Open ? 1 : 0),
                        ("$options", decision.Open ? options[question++].ToJson() : null));
                }

                Execute(connection, transaction, "DELETE FROM note_todos WHERE note = $note", ("$note", note.Name));
                foreach (ParsedNoteTodo todo in noteTodos)
                {
                    Execute(
                        connection,
                        transaction,
                        "INSERT INTO note_todos(note, line, due, text, raw) VALUES($note, $line, $due, $text, $raw)",
                        ("$note", note.Name),
                        ("$line", todo.Line),
                        ("$due", todo.Due?.ToString(DueFormat, System.Globalization.CultureInfo.InvariantCulture)),
                        ("$text", todo.Text),
                        ("$raw", todo.Raw));
                }

                Execute(connection, transaction, "DELETE FROM note_todo_children WHERE note = $note", ("$note", note.Name));
                foreach (ParsedNoteTodo todo in noteTodos)
                {
                    for (int seq = 0; seq < todo.Children.Count; seq++)
                    {
                        Execute(
                            connection,
                            transaction,
                            "INSERT INTO note_todo_children(note, line, seq, depth, text) "
                                + "VALUES($note, $line, $seq, $depth, $text)",
                            ("$note", note.Name),
                            ("$line", todo.Line),
                            ("$seq", seq),
                            ("$depth", todo.Children[seq].Depth),
                            ("$text", todo.Children[seq].Text));
                    }
                }

                Execute(connection, transaction, "DELETE FROM note_done_todos WHERE note = $note", ("$note", note.Name));
                foreach (ParsedNoteTodo todo in doneTodos)
                {
                    Execute(
                        connection,
                        transaction,
                        "INSERT INTO note_done_todos(note, line, text) VALUES($note, $line, $text)",
                        ("$note", note.Name),
                        ("$line", todo.Line),
                        ("$text", todo.Text));
                }

                Execute(connection, transaction, "DELETE FROM note_topics WHERE note = $note", ("$note", note.Name));
                foreach (ParsedTopic topic in topics)
                {
                    Execute(
                        connection,
                        transaction,
                        "INSERT INTO note_topics(note, line, person, text, raw) VALUES($note, $line, $person, $text, $raw)",
                        ("$note", note.Name),
                        ("$line", topic.Line),
                        ("$person", topic.Person),
                        ("$text", topic.Text),
                        ("$raw", topic.Raw));
                }

                Execute(connection, transaction, "DELETE FROM note_glossary WHERE note = $note", ("$note", note.Name));
                foreach (GlossaryLine entry in glossary)
                {
                    Execute(
                        connection,
                        transaction,
                        "INSERT INTO note_glossary(note, line, term, term_key, meaning) VALUES($note, $line, $term, $key, $meaning)",
                        ("$note", note.Name),
                        ("$line", entry.Line),
                        ("$term", entry.Term),
                        ("$key", GlossaryParser.Key(entry.Term)),
                        ("$meaning", entry.Meaning));
                }

                Execute(connection, transaction, "DELETE FROM note_reviews WHERE note = $note", ("$note", note.Name));
                if (review is not null)
                {
                    Execute(
                        connection,
                        transaction,
                        "INSERT INTO note_reviews(note, line, due, raw) VALUES($note, $line, $due, $raw)",
                        ("$note", note.Name),
                        ("$line", review.Line),
                        ("$due", review.Due.ToString(DueFormat, System.Globalization.CultureInfo.InvariantCulture)),
                        ("$raw", review.Raw));
                }

                Execute(connection, transaction, "DELETE FROM note_items WHERE note = $note", ("$note", note.Name));
                foreach (int item in items)
                {
                    Execute(
                        connection,
                        transaction,
                        "INSERT INTO note_items(note, item) VALUES($note, $item)",
                        ("$note", note.Name),
                        ("$item", item));
                }

                if (!upgrade)
                {
                    DeleteText(connection, transaction, note.Name);
                }

                if (body is not null)
                {
                    Execute(
                        connection,
                        transaction,
                        "INSERT INTO note_text(note, body) VALUES($note, $body)",
                        ("$note", note.Name),
                        ("$body", body));
                    Execute(
                        connection,
                        transaction,
                        "INSERT INTO note_text_rows(note, row) VALUES($note, last_insert_rowid())",
                        ("$note", note.Name));
                }

                Execute(connection, transaction, "DELETE FROM note_skipped WHERE note = $note", ("$note", note.Name));
                if (tooLarge)
                {
                    Execute(connection, transaction, "INSERT INTO note_skipped(note) VALUES($note)", ("$note", note.Name));
                }

                Execute(
                    connection,
                    transaction,
                    "INSERT INTO notes(name, modified) VALUES($note, $modified) "
                        + "ON CONFLICT(name) DO UPDATE SET modified = excluded.modified",
                    ("$note", note.Name),
                    ("$modified", newModified));
            }

            foreach (string gone in stored.Keys.Where(n => !current.Contains(n)))
            {
                Execute(connection, transaction, "DELETE FROM note_tags WHERE note = $note", ("$note", gone));
                Execute(connection, transaction, "DELETE FROM note_links WHERE note = $note", ("$note", gone));
                Execute(connection, transaction, "DELETE FROM note_people WHERE note = $note", ("$note", gone));
                Execute(connection, transaction, "DELETE FROM note_attributes WHERE note = $note", ("$note", gone));
                Execute(connection, transaction, "DELETE FROM note_decisions WHERE note = $note", ("$note", gone));
                Execute(connection, transaction, "DELETE FROM note_todos WHERE note = $note", ("$note", gone));
                Execute(connection, transaction, "DELETE FROM note_todo_children WHERE note = $note", ("$note", gone));
                Execute(connection, transaction, "DELETE FROM note_done_todos WHERE note = $note", ("$note", gone));
                Execute(connection, transaction, "DELETE FROM note_topics WHERE note = $note", ("$note", gone));
                Execute(connection, transaction, "DELETE FROM note_glossary WHERE note = $note", ("$note", gone));
                Execute(connection, transaction, "DELETE FROM note_reviews WHERE note = $note", ("$note", gone));
                Execute(connection, transaction, "DELETE FROM note_items WHERE note = $note", ("$note", gone));
                DeleteText(connection, transaction, gone);
                Execute(connection, transaction, "DELETE FROM note_skipped WHERE note = $note", ("$note", gone));
                Execute(connection, transaction, "DELETE FROM notes WHERE name = $note", ("$note", gone));
            }

            // Tag and link rows whose note row is missing (e.g. edited by hand) would otherwise never go away.
            Execute(connection, transaction, "DELETE FROM note_tags WHERE note NOT IN (SELECT name FROM notes)");
            Execute(connection, transaction, "DELETE FROM note_links WHERE note NOT IN (SELECT name FROM notes)");
            Execute(connection, transaction, "DELETE FROM note_people WHERE note NOT IN (SELECT name FROM notes)");
            Execute(connection, transaction, "DELETE FROM note_attributes WHERE note NOT IN (SELECT name FROM notes)");
            Execute(connection, transaction, "DELETE FROM note_decisions WHERE note NOT IN (SELECT name FROM notes)");
            Execute(connection, transaction, "DELETE FROM note_todos WHERE note NOT IN (SELECT name FROM notes)");
            Execute(connection, transaction, "DELETE FROM note_todo_children WHERE note NOT IN (SELECT name FROM notes)");
            Execute(connection, transaction, "DELETE FROM note_done_todos WHERE note NOT IN (SELECT name FROM notes)");
            Execute(connection, transaction, "DELETE FROM note_topics WHERE note NOT IN (SELECT name FROM notes)");
            Execute(connection, transaction, "DELETE FROM note_glossary WHERE note NOT IN (SELECT name FROM notes)");
            Execute(connection, transaction, "DELETE FROM note_reviews WHERE note NOT IN (SELECT name FROM notes)");
            Execute(connection, transaction, "DELETE FROM note_items WHERE note NOT IN (SELECT name FROM notes)");
            Execute(connection, transaction, "DELETE FROM note_skipped WHERE note NOT IN (SELECT name FROM notes)");
            PruneOrphanText(connection, transaction);
            AssignDecisionOwners(connection, transaction);
            if (folder is not null)
            {
                NoteDecisionNumbers(connection, transaction, folder);
            }

            if (upgrade)
            {
                // A constant, not user input: PRAGMA takes no parameters.
                Execute(connection, transaction, $"PRAGMA user_version = {ParserVersion}");
            }

            bool unwarned = AnyUnwarnedDecisionFolder(connection, transaction);
            transaction.Commit();
            unwarnedDecisionFolders = unwarned;
            return 0;
        });
    }

    /// <summary>
    /// Job 349: <c>true</c> when the last <see cref="Sync"/>, <see cref="DecisionFolderAliases"/> or
    /// <see cref="MarkDecisionFolderWarned"/> of this instance saw a <c>decision_folders</c> row not yet warned (also one
    /// another process stored). Reads no file, so it is cheap to ask on every state change; <c>false</c> before any of
    /// them ran.
    /// </summary>
    public bool HasUnwarnedDecisionFolders => unwarnedDecisionFolders;

    // The rows DecisionFolderAliases lists (well-formed only), so a malformed row never keeps the flag set.
    private static bool AnyUnwarnedDecisionFolder(SqliteConnection connection, SqliteTransaction? transaction) =>
        ReadDecisionFolderAliases(connection, transaction).Any(row => !row.Warned);

    /// <summary>
    /// Runs <paramref name="select"/> on each <c>(note, body)</c> row of <c>note_text</c> that contains
    /// <paramref name="text"/> by the trigram tokenizer (ignoring case), unsorted, and keeps only its non-null results:
    /// no body is kept, so each can be released once its row is done. The text reaches SQL only as a parameter, quoted
    /// as one FTS5 phrase, so FTS syntax in it (<c>OR</c>, <c>NEAR</c>, <c>*</c>, <c>-</c>, quotes) is literal text.
    /// Under 3 characters nothing matches. The match is only a pre-filter: <see cref="SearchView.Build"/> checks each
    /// line itself.
    /// </summary>
    public IReadOnlyList<T> Search<T>(string text, Func<string, string, T?> select)
        where T : class
    {
        string phrase = "\"" + text.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
        return Run(connection =>
        {
            List<T> rows = [];
            using SqliteCommand command = Command(connection, null, "SELECT note, body FROM note_text WHERE note_text MATCH $q");
            command.Parameters.AddWithValue("$q", phrase);
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                if (select(reader.GetString(0), reader.GetString(1)) is { } row)
                {
                    rows.Add(row);
                }
            }

            return (IReadOnlyList<T>)rows;
        });
    }

    /// <summary>
    /// Runs <paramref name="select"/> on the <c>(note, body)</c> <c>note_text</c> row of each of
    /// <paramref name="notes"/>, found by its rowid through <c>note_text_rows</c> (the note name is a bound parameter),
    /// and keeps only its non-null results, in the order of <paramref name="notes"/>. A note with no row is skipped.
    /// Used by <see cref="SearchView.Build(TagIndex, NoteStore, string?, string, DateOnly?, DateOnly?, TimeZoneInfo)"/>
    /// for a work item query.
    /// </summary>
    public IReadOnlyList<T> TextsOf<T>(IReadOnlyList<string> notes, Func<string, string, T?> select)
        where T : class => Run(connection =>
    {
        List<T> rows = [];
        using SqliteCommand command = Command(
            connection,
            null,
            "SELECT t.note, t.body FROM note_text_rows r JOIN note_text t ON t.rowid = r.row AND t.note = r.note "
                + "WHERE r.note = $note");
        SqliteParameter parameter = command.Parameters.Add("$note", SqliteType.Text);
        foreach (string note in notes)
        {
            parameter.Value = note;
            using SqliteDataReader reader = command.ExecuteReader();
            if (reader.Read() && select(reader.GetString(0), reader.GetString(1)) is { } row)
            {
                rows.Add(row);
            }
        }

        return (IReadOnlyList<T>)rows;
    });

    /// <summary>
    /// The notes the last <see cref="Sync"/> left out because they are over <see cref="NoteStore.MaxNoteBytes"/> (the
    /// <c>note_skipped</c> rows), sorted by name ignoring case, then ordinal.
    /// </summary>
    public IReadOnlyList<string> Skipped() => Run(connection =>
    {
        List<string> names = [];
        using SqliteCommand command = Command(connection, null, "SELECT note FROM note_skipped");
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            names.Add(reader.GetString(0));
        }

        return (IReadOnlyList<string>)SortNames(names);
    });

    /// <summary>
    /// Every <c>(note, body)</c> row of <c>note_text</c> in one <c>SELECT</c> (no parameters), sorted by note
    /// (ordinal): the whole text of each plain note the last <see cref="Sync"/> could read. Sensitive notes, notes that
    /// couldn't be read and notes over <see cref="NoteStore.MaxNoteBytes"/> have no row. Used by
    /// <see cref="SimilarNotesView.Build"/>.
    /// </summary>
    public IReadOnlyList<(string Note, string Body)> NoteTexts() => Run(connection =>
    {
        List<(string Note, string Body)> rows = [];
        using SqliteCommand command = Command(connection, null, "SELECT note, body FROM note_text");
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add((reader.GetString(0), reader.GetString(1)));
        }

        return (IReadOnlyList<(string Note, string Body)>)rows.OrderBy(r => r.Note, StringComparer.Ordinal).ToList();
    });

    /// <summary>
    /// The decisions of the log, unsorted: every unnumbered <c>note_decisions</c> row, plus for each key
    /// <c>(prefix, number)</c> only the first row (lowest line) of its owner (<c>decision_owners</c>), each with its
    /// note's stored last-write time (UTC) and its copies (<see cref="IndexedDecision.Places"/>: every other row with the
    /// same key and the same text). Rows of notes without a stored time (they couldn't be read) and of non-owners are
    /// left out. With a non-blank <paramref name="tag"/> (normalized by <see cref="NormalizeTag"/>, reaching SQL only as
    /// a parameter) only the decisions of notes that have that tag.
    /// </summary>
    public IReadOnlyList<IndexedDecision> Decisions(string? tag)
    {
        string? wanted = string.IsNullOrWhiteSpace(tag) ? null : NormalizeTag(tag);
        return Run(connection =>
        {
            string sql = DecisionSelect + " WHERE n.modified IS NOT NULL AND " + OwnedDecision;
            if (wanted is not null)
            {
                sql += " AND d.note IN (SELECT note FROM note_tags WHERE tag = $tag)";
            }

            using SqliteCommand command = Command(connection, null, sql);
            if (wanted is not null)
            {
                command.Parameters.AddWithValue("$tag", wanted);
            }

            return (IReadOnlyList<IndexedDecision>)WithPlaces(connection, ReadDecisions(command));
        });
    }

    /// <summary>
    /// The decision with key <paramref name="prefix"/>-<paramref name="number"/> as its owner holds it (the owner's
    /// first row with that key, with its <see cref="IndexedDecision.Places"/>), or <c>null</c> when no readable owner
    /// holds it. Both reach SQL only as parameters.
    /// </summary>
    public IndexedDecision? DecisionByKey(string prefix, int number) => Run(connection =>
    {
        using SqliteCommand command = Command(
            connection,
            null,
            DecisionSelect + " WHERE n.modified IS NOT NULL AND d.prefix = $prefix AND d.number = $number AND " + OwnedDecision);
        command.Parameters.AddWithValue("$prefix", prefix);
        command.Parameters.AddWithValue("$number", number);
        return WithPlaces(connection, ReadDecisions(command)).FirstOrDefault();
    });

    /// <summary>
    /// The decision or open question <paramref name="reference"/> points at (<see cref="DecisionByKey"/>). One without a
    /// prefix is the number under <paramref name="folder"/>'s current prefix, else under its newest earlier one that a
    /// readable owner holds it with (job 1110); without a folder it points at nothing.
    /// </summary>
    public IndexedDecision? DecisionByReference(DecisionRef reference, DecisionFolder? folder) =>
        (reference.Prefix is string prefix ? [prefix] : folder?.Prefixes ?? [])
            .Select(p => DecisionByKey(p, reference.Number))
            .FirstOrDefault(d => d is not null);

    /// <summary>
    /// The headline (first text line, raw) of each key of <paramref name="keys"/> that a readable owner holds, read in
    /// one connection; unknown keys are not in the result. Each part reaches SQL only as a parameter.
    /// </summary>
    public IReadOnlyDictionary<(string Prefix, int Number), string> DecisionHeadlines(IEnumerable<(string Prefix, int Number)> keys)
    {
        List<(string Prefix, int Number)> wanted = keys.Distinct().ToList();
        return Run(connection =>
        {
            Dictionary<(string Prefix, int Number), string> headlines = [];
            foreach ((string prefix, int number) in wanted)
            {
                using SqliteCommand command = Command(
                    connection,
                    null,
                    DecisionSelect + " WHERE n.modified IS NOT NULL AND d.prefix = $prefix AND d.number = $number AND " + OwnedDecision);
                command.Parameters.AddWithValue("$prefix", prefix);
                command.Parameters.AddWithValue("$number", number);
                if (ReadDecisions(command).FirstOrDefault() is { } decision)
                {
                    headlines[(prefix, number)] = decision.Headline;
                }
            }

            return (IReadOnlyDictionary<(string Prefix, int Number), string>)headlines;
        });
    }

    /// <summary>The <c>decision_owners</c> rows of <paramref name="prefix"/>: number -> owning note's full name.</summary>
    public IReadOnlyDictionary<int, string> DecisionOwners(string prefix) =>
        Run(connection => DecisionOwners(connection, null, prefix));

    internal static IReadOnlyDictionary<int, string> DecisionOwners(
        SqliteConnection connection, SqliteTransaction? transaction, string prefix)
    {
        Dictionary<int, string> owners = [];
        using SqliteCommand command = Command(connection, transaction, "SELECT number, note FROM decision_owners WHERE prefix = $prefix");
        command.Parameters.AddWithValue("$prefix", prefix);
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            long number = reader.GetInt64(0);
            if (number is >= 1 and <= DecisionParser.MaxNumber)
            {
                owners[(int)number] = reader.GetString(1);
            }
        }

        return owners;
    }

    /// <summary>
    /// Every owned number of <paramref name="prefix"/> whose owner holds it in a row: number -> the text of the owner's
    /// first row with it (the one the log shows). An owner with no row (unreadable or oversized) has no entry. Raw note
    /// text.
    /// </summary>
    public IReadOnlyDictionary<int, string> OwnedDecisionTexts(string prefix) =>
        Run(connection => OwnedDecisionTexts(connection, null, prefix));

    internal static IReadOnlyDictionary<int, string> OwnedDecisionTexts(
        SqliteConnection connection, SqliteTransaction? transaction, string prefix)
    {
        Dictionary<int, string> texts = [];
        using SqliteCommand command = Command(
            connection,
            transaction,
            "SELECT o.number, (SELECT d.text FROM note_decisions d WHERE d.note = o.note AND d.prefix = o.prefix "
                + "AND d.number = o.number ORDER BY d.line LIMIT 1) FROM decision_owners o WHERE o.prefix = $prefix");
        command.Parameters.AddWithValue("$prefix", prefix);
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            long number = reader.GetInt64(0);
            if (number is >= 1 and <= DecisionParser.MaxNumber && !reader.IsDBNull(1))
            {
                texts[(int)number] = reader.GetString(1);
            }
        }

        return texts;
    }

    /// <summary>
    /// Every <c>decision_folders</c> row (job 349): a foreign folder's GUID (as stored), a prefix it shares with this
    /// folder, the alias its decisions show as here, and whether the clash was shown. Rows with a malformed prefix or
    /// alias are left out.
    /// </summary>
    public IReadOnlyList<DecisionFolderAlias> DecisionFolderAliases() => Run(connection =>
    {
        IReadOnlyList<DecisionFolderAlias> rows = ReadDecisionFolderAliases(connection, null);
        unwarnedDecisionFolders = rows.Any(row => !row.Warned);
        return rows;
    });

    private static IReadOnlyList<DecisionFolderAlias> ReadDecisionFolderAliases(
        SqliteConnection connection, SqliteTransaction? transaction)
    {
        List<DecisionFolderAlias> rows = [];
        using SqliteCommand command = Command(
            connection, transaction, "SELECT guid, prefix, alias, warned FROM decision_folders ORDER BY rowid");
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            string prefix = reader.GetString(1);
            string alias = reader.GetString(2);
            if (DecisionFolder.IsPrefix(prefix) && DecisionFolder.IsPrefix(alias))
            {
                rows.Add(new DecisionFolderAlias(reader.GetString(0), prefix, alias, reader.GetInt64(3) != 0));
            }
        }

        return rows;
    }

    /// <summary>Marks the clash of folder <paramref name="guid"/> as shown (job 349); the GUID reaches SQL as a parameter.</summary>
    public void MarkDecisionFolderWarned(string guid)
    {
        PrivateFile.CreateFolder(root);
        Run(connection =>
        {
            Execute(connection, null, "UPDATE decision_folders SET warned = 1 WHERE guid = $guid", ("$guid", guid));
            unwarnedDecisionFolders = AnyUnwarnedDecisionFolder(connection, null);
            return 0;
        });
    }

    /// <summary>
    /// Reserves <paramref name="count"/> consecutive new decision numbers in one <see cref="InLedger"/> transaction and
    /// returns the first (<see cref="DecisionLedger.Reserve"/>), or <c>null</c> when none are left. A folder without
    /// <c>decision-folder.json</c> counts as one with <paramref name="prefix"/>. The caller knows that the counter is this
    /// folder's (the start step ran, see <see cref="DecisionNumbering.Start"/>), so no new prefix is taken here.
    /// </summary>
    public int? ReserveDecisionNumbers(string prefix, int count, IReadOnlyCollection<int>? taken = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        return InLedger(new DecisionFolder(prefix, Guid.NewGuid(), true), ledger =>
        {
            ledger.AssumeKnown();
            return ledger.Reserve(count, taken ?? []);
        });
    }

    /// <summary>
    /// Runs <paramref name="work"/> on the folder's decision numbers (job 1110, <see cref="DecisionLedger"/>) in one
    /// <c>BEGIN IMMEDIATE</c> transaction, so one process at a time numbers and changes the two decision files. Any
    /// exception rolls the index back. Sync first: the ledger sees the notes as last synced.
    /// <paramref name="fallback"/> is the folder id while <c>decision-folder.json</c> is missing.
    /// </summary>
    internal T InLedger<T>(DecisionFolder? fallback, Func<DecisionLedger, T> work)
    {
        PrivateFile.CreateFolder(root);
        return Run(connection =>
        {
            using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
            T result = work(new DecisionLedger(connection, transaction, root, fallback));
            transaction.Commit();
            return result;
        });
    }

    /// <summary>
    /// Creates <c>decision-folder.json</c> (<see cref="DecisionFolder.Load"/>) with a prefix that no alias, marker or
    /// reference in the synced plain notes has, and notes its counter as known (job 1110), in one write transaction. A
    /// file made meanwhile by another process is read. <c>null</c> when there is one that can't be read.
    /// </summary>
    internal DecisionFolder? CreateDecisionFolder(Func<int, int>? randomBelow, Func<Guid>? newGuid)
    {
        PrivateFile.CreateFolder(root);
        return Run(connection =>
        {
            using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
            string path = DecisionFolder.PathIn(root);
            if (File.Exists(path) || Directory.Exists(path))
            {
                return DecisionFolder.Read(root);
            }

            DecisionNumberFile? file = DecisionNumberFile.Read(root);
            HashSet<string> avoid = KnownDecisionPrefixes(connection, transaction);
            foreach (string body in NoteBodies(connection, transaction))
            {
                DecisionLedger.AddPrefixes(body, avoid);
            }

            if (file is not null)
            {
                avoid.Add(file.Prefix);
                avoid.UnionWith(file.Decided.Keys);
            }

            DecisionFolder? folder = DecisionFolder.Load(root, randomBelow, newGuid, avoid);
            if (folder is not null)
            {
                long high = Math.Max(DecisionCounter(connection, transaction)?.High ?? 0, file?.High ?? 0);
                StoreDecisionCounter(connection, transaction, high, folder.Prefix);
                transaction.Commit();
            }

            return folder;
        });
    }

    // The counter's last number and the prefix it belongs to (null: not known yet, a database from before version 28).
    internal static (long High, string? Prefix)? DecisionCounter(SqliteConnection connection, SqliteTransaction transaction)
    {
        using SqliteCommand select = Command(
            connection, transaction, "SELECT high, prefix FROM decision_counter ORDER BY high DESC LIMIT 1");
        using SqliteDataReader reader = select.ExecuteReader();
        return reader.Read() ? (reader.GetInt64(0), reader.IsDBNull(1) ? null : reader.GetString(1)) : null;
    }

    internal static void StoreDecisionCounter(SqliteConnection connection, SqliteTransaction transaction, long high, string prefix)
    {
        if (DecisionCounter(connection, transaction) == (high, prefix))
        {
            return;
        }

        Execute(connection, transaction, "DELETE FROM decision_counter");
        Execute(
            connection,
            transaction,
            "INSERT INTO decision_counter(high, prefix) VALUES($high, $prefix)",
            ("$high", high),
            ("$prefix", prefix));
    }

    // Every valid row of decision_numbers.
    internal static IReadOnlyList<(string Prefix, int Number, bool Decided)> SeenDecisionNumbers(
        SqliteConnection connection, SqliteTransaction transaction)
    {
        List<(string Prefix, int Number, bool Decided)> rows = [];
        using SqliteCommand select = Command(connection, transaction, "SELECT prefix, number, decided FROM decision_numbers");
        using SqliteDataReader reader = select.ExecuteReader();
        while (reader.Read())
        {
            long number = reader.GetInt64(1);
            if (number is >= 1 and <= DecisionParser.MaxNumber)
            {
                rows.Add((reader.GetString(0), (int)number, reader.GetInt64(2) != 0));
            }
        }

        return rows;
    }

    internal static void AddSeenDecisionNumber(SqliteConnection connection, SqliteTransaction transaction, string prefix, int number) =>
        Execute(
            connection,
            transaction,
            "INSERT OR IGNORE INTO decision_numbers(prefix, number) VALUES($prefix, $number)",
            ("$prefix", prefix),
            ("$number", number));

    // Whether a note row stands under the alias of folder guid and prefix (a removed clash leaves only the alias).
    internal static bool HasClash(SqliteConnection connection, SqliteTransaction transaction, Guid guid, string prefix)
    {
        using SqliteCommand select = Command(
            connection,
            transaction,
            "SELECT EXISTS (SELECT 1 FROM decision_folders f JOIN note_decisions d ON d.prefix = f.alias "
                + "WHERE f.guid = $guid AND f.prefix = $prefix)");
        select.Parameters.AddWithValue("$guid", guid.ToString("D"));
        select.Parameters.AddWithValue("$prefix", prefix);
        return Convert.ToInt64(select.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) != 0;
    }

    // Every prefix the index has: of decision rows, aliases, the folders they stand for, numbers seen and the counter.
    internal static HashSet<string> KnownDecisionPrefixes(SqliteConnection connection, SqliteTransaction transaction)
    {
        HashSet<string> prefixes = new(StringComparer.Ordinal);
        using SqliteCommand select = Command(
            connection,
            transaction,
            "SELECT prefix FROM decision_folders UNION SELECT alias FROM decision_folders "
                + "UNION SELECT prefix FROM note_decisions WHERE prefix IS NOT NULL "
                + "UNION SELECT prefix FROM decision_numbers UNION SELECT prefix FROM decision_counter WHERE prefix IS NOT NULL");
        using SqliteDataReader reader = select.ExecuteReader();
        while (reader.Read())
        {
            prefixes.Add(reader.GetString(0));
        }

        return prefixes;
    }

    // The synced text of every plain note, one after the other.
    internal static IEnumerable<string> NoteBodies(SqliteConnection connection, SqliteTransaction transaction)
    {
        using SqliteCommand select = Command(connection, transaction, "SELECT body FROM note_text");
        using SqliteDataReader reader = select.ExecuteReader();
        while (reader.Read())
        {
            yield return reader.GetString(0);
        }
    }

    // The synced text of the plain note, or null when it has none (new, unreadable or over the cap).
    internal static string? NoteBody(SqliteConnection connection, SqliteTransaction transaction, string note)
    {
        using SqliteCommand select = Command(
            connection,
            transaction,
            "SELECT t.body FROM note_text_rows r JOIN note_text t ON t.rowid = r.row WHERE r.note = $note");
        select.Parameters.AddWithValue("$note", note);
        return select.ExecuteScalar() as string;
    }

    // A counter from before version 28 belongs to the folder's prefix. When the folder id differs from the one of the last
    // sync, every note with a numbered decision is read again: which markers are the folder's own depends on it.
    private static void NoteDecisionFolder(SqliteConnection connection, SqliteTransaction transaction, DecisionFolder folder)
    {
        Execute(connection, transaction, "UPDATE decision_counter SET prefix = $prefix WHERE prefix IS NULL", ("$prefix", folder.Prefix));
        string seen = string.Join(
            '|',
            folder.Guid.ToString("D"),
            string.Join(',', folder.Prefixes),
            string.Join(',', folder.Joined.Select(j => j.Guid.ToString("D") + j.Prefix)));
        if (DecisionState(connection, transaction, "folder") != seen)
        {
            Execute(
                connection,
                transaction,
                "UPDATE notes SET modified = NULL WHERE name IN (SELECT note FROM note_decisions WHERE prefix IS NOT NULL)");
            SetDecisionState(connection, transaction, "folder", seen);
        }
    }

    // Takes the numbers decision-numbers.json holds into decision_numbers whenever the file changed (its time and length),
    // so a new context.db knows them too. A file that can't be read is left for numbering to refuse.
    private void JoinDecisionNumberFile(SqliteConnection connection, SqliteTransaction transaction)
    {
        FileInfo info = new(DecisionNumberFile.PathIn(root));
        if (!info.Exists)
        {
            return;
        }

        string stamp = string.Create(
            System.Globalization.CultureInfo.InvariantCulture, $"{info.LastWriteTimeUtc.Ticks}|{info.Length}");
        if (DecisionState(connection, transaction, "numbers") == stamp)
        {
            return;
        }

        DecisionNumberFile? file;
        try
        {
            file = DecisionNumberFile.Read(root);
        }
        catch (DecisionFileException)
        {
            return;
        }

        foreach (int number in file?.Used ?? [])
        {
            AddSeenDecisionNumber(connection, transaction, file!.Prefix, number);
        }

        foreach ((string prefix, IReadOnlyCollection<int> numbers) in file?.Decided ?? new Dictionary<string, IReadOnlyCollection<int>>())
        {
            foreach (int number in numbers)
            {
                Execute(
                    connection,
                    transaction,
                    "INSERT INTO decision_numbers(prefix, number, decided) VALUES($prefix, $number, 1) "
                        + "ON CONFLICT(prefix, number) DO UPDATE SET decided = 1 WHERE decided = 0",
                    ("$prefix", prefix),
                    ("$number", number));
            }
        }

        SetDecisionState(connection, transaction, "numbers", stamp);
    }

    private static string? DecisionState(SqliteConnection connection, SqliteTransaction transaction, string key)
    {
        using SqliteCommand select = Command(connection, transaction, "SELECT value FROM decision_state WHERE key = $key");
        select.Parameters.AddWithValue("$key", key);
        return select.ExecuteScalar() as string;
    }

    private static void SetDecisionState(SqliteConnection connection, SqliteTransaction transaction, string key, string value) =>
        Execute(
            connection,
            transaction,
            "INSERT OR REPLACE INTO decision_state(key, value) VALUES($key, $value)",
            ("$key", key),
            ("$value", value));

    // Adds every number a note holds with an own prefix to decision_numbers, where it stays when the note goes, and marks
    // it decided once its owner's paragraph, or a copy with the same text, is a !d one. A !d with another text elsewhere
    // decides nothing: the next save gives it a number of its own. Both statements change nothing when nothing is new.
    private static void NoteDecisionNumbers(SqliteConnection connection, SqliteTransaction transaction, DecisionFolder folder)
    {
        foreach (string prefix in folder.Prefixes)
        {
            Execute(
                connection,
                transaction,
                "INSERT INTO decision_numbers(prefix, number) SELECT DISTINCT d.prefix, d.number FROM note_decisions d "
                    + "WHERE d.prefix = $prefix AND d.number IS NOT NULL AND NOT EXISTS (SELECT 1 FROM decision_numbers s "
                    + "WHERE s.prefix = d.prefix AND s.number = d.number)",
                ("$prefix", prefix));
            Execute(
                connection,
                transaction,
                "UPDATE decision_numbers SET decided = 1 WHERE prefix = $prefix AND decided = 0 AND EXISTS ("
                    + "SELECT 1 FROM note_decisions d WHERE d.prefix = decision_numbers.prefix "
                    + "AND d.number = decision_numbers.number AND d.open = 0 AND d.text = ("
                    + "SELECT e.text FROM decision_owners o JOIN note_decisions e ON e.note = o.note AND e.prefix = o.prefix "
                    + "AND e.number = o.number WHERE o.prefix = decision_numbers.prefix AND o.number = decision_numbers.number "
                    + "ORDER BY e.line LIMIT 1))",
                ("$prefix", prefix));
        }
    }

    /// <summary>
    /// After the app renamed or moved <paramref name="oldName"/> to <paramref name="newName"/>: its owner rows, and
    /// those of its subpages (<c>&lt;oldName&gt;/...</c>), name the new note. Compared ordinally, never with
    /// <c>LIKE</c>; both names reach SQL only as parameters.
    /// </summary>
    public void MoveDecisionOwners(string oldName, string newName)
    {
        if (string.Equals(oldName, newName, StringComparison.Ordinal))
        {
            return;
        }

        PrivateFile.CreateFolder(root);
        Run(connection =>
        {
            using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
            Execute(
                connection,
                transaction,
                "UPDATE decision_owners SET note = $new WHERE note = $old",
                ("$new", newName),
                ("$old", oldName));
            Execute(
                connection,
                transaction,
                "UPDATE decision_owners SET note = $new || substr(note, length($prefix)) "
                    + "WHERE length(note) > length($prefix) AND substr(note, 1, length($prefix)) = $prefix",
                ("$new", newName),
                ("$prefix", oldName + "/"));
            transaction.Commit();
            return 0;
        });
    }

    /// <summary>
    /// Every row of <c>note_todos</c> of a note with a stored time, unsorted (<see cref="NoteTodos.Merge"/> orders
    /// them). A row edited by hand out of range (line, a due that is no <c>yyyy-MM-dd</c> date) is skipped. The copies
    /// a meeting carry-over left in older occurrences are left out (<see cref="Context.NoteTodos.DropCarriedCopies"/>,
    /// with the <c>note_done_todos</c> rows of notes with a stored time). Each todo carries its
    /// <c>note_todo_children</c> rows in <c>seq</c> order (a row with a depth outside 1 to
    /// <see cref="NoteTodoParser.MaxChildDepth"/> is skipped).
    /// </summary>
    public IReadOnlyList<NoteTodo> NoteTodos() => Run(connection =>
    {
        Dictionary<(string Note, long Line), List<NoteTodoChild>> children = [];
        using (SqliteCommand childCommand = Command(
            connection,
            null,
            "SELECT c.note, c.line, c.depth, c.text FROM note_todo_children c "
                + "JOIN notes n ON n.name = c.note WHERE n.modified IS NOT NULL ORDER BY c.note, c.line, c.seq"))
        using (SqliteDataReader childReader = childCommand.ExecuteReader())
        {
            while (childReader.Read())
            {
                long depth = childReader.GetInt64(2);
                if (depth < 1 || depth > NoteTodoParser.MaxChildDepth)
                {
                    continue;
                }

                (string, long) key = (childReader.GetString(0), childReader.GetInt64(1));
                if (!children.TryGetValue(key, out List<NoteTodoChild>? list))
                {
                    list = [];
                    children[key] = list;
                }

                list.Add(new NoteTodoChild((int)depth, childReader.GetString(3)));
            }
        }

        List<NoteTodo> rows = [];
        using SqliteCommand command = Command(
            connection,
            null,
            "SELECT t.note, t.line, t.due, t.text, t.raw FROM note_todos t "
                + "JOIN notes n ON n.name = t.note WHERE n.modified IS NOT NULL");
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            long line = reader.GetInt64(1);
            if (line < 1 || line > int.MaxValue)
            {
                continue;
            }

            DateOnly? due = null;
            if (!reader.IsDBNull(2))
            {
                if (!DateOnly.TryParseExact(
                    reader.GetString(2),
                    DueFormat,
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None,
                    out DateOnly parsed))
                {
                    continue;
                }

                due = parsed;
            }

            string noteName = reader.GetString(0);
            children.TryGetValue((noteName, line), out List<NoteTodoChild>? childList);
            rows.Add(new NoteTodo(noteName, (int)line, reader.GetString(3), due, reader.GetString(4), childList));
        }

        List<(string Note, string Text)> done = [];
        using SqliteCommand doneCommand = Command(
            connection,
            null,
            "SELECT d.note, d.text FROM note_done_todos d "
                + "JOIN notes n ON n.name = d.note WHERE n.modified IS NOT NULL");
        using SqliteDataReader doneReader = doneCommand.ExecuteReader();
        while (doneReader.Read())
        {
            done.Add((doneReader.GetString(0), doneReader.GetString(1)));
        }

        return Context.NoteTodos.DropCarriedCopies(rows, done);
    });

    /// <summary>
    /// Every row of <c>note_topics</c> of a note with a stored time, unsorted (<see cref="MeetingTopics.For"/> picks and
    /// orders them). A row edited by hand with a line out of range is skipped.
    /// </summary>
    public IReadOnlyList<NoteTopic> Topics() => Run(connection =>
    {
        List<NoteTopic> rows = [];
        using SqliteCommand command = Command(
            connection,
            null,
            "SELECT t.note, t.line, t.person, t.text, t.raw FROM note_topics t "
                + "JOIN notes n ON n.name = t.note WHERE n.modified IS NOT NULL");
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            long line = reader.GetInt64(1);
            if (line < 1 || line > int.MaxValue)
            {
                continue;
            }

            rows.Add(new NoteTopic(
                reader.GetString(0), (int)line, reader.GetString(2), reader.GetString(3), reader.GetString(4)));
        }

        return (IReadOnlyList<NoteTopic>)rows;
    });

    /// <summary>
    /// Every row of <c>note_glossary</c> of a note with a stored time, unsorted (<see cref="GlossaryView"/> groups and
    /// orders them). A row edited by hand with a line out of range is skipped.
    /// </summary>
    public IReadOnlyList<IndexedGlossaryLine> Glossary() => Run(connection =>
    {
        List<IndexedGlossaryLine> rows = [];
        using SqliteCommand command = Command(
            connection,
            null,
            "SELECT g.note, g.line, g.term, g.term_key, g.meaning FROM note_glossary g "
                + "JOIN notes n ON n.name = g.note WHERE n.modified IS NOT NULL");
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            long line = reader.GetInt64(1);
            if (line < 0 || line > int.MaxValue)
            {
                continue;
            }

            rows.Add(new IndexedGlossaryLine(
                reader.GetString(0), (int)line, reader.GetString(2), reader.GetString(3), reader.GetString(4)));
        }

        return (IReadOnlyList<IndexedGlossaryLine>)rows;
    });

    /// <summary>
    /// Every row of <c>note_reviews</c> of a note with a stored time, unsorted (<see cref="NoteReviews.Due"/> picks and
    /// orders them). A row edited by hand out of range (line, a due that is no <c>yyyy-MM-dd</c> date) is skipped.
    /// </summary>
    public IReadOnlyList<NoteReview> Reviews() => Run(connection =>
    {
        List<NoteReview> rows = [];
        using SqliteCommand command = Command(
            connection,
            null,
            "SELECT r.note, r.line, r.due, r.raw FROM note_reviews r "
                + "JOIN notes n ON n.name = r.note WHERE n.modified IS NOT NULL");
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            long line = reader.GetInt64(1);
            if (line < 1 || line > int.MaxValue
                || !DateOnly.TryParseExact(
                    reader.GetString(2),
                    DueFormat,
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None,
                    out DateOnly due))
            {
                continue;
            }

            rows.Add(new NoteReview(reader.GetString(0), (int)line, due, reader.GetString(3)));
        }

        return (IReadOnlyList<NoteReview>)rows;
    });

    /// <summary>Every tag with the number of notes that have it, sorted by tag (ordinal).</summary>
    public IReadOnlyList<TagCount> Tags() => Run(connection =>
    {
        List<TagCount> tags = [];
        using SqliteCommand command = Command(connection, null, "SELECT tag, COUNT(*) FROM note_tags GROUP BY tag");
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            tags.Add(new TagCount(reader.GetString(0), reader.GetInt32(1)));
        }

        return tags.OrderBy(t => t.Tag, StringComparer.Ordinal).ToList();
    });

    /// <summary>
    /// Every <c>(note, tag)</c> row of <c>note_tags</c> in one <c>SELECT</c> (tags normalized, no <c>#</c>), sorted by
    /// note, then tag (ordinal). Used by the current view to match all appointments in memory.
    /// </summary>
    public IReadOnlyList<(string Note, string Tag)> NoteTags() => Run(connection =>
    {
        List<(string Note, string Tag)> rows = [];
        using SqliteCommand command = Command(connection, null, "SELECT note, tag FROM note_tags");
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add((reader.GetString(0), reader.GetString(1)));
        }

        return rows
            .OrderBy(r => r.Note, StringComparer.Ordinal)
            .ThenBy(r => r.Tag, StringComparer.Ordinal)
            .ToList();
    });

    /// <summary>
    /// The notes tagged <paramref name="tag"/>, sorted by name ignoring case. The tag is normalized
    /// first (<see cref="NormalizeTag"/>), so <c>#Work</c> finds <c>work</c>.
    /// </summary>
    public IReadOnlyList<string> NotesWithTag(string tag)
    {
        string wanted = NormalizeTag(tag);
        return Run(connection =>
        {
            List<string> names = [];
            using SqliteCommand command = Command(connection, null, "SELECT note FROM note_tags WHERE tag = $tag");
            command.Parameters.AddWithValue("$tag", wanted);
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                names.Add(reader.GetString(0));
            }

            return SortNames(names);
        });
    }

    /// <summary>
    /// The notes that mention the work item <c>#<paramref name="item"/></c> (<see cref="WorkItemParser"/>), sorted by
    /// name ignoring case, then ordinal. Never the item's own page (<see cref="WorkItems.ItemOf"/>).
    /// </summary>
    public IReadOnlyList<string> NotesWithItem(int item) => Run(connection =>
    {
        List<string> names = [];
        using SqliteCommand command = Command(connection, null, "SELECT note FROM note_items WHERE item = $item");
        command.Parameters.AddWithValue("$item", item);
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            string note = reader.GetString(0);
            if (WorkItems.ItemOf(note) != item)
            {
                names.Add(note);
            }
        }

        return (IReadOnlyList<string>)SortNames(names);
    });

    /// <summary>
    /// The stored mention spellings (<c>@[...]</c>) of each of <paramref name="notes"/>, as <c>(note, spelling)</c> rows
    /// in no order.
    /// </summary>
    public IReadOnlyList<(string Note, string Spelling)> MentionsIn(IReadOnlyCollection<string> notes) => Run(connection =>
    {
        HashSet<string> wanted = new(notes, StringComparer.Ordinal);
        List<(string Note, string Spelling)> found = [];
        using SqliteCommand command = Command(connection, null, "SELECT note, spelling FROM note_people");
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            string note = reader.GetString(0);
            if (wanted.Contains(note))
            {
                found.Add((note, reader.GetString(1)));
            }
        }

        return (IReadOnlyList<(string Note, string Spelling)>)found;
    });

    /// <summary>
    /// The notes with the attribute <paramref name="key"/><c>::</c> <paramref name="value"/>, matched by the key as
    /// given (already normalized with <see cref="AttributeParser.NormalizeKey"/>) and by
    /// <see cref="AttributeParser.ValueKey"/> of the value, so <c>ACME</c> finds <c>[[ACME]]</c>. Each note once, sorted
    /// by name ignoring case, then ordinal.
    /// </summary>
    public IReadOnlyList<string> NotesWithAttribute(string key, string value)
    {
        string valueKey = AttributeParser.ValueKey(value);
        return Run(connection =>
        {
            List<string> names = [];
            using SqliteCommand command = Command(
                connection,
                null,
                "SELECT DISTINCT note FROM note_attributes WHERE key = $key AND value_key = $valueKey");
            command.Parameters.AddWithValue("$key", key);
            command.Parameters.AddWithValue("$valueKey", valueKey);
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                names.Add(reader.GetString(0));
            }

            return SortNames(names);
        });
    }

    /// <summary>
    /// The indexed notes that have no attribute with the key <paramref name="key"/> (normalized), sorted by name
    /// ignoring case, then ordinal. A note that couldn't be read has no attributes, so it is among them.
    /// </summary>
    public IReadOnlyList<string> NotesWithoutAttribute(string key) => Run(connection =>
    {
        List<string> names = [];
        using SqliteCommand command = Command(
            connection,
            null,
            "SELECT name FROM notes WHERE name NOT IN (SELECT note FROM note_attributes WHERE key = $key)");
        command.Parameters.AddWithValue("$key", key);
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            names.Add(reader.GetString(0));
        }

        return (IReadOnlyList<string>)SortNames(names);
    });

    /// <summary>
    /// Every stored attribute with the key <paramref name="key"/> (already normalized with
    /// <see cref="AttributeParser.NormalizeKey"/>) as <c>(Note, Value)</c> rows, the value spelled as stored (raw),
    /// ordered by note (ordinal), then line order (<c>rowid</c>). A key nobody uses gives an empty list.
    /// </summary>
    public IReadOnlyList<(string Note, string Value)> AttributeValues(string key) => Run(connection =>
    {
        List<(string Note, string Value)> rows = [];
        using SqliteCommand command = Command(
            connection,
            null,
            "SELECT note, value FROM note_attributes WHERE key = $key ORDER BY rowid");
        command.Parameters.AddWithValue("$key", key);
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add((reader.GetString(0), reader.GetString(1)));
        }

        // A stable sort by note (ordinal, the same on every OS) keeps each note's rows in line order.
        return (IReadOnlyList<(string Note, string Value)>)rows.OrderBy(r => r.Note, StringComparer.Ordinal).ToList();
    });

    /// <summary>
    /// The indexed note called <paramref name="name"/> (trimmed): an exact match first, then one ignoring
    /// case. <c>null</c> if there is none.
    /// </summary>
    public string? FindNote(string name, bool storedName = false)
    {
        return Run(connection => new NameLookup(NoteNames(connection)).Match(storedName ? name : name.Trim(), exactOnly: storedName));
    }

    /// <summary>
    /// Every other note linked to <paramref name="noteName"/> (matched like <see cref="FindNote"/>): notes
    /// that share at least one tag with it (shared tags sorted), notes it links to with <c>[[...]]</c>, and
    /// notes that link to it. Each note appears once, sorted by name ignoring case, then ordinal. A link
    /// target resolves like <c>/open</c> (<see cref="NameLookup.Resolve"/>); one that names no note gives a
    /// <see cref="NoteLink.Missing"/> row with the target as written. A note never links to itself. An
    /// unknown note has no links.
    /// </summary>
    public IReadOnlyList<NoteLink> Links(string noteName, bool storedName = false) => Run(connection =>
    {
        NameLookup names = new NameLookup(NoteNames(connection));
        string? note = names.Match(storedName ? noteName : noteName.Trim(), exactOnly: storedName);
        if (note is null)
        {
            return (IReadOnlyList<NoteLink>)[];
        }

        Dictionary<string, List<string>> shared = new(StringComparer.Ordinal);
        using (SqliteCommand command = Command(
            connection,
            null,
            "SELECT other.note, other.tag FROM note_tags AS mine "
                + "JOIN note_tags AS other ON other.tag = mine.tag AND other.note <> mine.note "
                + "WHERE mine.note = $note"))
        {
            command.Parameters.AddWithValue("$note", note);
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                string other = reader.GetString(0);
                if (!shared.TryGetValue(other, out List<string>? tags))
                {
                    tags = [];
                    shared[other] = tags;
                }

                tags.Add(reader.GetString(1));
            }
        }

        Dictionary<string, NoteLinkDirection> directions = new(StringComparer.Ordinal);
        Dictionary<string, string> missing = new(StringComparer.OrdinalIgnoreCase);
        // Sorted, so of two spellings of one missing note ("Gamma#A", "gamma") the first stored is the one shown.
        // Only the rows that concern the note (LinksSql): its own, and those whose whole target or note part is its name
        // or its name + ".md" ignoring case, which are exactly the targets NameLookup.ResolveLink could resolve to it.
        string key = note.ToUpperInvariant();
        using (SqliteCommand command = Command(connection, null, LinksSql))
        {
            command.Parameters.AddWithValue("$note", note);
            command.Parameters.AddWithValue("$k", key);
            command.Parameters.AddWithValue("$kmd", key + ".MD");
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                string from = reader.GetString(0);
                string target = reader.GetString(1);
                string? to = names.ResolveLink(target)?.Note;
                if (string.Equals(from, note, StringComparison.Ordinal))
                {
                    if (to is null)
                    {
                        // One row per missing note, shown by its note part: "Gamma", "gamma.md" and "Gamma#A" are one
                        // note. "[[#Intro]]" names no note at all, so it gives no row.
                        string part = NoteLinkParser.Split(target).Note;
                        if (part.Length > 0)
                        {
                            missing.TryAdd(StripMd(part), part);
                        }
                    }
                    else if (!string.Equals(to, note, StringComparison.Ordinal))
                    {
                        AddDirection(directions, to, NoteLinkDirection.To);
                    }
                }
                else if (string.Equals(to, note, StringComparison.Ordinal))
                {
                    AddDirection(directions, from, NoteLinkDirection.From);
                }
            }
        }

        Dictionary<string, NoteLink> rows = new(StringComparer.Ordinal);
        foreach (string other in shared.Keys.Concat(directions.Keys))
        {
            if (rows.ContainsKey(other))
            {
                continue;
            }

            IReadOnlyList<string> tags = shared.TryGetValue(other, out List<string>? found)
                ? found.Distinct().OrderBy(t => t, StringComparer.Ordinal).ToList()
                : [];
            NoteLinkDirection direction = directions.GetValueOrDefault(other, NoteLinkDirection.None);
            rows[other] = new NoteLink(other, tags, direction, missing: false);
        }

        foreach (string target in missing.Values)
        {
            rows.TryAdd(target, new NoteLink(target, [], NoteLinkDirection.To, missing: true));
        }

        return SortNames(rows.Keys).Select(n => rows[n]).ToList();
    });

    /// <summary>
    /// Every person mentioned with <c>@[Name]</c> in a note other than their own page, once, with the number of such
    /// notes, sorted by the shown name ignoring case, then ordinal. A mention is resolved by <see cref="Aliases"/>, so a
    /// note that mentions <c>@[Anna]</c> and <c>@[Anna Schmidt]</c> counts once under <c>Anna Schmidt</c>; an unresolved
    /// name is its own entry. The shown name is the title of the person's page (<see cref="Context.People.PersonOf"/>)
    /// when it exists, else the ordinal-first spelling among the mentions.
    /// </summary>
    public IReadOnlyList<PersonCount> People() => Run(connection =>
    {
        Dictionary<string, string> pages = PersonPages(connection);
        PersonAliases aliases = BuildAliases(connection);
        Dictionary<string, (HashSet<string> Notes, string Spelling)> people = new(StringComparer.Ordinal);
        using (SqliteCommand command = Command(connection, null, "SELECT note, person, spelling FROM note_people"))
        using (SqliteDataReader reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                string note = reader.GetString(0);
                string spelling = reader.GetString(2);
                string person = aliases.PersonKey(reader.GetString(1));
                if (IsOwnPage(note, person))
                {
                    continue;
                }

                if (people.TryGetValue(person, out (HashSet<string> Notes, string Spelling) known))
                {
                    known.Notes.Add(note);
                    if (string.CompareOrdinal(spelling, known.Spelling) < 0)
                    {
                        people[person] = (known.Notes, spelling);
                    }
                }
                else
                {
                    people[person] = (new HashSet<string>(StringComparer.Ordinal) { note }, spelling);
                }
            }
        }

        return (IReadOnlyList<PersonCount>)people
            .Select(p => new PersonCount(pages.GetValueOrDefault(p.Key, p.Value.Spelling), p.Value.Notes.Count))
            .OrderBy(p => p.Person, StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p.Person, StringComparer.Ordinal)
            .ToList();
    });

    /// <summary>
    /// The notes that mention <paramref name="person"/> with <c>@[...]</c>, matched by <see cref="PersonParser.Key"/>
    /// of the trimmed name with whitespace runs collapsed (so <c>anna schmidt</c> finds <c>@[ANNA  schmidt]</c>) after
    /// resolving both the name and each mention through <see cref="Aliases"/> (so <c>AS</c> and <c>Anna Schmidt</c>
    /// both find <c>@[AS]</c>), sorted by name ignoring case, then ordinal. Never the person's own page.
    /// </summary>
    public IReadOnlyList<string> NotesMentioning(string person) => Run(connection =>
    {
        PersonAliases aliases = BuildAliases(connection);
        string key = aliases.PersonKey(person);
        HashSet<string> names = new(StringComparer.Ordinal);
        foreach ((string note, string _) in MentionsOf(connection, aliases, key))
        {
            names.Add(note);
        }

        return (IReadOnlyList<string>)SortNames(names);
    });

    /// <summary>
    /// The name shown for <paramref name="person"/> (resolved and matched like <see cref="NotesMentioning"/>): the
    /// title of their page when it exists, else the ordinal-first spelling among the mentions in other notes, else
    /// <c>null</c>.
    /// </summary>
    public string? PersonName(string person) => Run(connection =>
    {
        PersonAliases aliases = BuildAliases(connection);
        string key = aliases.PersonKey(person);
        if (PersonPages(connection).TryGetValue(key, out string? title))
        {
            return title;
        }

        string? first = null;
        foreach ((string _, string spelling) in MentionsOf(connection, aliases, key))
        {
            if (first is null || string.CompareOrdinal(spelling, first) < 0)
            {
                first = spelling;
            }
        }

        return first;
    });

    /// <summary>
    /// The alias rule (<see cref="PersonAliases"/>) as indexed: the person pages among the indexed notes and the
    /// <c>aliases::</c> values stored for them. Re-read on every call, so an alias change counts after the next
    /// <see cref="Sync"/>.
    /// </summary>
    public PersonAliases Aliases() => Run(BuildAliases);

    // The (note, spelling) of every mention whose resolved key is the person key, never on the person's own page.
    private static List<(string Note, string Spelling)> MentionsOf(SqliteConnection connection, PersonAliases aliases, string key)
    {
        List<(string Note, string Spelling)> found = [];
        using SqliteCommand command = Command(connection, null, "SELECT note, person, spelling FROM note_people");
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            string note = reader.GetString(0);
            if (string.Equals(aliases.PersonKey(reader.GetString(1)), key, StringComparison.Ordinal) && !IsOwnPage(note, key))
            {
                found.Add((note, reader.GetString(2)));
            }
        }

        return found;
    }

    // The alias rule from the indexed person pages, in full-name order (ordinal), with their stored aliases:: values
    // in the order they were parsed.
    private static PersonAliases BuildAliases(SqliteConnection connection)
    {
        Dictionary<string, List<PageAttribute>> values = new(StringComparer.Ordinal);
        using (SqliteCommand command = Command(
            connection,
            null,
            "SELECT note, value FROM note_attributes WHERE key = $key ORDER BY rowid"))
        {
            command.Parameters.AddWithValue("$key", PersonAliases.AttributeKey);
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                string note = reader.GetString(0);
                if (Context.People.PersonOf(note) is null)
                {
                    continue;
                }

                if (!values.TryGetValue(note, out List<PageAttribute>? list))
                {
                    list = [];
                    values[note] = list;
                }

                list.Add(new PageAttribute(PersonAliases.AttributeKey, reader.GetString(1)));
            }
        }

        List<(string Title, IReadOnlyList<string> Aliases)> pages = [];
        foreach (string name in NoteNames(connection).Order(StringComparer.Ordinal))
        {
            if (Context.People.PersonOf(name) is { } title)
            {
                pages.Add((title, values.TryGetValue(name, out List<PageAttribute>? found) ? PersonAliases.Parse(found, title) : []));
            }
        }

        return new PersonAliases(pages);
    }

    // The person pages in the index by key: the title of each note directly under the top-level people note. With two
    // pages of one key (People/anna and people/Anna) the ordinal-first full name wins.
    private static Dictionary<string, string> PersonPages(SqliteConnection connection)
    {
        Dictionary<string, string> pages = new(StringComparer.Ordinal);
        foreach (string name in NoteNames(connection).Order(StringComparer.Ordinal))
        {
            if (Context.People.PersonOf(name) is { } title)
            {
                pages.TryAdd(PersonParser.Key(title), title);
            }
        }

        return pages;
    }

    private static bool IsOwnPage(string note, string key) =>
        Context.People.PersonOf(note) is { } title && string.Equals(PersonParser.Key(title), key, StringComparison.Ordinal);

    // The stored lookup key of a link target or its note part: upper-cased invariant, NULL when empty.
    private static string? LinkKey(string text) => text.Length == 0 ? null : text.ToUpperInvariant();

    // Deletes the note's note_text row by its rowid (from note_text_rows), so the FTS table is never scanned by note.
    // The row goes only if it still names the note; the mapping goes either way.
    private static void DeleteText(SqliteConnection connection, SqliteTransaction transaction, string note)
    {
        object? row;
        using (SqliteCommand select = Command(connection, transaction, "SELECT row FROM note_text_rows WHERE note = $note"))
        {
            select.Parameters.AddWithValue("$note", note);
            row = select.ExecuteScalar();
        }

        if (row is long rowid)
        {
            Execute(
                connection,
                transaction,
                "DELETE FROM note_text WHERE rowid = $row AND note = $note",
                ("$row", rowid),
                ("$note", note));
            Execute(connection, transaction, "DELETE FROM note_text_rows WHERE note = $note", ("$note", note));
        }
    }

    // Once per sync, before the notes are read: a note_text row that is not its note's mapped row (none, or a
    // mapping to another row) goes by rowid, and so does a mapping whose row is gone or names another note. An older
    // version writing the same context.db leaves such rows. The notes they belonged to lose their stored time, so
    // this sync re-parses those still there and writes their text and mapping again.
    private static void RepairText(SqliteConnection connection, SqliteTransaction transaction)
    {
        List<(long Row, string Note)> extra = [];
        using (SqliteCommand select = Command(
            connection,
            transaction,
            "SELECT t.rowid, t.note FROM note_text t WHERE NOT EXISTS "
                + "(SELECT 1 FROM note_text_rows r WHERE r.note = t.note AND r.row = t.rowid)"))
        using (SqliteDataReader reader = select.ExecuteReader())
        {
            while (reader.Read())
            {
                extra.Add((reader.GetInt64(0), reader.GetString(1)));
            }
        }

        List<string> stale = [];
        using (SqliteCommand select = Command(
            connection,
            transaction,
            "SELECT r.note FROM note_text_rows r WHERE NOT EXISTS "
                + "(SELECT 1 FROM note_text t WHERE t.rowid = r.row AND t.note = r.note)"))
        using (SqliteDataReader reader = select.ExecuteReader())
        {
            while (reader.Read())
            {
                stale.Add(reader.GetString(0));
            }
        }

        foreach ((long row, _) in extra)
        {
            Execute(connection, transaction, "DELETE FROM note_text WHERE rowid = $row", ("$row", row));
        }

        foreach (string note in stale)
        {
            Execute(connection, transaction, "DELETE FROM note_text_rows WHERE note = $note", ("$note", note));
        }

        foreach (string note in extra.Select(e => e.Note).Concat(stale).Distinct(StringComparer.Ordinal))
        {
            Execute(connection, transaction, "UPDATE notes SET modified = NULL WHERE name = $note", ("$note", note));
        }
    }

    // The note_text rows of notes whose note row is missing (edited by hand) go by rowid, through note_text_rows,
    // only while the row still names that note.
    private static void PruneOrphanText(SqliteConnection connection, SqliteTransaction transaction)
    {
        List<(long Row, string Note)> rows = [];
        using (SqliteCommand select = Command(
            connection, transaction, "SELECT row, note FROM note_text_rows WHERE note NOT IN (SELECT name FROM notes)"))
        using (SqliteDataReader reader = select.ExecuteReader())
        {
            while (reader.Read())
            {
                rows.Add((reader.GetInt64(0), reader.GetString(1)));
            }
        }

        foreach ((long row, string note) in rows)
        {
            Execute(
                connection,
                transaction,
                "DELETE FROM note_text WHERE rowid = $row AND note = $note",
                ("$row", row),
                ("$note", note));
        }

        if (rows.Count > 0)
        {
            Execute(connection, transaction, "DELETE FROM note_text_rows WHERE note NOT IN (SELECT name FROM notes)");
        }
    }

    private static string StripMd(string target) =>
        target.EndsWith(".md", StringComparison.OrdinalIgnoreCase) && target.Length > 3 ? target[..^3] : target;

    private static void AddDirection(Dictionary<string, NoteLinkDirection> directions, string other, NoteLinkDirection add)
    {
        NoteLinkDirection now = directions.GetValueOrDefault(other, NoteLinkDirection.None);
        directions[other] = now == NoteLinkDirection.None || now == add ? add : NoteLinkDirection.Both;
    }

    private static List<string> NoteNames(SqliteConnection connection)
    {
        List<string> all = [];
        using SqliteCommand command = Command(connection, null, "SELECT name FROM notes");
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            all.Add(reader.GetString(0));
        }

        return all;
    }

    /// <summary>
    /// Trims <paramref name="tag"/>, removes one leading <c>#</c> and one surrounding <c>[</c>...<c>]</c>
    /// pair, turns each whitespace run into one space and lower-cases it (invariant), so
    /// <c>#[Project  Alpha]</c> gives <c>project alpha</c>.
    /// </summary>
    public static string NormalizeTag(string tag)
    {
        string trimmed = tag.Trim();
        if (trimmed.StartsWith('#'))
        {
            trimmed = trimmed[1..];
        }

        if (trimmed.Length >= 2 && trimmed.StartsWith('[') && trimmed.EndsWith(']'))
        {
            trimmed = trimmed[1..^1];
        }

        return TagParser.CollapseWhitespace(trimmed).ToLowerInvariant();
    }

    private static List<string> SortNames(IEnumerable<string> names) =>
        names
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ThenBy(n => n, StringComparer.Ordinal)
            .ToList();

    // Turns on FTS5's secure-delete for note_text (stored in the table, so set once): a deleted or rewritten note's
    // text is then removed from the index pages instead of only being marked deleted. Checked first, so a sync with
    // nothing to do writes nothing.
    private static void EnsureSecureDelete(SqliteConnection connection, SqliteTransaction transaction)
    {
        using (SqliteCommand check = Command(connection, transaction, "SELECT v FROM note_text_config WHERE k = 'secure-delete'"))
        {
            object? value = check.ExecuteScalar();
            if (value is long on && on == 1)
            {
                return;
            }
        }

        Execute(connection, transaction, "INSERT INTO note_text(note_text, rank) VALUES('secure-delete', 1)");
    }

    // Opens the database, creates the tables if needed and runs the work. Any SQLite error becomes a
    // TagIndexException. The file is never deleted or replaced.
    private T Run<T>(Func<SqliteConnection, T> work)
    {
        Interlocked.Increment(ref reads);
        string connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = FilePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
            // Microsoft.Data.Sqlite retries a busy statement until this many seconds have passed.
            DefaultTimeout = (int)Math.Max(1, Math.Ceiling(busyTimeout.TotalSeconds)),
        }.ToString();

        PreparePrivateFile();
        try
        {
            using SqliteConnection connection = new SqliteConnection(connectionString);
            connection.Open();
            // A constant number, not user input: PRAGMA takes no parameters.
            Execute(
                connection,
                null,
                "PRAGMA busy_timeout = "
                    + ((long)busyTimeout.TotalMilliseconds).ToString(System.Globalization.CultureInfo.InvariantCulture));
            // Freed pages are zeroed, so the text of a deleted note (one just marked sensitive) doesn't linger in the file.
            Execute(connection, null, "PRAGMA secure_delete = ON");
            Execute(connection, null, Schema);
            EnsureLinkColumn(connection, "heading");
            EnsureLinkColumn(connection, "whole_key");
            EnsureLinkColumn(connection, "part_key");
            EnsureDecisionColumns(connection);
            Execute(
                connection,
                null,
                "CREATE INDEX IF NOT EXISTS note_links_whole_key ON note_links(whole_key); "
                    + "CREATE INDEX IF NOT EXISTS note_links_part_key ON note_links(part_key); "
                    + "CREATE INDEX IF NOT EXISTS note_decisions_number ON note_decisions(number); "
                    + "CREATE INDEX IF NOT EXISTS note_decisions_key ON note_decisions(prefix, number);");
            return work(connection);
        }
        catch (SqliteException ex)
        {
            throw new TagIndexException($"Can't read {FileName}.", ex);
        }
    }

    // Job 274: before SQLite opens it, context.db is an owner-only (0600 off Windows) file, so its journal, which SQLite
    // gives the database's mode, is too. A missing file is created empty (SQLite takes an empty file as a new database)
    // when the root exists; a missing root is left to SQLite as before. An existing file with any group or other bits
    // is set to 0600 (best effort: a file system that can't change modes still opens).
    private void PreparePrivateFile()
    {
        if (!Directory.Exists(root))
        {
            return;
        }

        try
        {
            using (PrivateFile.OpenNew(FilePath))
            {
            }
        }
        catch (IOException) when (File.Exists(FilePath) || Directory.Exists(FilePath))
        {
            // Already there (or made by another process meanwhile).
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new TagIndexException($"Can't read {FileName}.", ex);
        }

        try
        {
            PrivateFile.Tighten(FilePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Left as it is; the database still opens. Its journal then takes the same loose mode, which exposes
            // nothing the readable database doesn't already.
        }
    }

    // A database from before ParserVersion 10 has note_links without the heading column, one from before 14 without
    // whole_key and part_key: add the column (NULL until the next Sync re-parses every note). Another process may add it
    // at the same time; then its column is the one kept. The column name is one of three constants, never user input.
    private static void EnsureLinkColumn(SqliteConnection connection, string column)
    {
        if (column is not ("heading" or "whole_key" or "part_key"))
        {
            throw new ArgumentException("Not a note_links column: " + column, nameof(column));
        }

        if (LinksHaveColumn(connection, column))
        {
            return;
        }

        try
        {
            Execute(connection, null, $"ALTER TABLE note_links ADD COLUMN {column} TEXT");
        }
        catch (SqliteException) when (LinksHaveColumn(connection, column))
        {
            // Added by another process meanwhile.
        }
    }

    private static bool LinksHaveColumn(SqliteConnection connection, string column) =>
        HasColumn(connection, "note_links", column);

    // The seventh column tells whether the row is an open question: a number once saved as decided stays decided, also
    // when another program wrote ?d on it (job 1110).
    private const string DecisionSelect =
        "SELECT d.note, d.line, d.number, d.text, n.modified, d.prefix, "
            + "d.open = 1 AND NOT EXISTS (SELECT 1 FROM decision_numbers s WHERE s.prefix = d.prefix AND s.number = d.number "
            + "AND s.decided = 1), d.options FROM note_decisions d JOIN notes n ON n.name = d.note";

    // A row is in the log when it is unnumbered, or its note owns the key and it is that note's first row with it.
    private const string OwnedDecision =
        "(d.number IS NULL OR (EXISTS (SELECT 1 FROM decision_owners o WHERE o.prefix = d.prefix AND o.number = d.number "
            + "AND o.note = d.note) AND d.line = (SELECT MIN(e.line) FROM note_decisions e WHERE e.note = d.note "
            + "AND e.prefix = d.prefix AND e.number = d.number)))";

    private static List<IndexedDecision> ReadDecisions(SqliteCommand command)
    {
        List<IndexedDecision> rows = [];
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            // A line, number, prefix or time edited by hand out of range is skipped, like a note that couldn't be read.
            long line = reader.GetInt64(1);
            long? number = reader.IsDBNull(2) ? null : reader.GetInt64(2);
            long ticks = reader.GetInt64(4);
            string? prefix = reader.IsDBNull(5) ? null : reader.GetString(5);
            if (line < 1 || line > int.MaxValue || ticks < DateTime.MinValue.Ticks || ticks > DateTime.MaxValue.Ticks
                || number is < 1 or > DecisionParser.MaxNumber || (number is null) != (prefix is null)
                || (prefix is not null && !DecisionFolder.IsPrefix(prefix)))
            {
                continue;
            }

            rows.Add(new IndexedDecision(
                reader.GetString(0), (int)line, prefix, (int?)number, reader.GetString(3), new DateTime(ticks, DateTimeKind.Utc))
            {
                Open = reader.GetInt64(6) != 0,
                Options = reader.GetInt64(6) != 0 && !reader.IsDBNull(7)
                    ? DecisionOptions.FromJson(reader.GetString(7))
                    : DecisionOptions.None,
            });
        }

        return rows;
    }

    // The decisions with their copies: for each numbered one, every other readable row with its key and its text, in
    // note and line order (job 349).
    private static List<IndexedDecision> WithPlaces(SqliteConnection connection, List<IndexedDecision> decisions)
    {
        if (!decisions.Any(d => d.Number is not null))
        {
            return decisions;
        }

        Dictionary<(string Prefix, long Number, string Text), List<(string Note, int Line)>> rows = [];
        using (SqliteCommand command = Command(
            connection,
            null,
            "SELECT d.prefix, d.number, d.text, d.note, d.line FROM note_decisions d JOIN notes n ON n.name = d.note "
                + "WHERE n.modified IS NOT NULL AND d.number IS NOT NULL AND d.prefix IS NOT NULL "
                + "AND EXISTS (SELECT 1 FROM note_decisions e WHERE e.prefix = d.prefix AND e.number = d.number "
                + "AND (e.note <> d.note OR e.line <> d.line))"))
        using (SqliteDataReader reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                long line = reader.GetInt64(4);
                if (line < 1 || line > int.MaxValue)
                {
                    continue;
                }

                (string, long, string) key = (reader.GetString(0), reader.GetInt64(1), reader.GetString(2));
                if (!rows.TryGetValue(key, out List<(string Note, int Line)>? places))
                {
                    places = [];
                    rows[key] = places;
                }

                places.Add((reader.GetString(3), (int)line));
            }
        }

        List<IndexedDecision> found = new(decisions.Count);
        foreach (IndexedDecision decision in decisions)
        {
            if (decision is { Prefix: string prefix, Number: int number }
                && rows.TryGetValue((prefix, number, decision.Text), out List<(string Note, int Line)>? places))
            {
                List<(string Note, int Line)> others = places
                    .Where(p => !(p.Note == decision.Note && p.Line == decision.Line))
                    .OrderBy(p => p.Note, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(p => p.Note, StringComparer.Ordinal)
                    .ThenBy(p => p.Line)
                    .ToList();
                found.Add(others.Count == 0 ? decision : decision with { Places = others });
            }
            else
            {
                found.Add(decision);
            }
        }

        return found;
    }

    // Job 349: the alias of the foreign folder guid whose notes use the own prefix shared: the stored one, or a new random
    // one (4 alphabet chars, unlike the own prefixes and every stored prefix and alias), stored once.
    private string DecisionAlias(
        SqliteConnection connection, SqliteTransaction transaction, Guid guid, string shared, DecisionFolder folder)
    {
        string key = guid.ToString("D");
        using (SqliteCommand select = Command(connection, transaction, "SELECT alias FROM decision_folders WHERE guid = $guid AND prefix = $prefix"))
        {
            select.Parameters.AddWithValue("$guid", key);
            select.Parameters.AddWithValue("$prefix", shared);
            if (select.ExecuteScalar() is string stored && DecisionFolder.IsPrefix(stored))
            {
                return stored;
            }
        }

        HashSet<string> taken = new(folder.Prefixes, StringComparer.Ordinal);
        using (SqliteCommand select = Command(
            connection,
            transaction,
            "SELECT prefix FROM decision_folders UNION SELECT alias FROM decision_folders "
                + "UNION SELECT DISTINCT prefix FROM note_decisions WHERE prefix IS NOT NULL"))
        using (SqliteDataReader reader = select.ExecuteReader())
        {
            while (reader.Read())
            {
                taken.Add(reader.GetString(0));
            }
        }

        string alias;
        int tries = 0;
        do
        {
            alias = DecisionFolder.NewPrefix(AliasRandom);
            if (++tries > 10_000)
            {
                throw new TagIndexException($"Can't find a free decision prefix in {FileName}.");
            }
        }
        while (taken.Contains(alias));

        Execute(
            connection,
            transaction,
            "INSERT OR REPLACE INTO decision_folders(guid, prefix, alias, warned) VALUES($guid, $prefix, $alias, 0)",
            ("$guid", key),
            ("$prefix", shared),
            ("$alias", alias));
        return alias;
    }

    // Owner rows of notes that are gone, or that are readable and no longer hold the key, go; then each key
    // (prefix, number) without an owner goes to the note holding it with the oldest last-write time, then the lower name
    // ignoring case, then ordinal (jobs 343, 349). An unreadable or oversized owner (no stored time) keeps its keys.
    private static void AssignDecisionOwners(SqliteConnection connection, SqliteTransaction transaction)
    {
        Execute(connection, transaction, "DELETE FROM decision_owners WHERE note NOT IN (SELECT name FROM notes)");
        Execute(
            connection,
            transaction,
            "DELETE FROM decision_owners WHERE note IN (SELECT name FROM notes WHERE modified IS NOT NULL) "
                + "AND NOT EXISTS (SELECT 1 FROM note_decisions d WHERE d.note = decision_owners.note "
                + "AND d.prefix = decision_owners.prefix AND d.number = decision_owners.number)");
        List<(string Prefix, long Number, string Note, long Modified)> holders = [];
        using (SqliteCommand select = Command(
            connection,
            transaction,
            "SELECT DISTINCT d.prefix, d.number, d.note, n.modified FROM note_decisions d JOIN notes n ON n.name = d.note "
                + "WHERE d.number IS NOT NULL AND d.prefix IS NOT NULL AND n.modified IS NOT NULL "
                + "AND NOT EXISTS (SELECT 1 FROM decision_owners o WHERE o.prefix = d.prefix AND o.number = d.number)"))
        using (SqliteDataReader reader = select.ExecuteReader())
        {
            while (reader.Read())
            {
                holders.Add((reader.GetString(0), reader.GetInt64(1), reader.GetString(2), reader.GetInt64(3)));
            }
        }

        foreach (IGrouping<(string, long), (string Prefix, long Number, string Note, long Modified)> group
            in holders.GroupBy(h => (h.Prefix, h.Number)))
        {
            (string Prefix, long Number, string Note, long Modified) owner = group
                .OrderBy(h => h.Modified)
                .ThenBy(h => h.Note, StringComparer.OrdinalIgnoreCase)
                .ThenBy(h => h.Note, StringComparer.Ordinal)
                .First();
            Execute(
                connection,
                transaction,
                "INSERT INTO decision_owners(prefix, number, note) VALUES($prefix, $number, $note)",
                ("$prefix", owner.Prefix),
                ("$number", owner.Number),
                ("$note", owner.Note));
        }
    }

    // A database from before ParserVersion 17 has note_decisions without the number column, and one from before 18
    // without the prefix column: add them (NULL until the next Sync re-parses every note). A decision_owners table of
    // job 343 (keyed by number alone) is dropped and made again; the next Sync gives every key its owner. Before 28,
    // note_decisions has no open and options columns, decision_counter no prefix and decision_folders the folder GUID as
    // its whole key: that table is made again with its rows, so the aliases stay. Another process may do the same at the
    // same time; then its change is the one kept.
    private static void EnsureDecisionColumns(SqliteConnection connection)
    {
        foreach ((string table, string column, string type) in new[]
        {
            ("note_decisions", "number", "INTEGER"),
            ("note_decisions", "prefix", "TEXT"),
            ("note_decisions", "open", "INTEGER NOT NULL DEFAULT 0"),
            ("note_decisions", "options", "TEXT"),
            ("decision_counter", "prefix", "TEXT"),
        })
        {
            if (HasColumn(connection, table, column))
            {
                continue;
            }

            try
            {
                // Constants, never user input: a table or column name can't be a parameter.
                Execute(connection, null, $"ALTER TABLE {table} ADD COLUMN {column} {type}");
            }
            catch (SqliteException) when (HasColumn(connection, table, column))
            {
                // Added by another process meanwhile.
            }
        }

        if (!HasColumn(connection, "decision_owners", "prefix"))
        {
            try
            {
                using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
                if (!HasColumn(connection, "decision_owners", "prefix", transaction))
                {
                    Execute(connection, transaction, "DROP TABLE decision_owners");
                    Execute(connection, transaction, Schema);
                }

                transaction.Commit();
            }
            catch (SqliteException) when (HasColumn(connection, "decision_owners", "prefix"))
            {
                // Made again by another process meanwhile.
            }
        }

        if (!FoldersKeyedByPrefix(connection, null))
        {
            using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
            if (!FoldersKeyedByPrefix(connection, transaction))
            {
                Execute(connection, transaction, "ALTER TABLE decision_folders RENAME TO decision_folders_old");
                Execute(connection, transaction, Schema);
                Execute(
                    connection,
                    transaction,
                    "INSERT INTO decision_folders(guid, prefix, alias, warned) "
                        + "SELECT guid, prefix, alias, warned FROM decision_folders_old ORDER BY rowid");
                Execute(connection, transaction, "DROP TABLE decision_folders_old");
            }

            transaction.Commit();
        }
    }

    private static bool FoldersKeyedByPrefix(SqliteConnection connection, SqliteTransaction? transaction)
    {
        using SqliteCommand command = Command(
            connection, transaction, "SELECT COUNT(*) FROM pragma_table_info('decision_folders') WHERE pk > 0");
        return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) == 2;
    }

    private static bool HasColumn(SqliteConnection connection, string table, string column, SqliteTransaction? transaction = null)
    {
        if (table is not ("note_links" or "note_decisions" or "decision_owners" or "decision_counter"))
        {
            throw new ArgumentException("Not an index table: " + table, nameof(table));
        }

        using SqliteCommand command = Command(
            connection, transaction, $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name = $column");
        command.Parameters.AddWithValue("$column", column);
        return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) > 0;
    }

    private static SqliteCommand Command(SqliteConnection connection, SqliteTransaction? transaction, string sql)
    {
        SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return command;
    }

    private static void InsertAttribute(
        SqliteConnection connection, SqliteTransaction transaction, string note, string key, string valueKey, string value) =>
        Execute(
            connection,
            transaction,
            "INSERT INTO note_attributes(note, key, value_key, value) VALUES($note, $key, $valueKey, $value)",
            ("$note", note),
            ("$key", key),
            ("$valueKey", valueKey),
            ("$value", value));

    private static void Execute(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string sql,
        params (string Name, object? Value)[] parameters)
    {
        using SqliteCommand command = Command(connection, transaction, sql);
        foreach ((string name, object? value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        command.ExecuteNonQuery();
    }
}
