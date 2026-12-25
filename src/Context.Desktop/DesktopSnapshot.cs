namespace Context;

/// <summary>
/// Everything the desktop window shows at one moment, built by <see cref="DesktopState.Refresh"/>. All text in it
/// is raw outside text: components pass it through <see cref="DesktopText.OneLine"/> and Blazor's encoding.
/// </summary>
internal sealed record DesktopSnapshot
{
    public DesktopSnapshot(
        bool failed,
        DateOnly today,
        CurrentView? current,
        IReadOnlyList<TodoItem> todos,
        bool todosUnreadable,
        IReadOnlyList<NoteInfo> notes,
        bool notesUnreadable,
        string folder,
        IReadOnlyList<NoteInfo>? sensitive = null,
        bool sensitiveSupported = false,
        bool recoveryReady = false,
        IReadOnlyList<NoteTodo>? noteTodos = null,
        bool noteTodosUnreadable = false,
        IReadOnlyList<SavedSearch>? savedSearches = null,
        bool savedSearchesUnreadable = false,
        IReadOnlyList<NoteReview>? reviews = null,
        bool reviewsUnreadable = false,
        IReadOnlySet<Guid>? meetingHints = null,
        OnThisDayView? onThisDay = null)
    {
        Failed = failed;
        Today = today;
        Current = current;
        Todos = todos;
        TodosUnreadable = todosUnreadable;
        Notes = notes;
        NotesUnreadable = notesUnreadable;
        Folder = folder;
        Sensitive = sensitive ?? [];
        SensitiveSupported = sensitiveSupported;
        RecoveryReady = recoveryReady;
        NoteTodos = noteTodos ?? [];
        NoteTodosUnreadable = noteTodosUnreadable;
        SavedSearches = savedSearches ?? [];
        SavedSearchesUnreadable = savedSearchesUnreadable;
        Reviews = reviews ?? [];
        ReviewsUnreadable = reviewsUnreadable;
        MeetingHints = meetingHints ?? new HashSet<Guid>();
        OnThisDay = onThisDay ?? OnThisDayView.Empty;
    }

    /// <summary>Returns only the type name, so formatting a snapshot never prints its raw text.</summary>
    public override string ToString() => nameof(DesktopSnapshot);

    /// <summary>True when building the snapshot threw; the window shows a fixed error line.</summary>
    public bool Failed { get; }

    /// <summary>The day the snapshot is for (todo date classes compare against it).</summary>
    public DateOnly Today { get; }

    /// <summary>Today's current view (as <c>context current</c>: the <c>/meeting</c> numbers and the feed status), or <c>null</c> when <see cref="Failed"/>.</summary>
    public CurrentView? Current { get; }

    /// <summary>Every todo in <see cref="TodoStore.List"/> order.</summary>
    public IReadOnlyList<TodoItem> Todos { get; }

    /// <summary>True when <c>todos.json</c> can't be read; then <see cref="Todos"/> is empty.</summary>
    public bool TodosUnreadable { get; }

    /// <summary>Every note in <see cref="NoteStore.List"/> order.</summary>
    public IReadOnlyList<NoteInfo> Notes { get; }

    /// <summary>True when the notes folder can't be listed; then <see cref="Notes"/> is empty.</summary>
    public bool NotesUnreadable { get; }

    /// <summary>The data folder (raw).</summary>
    public string Folder { get; }

    /// <summary>Every sensitive note in <see cref="NoteStore.ListSensitive"/> order: names and times only, never text.</summary>
    public IReadOnlyList<NoteInfo> Sensitive { get; }

    /// <summary>True when this OS has a key store for sensitive notes (macOS, Windows).</summary>
    public bool SensitiveSupported { get; }

    /// <summary>True when the key store holds a recovery public key, so notes can be marked sensitive.</summary>
    public bool RecoveryReady { get; }

    /// <summary>The open todos inside plain notes (<see cref="TagIndex.NoteTodos"/>), read after a <c>Sync</c>.</summary>
    public IReadOnlyList<NoteTodo> NoteTodos { get; }

    /// <summary>True when <c>context.db</c> can't be read; then <see cref="NoteTodos"/> is empty.</summary>
    public bool NoteTodosUnreadable { get; }

    /// <summary>The saved searches in <c>settings.json</c> (<see cref="SettingsStore.ReadSavedSearches"/>), in saved order.</summary>
    public IReadOnlyList<SavedSearch> SavedSearches { get; }

    /// <summary>True when <c>settings.json</c> or its saved searches can't be read; then <see cref="SavedSearches"/> is empty.</summary>
    public bool SavedSearchesUnreadable { get; }

    /// <summary>
    /// The plain notes whose review date is today or earlier (<see cref="NoteReviews.Due"/> over
    /// <see cref="TagIndex.Reviews"/>), read after a <c>Sync</c> (job 256).
    /// </summary>
    public IReadOnlyList<NoteReview> Reviews { get; }

    /// <summary>True when <c>context.db</c> can't be read for the review dates; then <see cref="Reviews"/> is empty.</summary>
    public bool ReviewsUnreadable { get; }

    /// <summary>
    /// The ids of the open tied todos (job 287) whose day is today through <see cref="MeetingLink.MaxSearchDays"/> days
    /// on and whose occurrence is <see cref="MeetingLink.Missing"/> from a source that was read: the todo list shows
    /// "Meeting cancelled or moved" for them.
    /// </summary>
    public IReadOnlySet<Guid> MeetingHints { get; }

    /// <summary>
    /// The notes from <see cref="Today"/> in earlier months and years (job 1005, <see cref="Context.OnThisDay.Find(NoteStore, IReadOnlyList{NoteInfo}, DateOnly)"/>
    /// over <see cref="Notes"/>): plain, non-private notes only, newest date first. Empty when <see cref="Failed"/>.
    /// </summary>
    public OnThisDayView OnThisDay { get; }

    /// <summary>The snapshot shown when building one threw.</summary>
    public static DesktopSnapshot ForFailure(string folder, DateOnly today) =>
        new(true, today, null, [], false, [], false, folder);
}
