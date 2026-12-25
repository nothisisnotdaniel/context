using System.Globalization;

namespace Context;

/// <summary>How the commits of a work item page were read.</summary>
internal enum WorkItemCommitsKind
{
    /// <summary>No repository folders are set.</summary>
    NotSetUp,

    /// <summary><c>git</c> could not be started.</summary>
    GitMissing,

    /// <summary>The repositories were read (some may be in <see cref="WorkItemView.FailedRepos"/>).</summary>
    Read,
}

/// <summary>A person mentioned in the notes and todos of a work item, with the number of those notes and todos.</summary>
internal sealed record WorkItemPerson
{
    public WorkItemPerson(string name, int count)
    {
        Name = name;
        Count = count;
    }

    /// <summary>The name shown (raw): the person page's title, else the ordinal-first spelling.</summary>
    public string Name { get; }

    /// <summary>The number of notes plus todos that mention the person.</summary>
    public int Count { get; }

    public override string ToString() => nameof(WorkItemPerson);
}

/// <summary>A commit that mentions a work item, with the folder name of its repository (raw).</summary>
internal sealed record WorkItemCommit
{
    public WorkItemCommit(string repo, string hash, DateOnly date, string subject)
    {
        Repo = repo;
        Hash = hash;
        Date = date;
        Subject = subject;
    }

    /// <summary>The repository folder's name (its last segment).</summary>
    public string Repo { get; }

    public string Hash { get; }

    public DateOnly Date { get; }

    public string Subject { get; }

    public override string ToString() => nameof(WorkItemCommit);
}

/// <summary>
/// The data of a work item page (job 280: <c>items/&lt;n&gt;</c>, <c>context item &lt;n&gt;</c>), with no rendering:
/// the notes, todos, people and meetings that mention <c>#&lt;n&gt;</c> and the commits that mention it. All text is
/// raw outside text: every front end cleans it. Only <c>context.db</c> may be written; the repositories are only
/// read.
/// </summary>
internal sealed record WorkItemView
{
    public WorkItemView(
        int item,
        IReadOnlyList<string> notes,
        IReadOnlyList<TodoItem> openTodos,
        IReadOnlyList<TodoItem> doneTodos,
        IReadOnlyList<WorkItemPerson> people,
        IReadOnlyList<Appointment> meetings,
        IReadOnlyList<WorkItemCommit> commits,
        bool indexUnreadable,
        bool todosUnreadable,
        WorkItemCommitsKind commitsKind,
        IReadOnlyList<string> failedRepos,
        TimeZoneInfo zone,
        bool archiveUnreadable = false)
    {
        Item = item;
        Notes = notes;
        OpenTodos = openTodos;
        DoneTodos = doneTodos;
        People = people;
        Meetings = meetings;
        Commits = commits;
        IndexUnreadable = indexUnreadable;
        TodosUnreadable = todosUnreadable;
        CommitsKind = commitsKind;
        FailedRepos = failedRepos;
        Zone = zone;
        ArchiveUnreadable = archiveUnreadable;
    }

    public override string ToString() => nameof(WorkItemView);

    /// <summary>The work item number.</summary>
    public int Item { get; }

    /// <summary>The notes that mention the item, never its own page, sorted ignoring case, then ordinal. Empty when the index can't be read.</summary>
    public IReadOnlyList<string> Notes { get; }

    /// <summary>The open <c>todos.json</c> todos whose text mentions the item, in <see cref="TodoStore.List"/> order.</summary>
    public IReadOnlyList<TodoItem> OpenTodos { get; }

    /// <summary>
    /// The done todos of <c>todos.json</c> and <c>todos-archive.json</c> (job 361) whose text mentions the item, in
    /// <see cref="TodoStore.ListAllDone"/> order.
    /// </summary>
    public IReadOnlyList<TodoItem> DoneTodos { get; }

    /// <summary>True when <c>todos-archive.json</c> can't be read; <see cref="DoneTodos"/> then holds only <c>todos.json</c> todos.</summary>
    public bool ArchiveUnreadable { get; }

    /// <summary>
    /// The <c>@[...]</c> people of <see cref="Notes"/> and of both todo lists, resolved through the aliases, sorted by
    /// count descending, then by name ignoring case, then ordinal.
    /// </summary>
    public IReadOnlyList<WorkItemPerson> People { get; }

    /// <summary>
    /// The events (calendar files and the cached feed, one entry per <c>VEVENT</c>) whose title or location mentions
    /// the item, latest first, then by title ignoring case. Start and end are local in <see cref="Zone"/>.
    /// </summary>
    public IReadOnlyList<Appointment> Meetings { get; }

    /// <summary>The commits that mention the item, newest first, then in repository order.</summary>
    public IReadOnlyList<WorkItemCommit> Commits { get; }

    /// <summary>True when <c>context.db</c> can't be read; then <see cref="Notes"/> is empty and people come from todos only.</summary>
    public bool IndexUnreadable { get; }

    /// <summary>True when <c>todos.json</c> can't be read; then both todo lists are empty.</summary>
    public bool TodosUnreadable { get; }

    public WorkItemCommitsKind CommitsKind { get; }

    /// <summary>The folder names of the repositories whose commits couldn't be read, in settings order.</summary>
    public IReadOnlyList<string> FailedRepos { get; }

    /// <summary>The calendar's zone.</summary>
    public TimeZoneInfo Zone { get; }

    /// <summary>The day a done todo was done, in <see cref="Zone"/>.</summary>
    public DateOnly DoneDate(TodoItem todo) =>
        todo.Done is { } done
            ? DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(done, Zone))
            : throw new ArgumentException("The todo is not done.", nameof(todo));

    /// <summary>
    /// Syncs the index and builds the page of work item <paramref name="item"/>. Never throws. Reads the feed's cache
    /// only (no request) and each repository through <paramref name="commitLog"/>, which is
    /// not called without repositories.
    /// </summary>
    public static WorkItemView Build(
        TagIndex index,
        NoteStore store,
        TodoStore? todos,
        CalendarStore calendar,
        CalendarFeed? feed,
        IReadOnlyList<string> repositories,
        ICommitLog commitLog,
        int item) =>
        Build(index, store, todos, calendar, feed?.ReadCache(), repositories, commitLog, item, leaveOutPrivate: false);

    /// <summary>
    /// Like the other overload, but the feed comes as its cached text <paramref name="feedCache"/> (job 668:
    /// <c>CalendarStore.ReadText</c> of <see cref="CalendarFeed.CacheFileName"/>; <c>null</c> for none), so no
    /// <see cref="CalendarFeed"/> and no handler is needed and no request can be made. With
    /// <paramref name="leaveOutPrivate"/> (the MCP server) nothing private reaches the page (<see cref="PrivateText"/>):
    /// a note is listed only when it is not private and a <c>#&lt;n&gt;</c> reference stands on one of its other
    /// lines, its people come from those lines only, and a todo with a <c>#private</c> line is left out (also from
    /// the people). A subpage of a private note (at any depth) counts as private too, for the notes and for the person
    /// pages, and each <c>[[link]]</c> to a private note in a todo's text is
    /// <see cref="PrivateText.LinkPlaceholder"/> (job 933; every link when <c>context.db</c> can't be read).
    /// </summary>
    public static WorkItemView Build(
        TagIndex index,
        NoteStore store,
        TodoStore? todos,
        CalendarStore calendar,
        string? feedCache,
        IReadOnlyList<string> repositories,
        ICommitLog commitLog,
        int item,
        bool leaveOutPrivate)
    {
        IReadOnlyList<string> notes = [];
        IReadOnlyList<(string Note, string Spelling)> noteMentions = [];
        PersonAliases? aliases = null;
        HashSet<string>? privatePeople = null;
        // Job 933: with leaveOutPrivate, which names are private and which notes links can name. Until the index is
        // read every name counts as private and no note is known, so every link is replaced.
        Func<string, bool> isPrivateName = _ => true;
        NameLookup? names = null;
        bool indexUnreadable = false;
        try
        {
            index.Sync(store);
            if (leaveOutPrivate)
            {
                IReadOnlyList<NoteInfo> listed = store.List();
                HashSet<string> privateNotes = new(index.NotesWithTag(PrivateText.Tag), StringComparer.Ordinal);
                isPrivateName = name => PrivateText.IsPrivateName(name, privateNotes);
                names = new NameLookup(listed.Select(n => n.Name));
                (notes, noteMentions) = PublicNotesWithItem(index, item, isPrivateName);
                privatePeople = PrivatePeople(listed, isPrivateName);
            }
            else
            {
                notes = index.NotesWithItem(item);
                noteMentions = index.MentionsIn(notes);
            }

            aliases = index.Aliases();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            indexUnreadable = true;
            notes = [];
            noteMentions = [];
        }

        // Without the index it is unknown which person pages are private, so no mention resolves to a page title.
        aliases ??= leaveOutPrivate ? PersonAliases.Empty : PersonAliases.Load(store);

        List<TodoItem> openTodos = [];
        List<TodoItem> doneTodos = [];
        bool todosUnreadable = false;
        bool archiveUnreadable = false;
        if (todos is not null)
        {
            try
            {
                openTodos = todos.List()
                    .Where(t => WorkItemParser.Mentions(t.Text, item) && !(leaveOutPrivate && PrivateText.HasPrivateLine(t.Text)))
                    .ToList();
                doneTodos = todos.ListAllDone(out archiveUnreadable)
                    .Where(t => WorkItemParser.Mentions(t.Text, item) && !(leaveOutPrivate && PrivateText.HasPrivateLine(t.Text)))
                    .ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                todosUnreadable = true;
                archiveUnreadable = false;
                openTodos = [];
                doneTodos = [];
            }

            if (leaveOutPrivate)
            {
                openTodos = openTodos.Select(t => WithLinksReplaced(t, names, isPrivateName)).ToList();
                doneTodos = doneTodos.Select(t => WithLinksReplaced(t, names, isPrivateName)).ToList();
            }
        }

        IReadOnlyList<WorkItemPerson> people = PeopleOf(
            noteMentions, openTodos.Concat(doneTodos), aliases, privatePeople);
        IReadOnlyList<Appointment> meetings = MeetingsOf(calendar, feedCache, item);
        (WorkItemCommitsKind commitsKind, IReadOnlyList<WorkItemCommit> commits, IReadOnlyList<string> failed) =
            CommitsOf(repositories, commitLog, item);
        return new WorkItemView(
            item, notes, openTodos, doneTodos, people, meetings, commits, indexUnreadable, todosUnreadable,
            commitsKind, failed, calendar.Zone, archiveUnreadable);
    }

    // The notes with #item on a line that is not private, never a private note, each with the mentions of its
    // non-private lines (the same spellings the index stores: PersonParser.Parse). A note without an indexed text is
    // left out.
    private static (IReadOnlyList<string>, IReadOnlyList<(string Note, string Spelling)>) PublicNotesWithItem(
        TagIndex index, int item, Func<string, bool> isPrivateName)
    {
        IReadOnlyList<PublicNote> found = index.TextsOf(index.NotesWithItem(item), (note, body) =>
        {
            if (PrivateText.IsPrivateNote(body) || isPrivateName(note))
            {
                return null;
            }

            string shown = PrivateText.BlankLines(body);
            return WorkItemParser.Mentions(shown, item) ? new PublicNote(note, PersonParser.Parse(shown)) : null;
        });
        List<string> notes = found.Select(n => n.Name).ToList();
        List<(string Note, string Spelling)> mentions = found.SelectMany(n => n.People.Select(p => (n.Name, p))).ToList();
        return (notes, mentions);
    }

    // The person keys of the private person pages (a page under a private note too, job 933): a mention never
    // resolves to their title.
    private static HashSet<string> PrivatePeople(IReadOnlyList<NoteInfo> listed, Func<string, bool> isPrivateName) =>
        listed
            .Select(n => n.Name)
            .Where(isPrivateName)
            .Select(Context.People.PersonOf)
            .OfType<string>()
            .Select(PersonParser.Key)
            .ToHashSet(StringComparer.Ordinal);

    // The todo with each link to a private note replaced (PrivateText.ReplaceLinks); the same todo when none is.
    private static TodoItem WithLinksReplaced(TodoItem todo, NameLookup? names, Func<string, bool> isPrivateName)
    {
        string text = PrivateText.ReplaceLinks(todo.Text, names, isPrivateName);
        return string.Equals(text, todo.Text, StringComparison.Ordinal)
            ? todo
            : new TodoItem(
                todo.Id, text, todo.Due, todo.Created, todo.Done, todo.Repeat, todo.Time, todo.Notified, todo.Meeting,
                todo.Active, todo.Priority);
    }

    private static List<WorkItemPerson> PeopleOf(
        IReadOnlyList<(string Note, string Spelling)> noteMentions,
        IEnumerable<TodoItem> todos,
        PersonAliases aliases,
        IReadOnlySet<string>? privatePeople)
    {
        // key -> (shown name, the sources that mention them)
        Dictionary<string, (string Name, HashSet<string> Sources)> found = new(StringComparer.Ordinal);
        void Add(string source, string spelling)
        {
            AliasResolution resolved = aliases.Resolve(spelling);
            string key = aliases.PersonKey(spelling);
            if (privatePeople is not null && resolved.Person is { } person
                && privatePeople.Contains(PersonParser.Key(person)))
            {
                // A private person page: the mention stays its own spelling, never the page's title.
                resolved = new AliasResolution(AliasResolutionKind.None, null, []);
                key = PersonAliases.Empty.PersonKey(spelling);
            }

            string name = resolved.Person ?? spelling;
            if (found.TryGetValue(key, out (string Name, HashSet<string> Sources) entry))
            {
                // Spellings of one key resolve alike: a person page's title, or the ordinal-first spelling.
                if (resolved.Person is null && string.CompareOrdinal(name, entry.Name) < 0)
                {
                    entry = (name, entry.Sources);
                }

                entry.Sources.Add(source);
                found[key] = entry;
            }
            else
            {
                found[key] = (name, new HashSet<string>(StringComparer.Ordinal) { source });
            }
        }

        foreach ((string note, string spelling) in noteMentions)
        {
            Add("note:" + note, spelling);
        }

        int number = 0;
        foreach (TodoItem todo in todos)
        {
            number++;
            foreach (string spelling in PersonParser.Parse(todo.Text))
            {
                Add("todo:" + number.ToString(CultureInfo.InvariantCulture), spelling);
            }
        }

        return found.Values
            .Select(v => new WorkItemPerson(v.Name, v.Sources.Count))
            .OrderByDescending(p => p.Count)
            .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p.Name, StringComparer.Ordinal)
            .ToList();
    }

    private static List<Appointment> MeetingsOf(CalendarStore calendar, string? cached, int item)
    {
        try
        {
            IReadOnlyList<Appointment> extra = [];
            if (cached is not null)
            {
                try
                {
                    extra = IcsParser.Parse(cached, calendar.Zone);
                }
                catch (FormatException)
                {
                    // The feed only caches text that parsed, so this only happens if the cache was changed by hand.
                }
            }

            return calendar.All(extra).Appointments
                .Where(a => WorkItemParser.Mentions(a.Title, item)
                    || (a.Location is not null && WorkItemParser.Mentions(a.Location, item)))
                .OrderByDescending(a => a.Start)
                .ThenBy(a => a.Title, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static (WorkItemCommitsKind, IReadOnlyList<WorkItemCommit>, IReadOnlyList<string>) CommitsOf(
        IReadOnlyList<string> repositories, ICommitLog commitLog, int item)
    {
        if (repositories.Count == 0)
        {
            return (WorkItemCommitsKind.NotSetUp, [], []);
        }

        List<WorkItemCommit> commits = [];
        List<string> failed = [];
        foreach (string folder in repositories)
        {
            string repo = RepoName(folder);
            try
            {
                foreach (LoggedCommit commit in commitLog.Read(folder, item))
                {
                    commits.Add(new WorkItemCommit(repo, commit.Hash, commit.Date, commit.Subject));
                }
            }
            catch (GitMissingException)
            {
                return (WorkItemCommitsKind.GitMissing, [], []);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
                or ArgumentException)
            {
                failed.Add(repo);
            }
        }

        // OrderByDescending is stable, so one day keeps git's order within a repository and the settings order across.
        return (WorkItemCommitsKind.Read, commits.OrderByDescending(c => c.Date).ToList(), failed);
    }

    /// <summary>The last segment of a repository folder (trailing separators ignored).</summary>
    public static string RepoName(string folder)
    {
        string trimmed = folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string name = Path.GetFileName(trimmed);
        return name.Length > 0 ? name : folder;
    }

    // One listed note of PublicNotesWithItem (a class, as TagIndex.TextsOf needs).
    private sealed class PublicNote
    {
        public PublicNote(string name, IReadOnlyList<string> people)
        {
            Name = name;
            People = people;
        }

        public string Name { get; }

        public IReadOnlyList<string> People { get; }

        public override string ToString() => nameof(PublicNote);
    }
}
