using System.Globalization;
using System.Text;

namespace Context;

/// <summary>
/// Holds the latest <see cref="DesktopSnapshot"/> and rebuilds it from the Core stores, read-only. A refresh runs
/// off the UI thread, one at a time; requests made while one runs coalesce into one more run. Components read
/// <see cref="Snapshot"/> and re-render on <see cref="Changed"/>.
/// </summary>
internal sealed class DesktopState
{
    /// <summary><see cref="Tick"/> refreshes when the last refresh is at least this old.</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(5);

    /// <summary>How long an Outlook read (the appointments of one day) is kept, by the state's UTC clock.</summary>
    public static readonly TimeSpan OutlookCacheAge = TimeSpan.FromMinutes(5);

    /// <summary>How many days, from today, <see cref="UpcomingAppointments"/> covers (job 287).</summary>
    public const int UpcomingDays = 14;

    /// <summary>The most distinct days <see cref="SeriesTodos"/> checks for gone occurrences (job 1061).</summary>
    public const int MaxSeriesHintDays = 100;

    /// <summary>The default <see cref="OutlookTimeout"/>.</summary>
    public static readonly TimeSpan DefaultOutlookTimeout = TimeSpan.FromSeconds(10);

    private readonly object gate = new();

    // One user of the tag index at a time: the snapshot build, NotesWithTag, Tags and Links.
    private readonly object indexGate = new();

    private readonly NoteStore notes;
    private readonly TodoStore todos;
    private readonly TagIndex index;
    private readonly CalendarStore calendar;
    private readonly CalendarFeed? feed;
    private readonly CalendarLink? calendarLink;
    private readonly Func<DateOnly> today;
    private readonly Func<DateTime> utcNow;
    private readonly IOutlookSource outlook;
    private readonly IPageTitleSource? pageTitles;
    private readonly ICommitLog commitLog;
    private string? offeredItemPage;
    private ActionResult? offeredConversion;

    // Guards the Outlook cache: one call per day (appointments) and per shown month (job 1171, counts only), each with
    // its start time, and the in-flight tracker.
    private readonly object outlookGate = new();
    private readonly object journalDayGate = new();
    private int outlookOptOuts;
    private (DateOnly Day, OutlookCall<DateOnly> Call)? outlookHistory;
    private Dictionary<DateOnly, OutlookCall<Appointment>> outlookDays = new();
    // Job 949: the last finished read of a day while a newer read of that day runs (shown by Build until it ends).
    private Dictionary<DateOnly, OutlookCall<Appointment>> outlookShown = new();
    // Job 1171: the month calendar's reads, by the first day of the shown grid.
    private Dictionary<DateOnly, OutlookCall<int>> outlookMonths = new();
    // Job 949: the token of the one tracked Outlook read that runs (a day, month, journal-history or mail read),
    // null when none runs; cleared inside the read's own task body. The follow-up refresh of the latest tracked read.
    private object? outlookInFlight;
    private Task outlookFollowUp = Task.CompletedTask;

    // The mail suggestions accepted or dismissed in this session (job 286); never written to disk.
    private readonly object mailGate = new();
    private readonly Dictionary<MailSuggestionKey, bool> hiddenMail = [];

    private Task<DesktopSnapshot>? running;
    private bool pending;
    private DateOnly? lastDay;
    private DateTime lastRefreshUtc;
    private int builds;
    private volatile DesktopSnapshot? snapshot;
    private string? offeredBriefing;
    private Appointment? offeredCall;
    private string? offeredStartNote;
    private string? offeredStartProblem;
    private string? changelogNote;
    private int offeredOnThisDay;

    // The recently opened notes (job 240): read once from recent.json at start, then changed only through ChangeRecent.
    private readonly object recentGate = new();
    private IReadOnlyList<string> recent;

    // The pinned notes (job 278): read once from pinned.json at start, then changed only through ChangePinned.
    private readonly object pinnedGate = new();
    private IReadOnlyList<string> pinned;

    // The outline notes (job 584): read from outline-notes.json at start and on every refresh, and set by the actions
    // after each write, so a daily note that Core flagged when it created it shows up with the next refresh.
    private readonly object outlineGate = new();
    private HashSet<string> outline;
    private readonly object collapsedGate = new();
    private readonly Dictionary<string, IReadOnlyList<string>> collapsed;

    // Job 683: the note todos the desktop closed in this session, newest first, at most MaxClosedSources; memory only.
    private readonly object closedGate = new();
    private readonly List<ClosedNoteSource> closedSources = [];

    // Counts the Changed handlers' reloads that are still running (StateComponent), for tests to wait on.
    private readonly object reloadGate = new();
    private int reloads;
    private int tagsCalls;
    private int linksCalls;

    // 1 while the last numbering found no decision numbers left (job 343).
    private int decisionNumbersRanOut;

    // 1 while decision-folder.json (job 349) or decision-numbers.json (job 1110) can't be used.
    private int decisionFolderUnreadable;
    private int decisionNumbersUnreadable;
    private TaskCompletionSource? reloadsSettled;

    public DesktopState(
        NoteStore notes,
        TodoStore todos,
        TagIndex index,
        CalendarStore calendar,
        CalendarFeed? feed,
        Func<DateOnly> today,
        Func<DateTime> utcNow,
        IKeyStore? keyStore = null,
        SensitiveSession? session = null,
        CalendarLink? calendarLink = null,
        IOutlookSource? outlook = null,
        TimeSpan? outlookTimeout = null,
        IPageTitleSource? pageTitles = null,
        bool? isMac = null,
        ICommitLog? commitLog = null,
        Pro? pro = null,
        LicenceActivationFile? activationFile = null,
        ILicenceStore? oldLicenceStore = null)
    {
        OldLicenceStore = oldLicenceStore;
        Pro = pro ?? new Pro(new UnsupportedLicenceStore(), LicencePublicKeys.Embedded(), LicenceRevocations.Embedded(), null);
        ActivationFile = activationFile;
        IsMac = isMac ?? OperatingSystem.IsMacOS();
        this.commitLog = commitLog ?? new GitCommitLog();
        this.pageTitles = pageTitles;
        this.outlook = outlook ?? new UnsupportedOutlookSource();
        OutlookTimeout = outlookTimeout ?? DefaultOutlookTimeout;
        this.calendarLink = calendarLink;
        this.notes = notes;
        this.todos = todos;
        this.index = index;
        this.calendar = calendar;
        this.feed = feed;
        this.today = today;
        this.utcNow = utcNow;
        KeyStore = keyStore ?? new UnsupportedKeyStore();
        Session = session ?? new SensitiveSession(utcNow);
        HistoryStore = new NoteHistory(notes, utcNow, new SettingsStore(notes.Root).AgreedToThinByAge, calendar.Zone);
        // 338: stored person pages are dropped in memory only; the file changes only with the next normal write.
        recent = RecentNotes.WithoutPeople(new RecentNotesStore(notes.Root).Read());
        pinned = new PinnedNotesStore(notes.Root).Read();
        outline = new HashSet<string>(new OutlineNotesStore(notes.Root).Read(), StringComparer.Ordinal);
        collapsed = new Dictionary<string, IReadOnlyList<string>>(new CollapsedBulletsStore(notes.Root).Read(), StringComparer.Ordinal);
    }

    /// <summary>
    /// The index paths of the bullets of <paramref name="name"/> (a full name) that open collapsed (job 587), as read
    /// from <c>collapsed-bullets.json</c> at start and changed since by the app's SetCollapsed action and by a rename,
    /// move, merge or delete (job 926: then it is set to what the file holds); empty when it has none. Never touches
    /// the disk.
    /// </summary>
    public IReadOnlyList<string> CollapsedOf(string name)
    {
        lock (collapsedGate)
        {
            return collapsed.TryGetValue(name, out IReadOnlyList<string>? paths) ? paths : [];
        }
    }

    /// <summary>Sets the collapsed paths of <paramref name="name"/> in memory (an empty list removes it; nothing is written).</summary>
    internal void SetCollapsed(string name, IReadOnlyList<string> paths)
    {
        lock (collapsedGate)
        {
            if (paths.Count == 0)
            {
                collapsed.Remove(name);
            }
            else
            {
                collapsed[name] = paths;
            }
        }
    }

    /// <summary>Replaces every collapsed entry in memory with <paramref name="entries"/> (nothing is written).</summary>
    internal void ReplaceCollapsed(IReadOnlyDictionary<string, IReadOnlyList<string>> entries)
    {
        lock (collapsedGate)
        {
            foreach (string name in collapsed.Keys.Where(n => !entries.ContainsKey(n)).ToList())
            {
                collapsed.Remove(name);
            }

            foreach (KeyValuePair<string, IReadOnlyList<string>> entry in entries)
            {
                collapsed[entry.Key] = entry.Value;
            }
        }
    }

    /// <summary>
    /// True when <paramref name="name"/> (a full name) is an outline note (job 584): listed in
    /// <c>outline-notes.json</c> as last read or written. Never touches the disk.
    /// </summary>
    public bool IsOutline(string name)
    {
        lock (outlineGate)
        {
            return outline.Contains(name);
        }
    }

    /// <summary>Replaces the outline notes in memory with <paramref name="names"/> (nothing is written).</summary>
    internal void SetOutline(IReadOnlyList<string> names)
    {
        HashSet<string> next = new HashSet<string>(names, StringComparer.Ordinal);
        lock (outlineGate)
        {
            outline = next;
        }
    }

    /// <summary>Reads <c>outline-notes.json</c> again (a broken or missing file is empty). Never throws.</summary>
    internal void ReloadOutline() => SetOutline(new OutlineNotesStore(notes.Root).Read());

    /// <summary>
    /// The full names of the pinned notes in pinned order (<see cref="PinnedNotes"/>), as read once from
    /// <c>pinned.json</c> at start and changed by the actions since. Raw names; they may name notes that are gone.
    /// </summary>
    public IReadOnlyList<string> Pinned
    {
        get
        {
            lock (pinnedGate)
            {
                return pinned;
            }
        }
    }

    /// <summary>Applies <paramref name="step"/> to <see cref="Pinned"/> in memory (nothing is written) and returns the new list.</summary>
    internal IReadOnlyList<string> ChangePinned(Func<IReadOnlyList<string>, IReadOnlyList<string>> step)
    {
        lock (pinnedGate)
        {
            pinned = step(pinned);
            return pinned;
        }
    }

    /// <summary>
    /// The full names of the notes opened most recently, newest first (<see cref="RecentNotes"/>), as read once from
    /// <c>recent.json</c> at start and changed by the actions since. Raw names; they may name notes that are gone.
    /// </summary>
    public IReadOnlyList<string> Recent
    {
        get
        {
            lock (recentGate)
            {
                return recent;
            }
        }
    }

    /// <summary>Applies <paramref name="step"/> to <see cref="Recent"/> in memory (nothing is written) and returns the new list.</summary>
    internal IReadOnlyList<string> ChangeRecent(Func<IReadOnlyList<string>, IReadOnlyList<string>> step)
    {
        lock (recentGate)
        {
            recent = step(recent);
            return recent;
        }
    }

    /// <summary>Whether the app runs on macOS, where the screenshot hotkey works (job 260); tests inject it.</summary>
    public bool IsMac { get; }

    /// <summary>How long one Outlook source call may take before it counts as timed out.</summary>
    public TimeSpan OutlookTimeout { get; }

    internal TaskScheduler OutlookScheduler { get; set; } = TaskScheduler.Default;

    /// <summary>
    /// Whether the one tracked Outlook read (a day, month (job 1171), journal-history, Mail digest or (job 1004)
    /// flagged-mail read, job 949) still runs, also after its caller timed out. Cleared inside the read before its
    /// result is visible;
    /// <see cref="OpenMail"/> and <see cref="OpenMailById"/> never set it.
    /// </summary>
    internal bool OutlookBusy
    {
        get
        {
            lock (outlookGate)
            {
                return outlookInFlight is not null;
            }
        }
    }

    /// <summary>
    /// Completes once no tracked Outlook read runs and the follow-up refresh of the last one has finished (job 949);
    /// tests await it, bounded, before they count calls or compare a snapshot. Never completes while a read hangs.
    /// </summary>
    internal async Task OutlookSettled()
    {
        while (true)
        {
            Task followUp;
            lock (outlookGate)
            {
                followUp = outlookFollowUp;
            }

            await followUp.ConfigureAwait(false);
            lock (outlookGate)
            {
                if (ReferenceEquals(followUp, outlookFollowUp) && outlookInFlight is null)
                {
                    return;
                }
            }
        }
    }

    /// <summary>
    /// The kept versions of the notes, with the same clock and time zone as this state. It thins them out by age only
    /// while <c>settings.json</c> says that the user agreed (job 1092).
    /// </summary>
    public NoteHistory HistoryStore { get; }

    /// <summary>Raised (on a background thread) after every refresh, once <see cref="Snapshot"/> is set.</summary>
    public event Action? Changed;

    /// <summary>The OS key store of sensitive notes (one that supports nothing unless one was given).</summary>
    public IKeyStore KeyStore { get; }

    /// <summary>The open sensitive note and its idle lock.</summary>
    public SensitiveSession Session { get; }

    /// <summary>The calendar's zone; times of the calendar (the last download) are shown in it.</summary>
    public TimeZoneInfo Zone => calendar.Zone;

    /// <summary>The local date right now; <see cref="DesktopSnapshot.Today"/> is the one of the latest refresh.</summary>
    internal DateOnly Today => today();

    /// <summary>The latest snapshot, or <c>null</c> before the first refresh finished.</summary>
    public DesktopSnapshot? Snapshot => snapshot;

    /// <summary>
    /// Offers the briefing <paramref name="name"/> that was just created, for <c>Main</c> to open or announce. An
    /// in-memory value only: nothing is written. Called only by the automatic briefing of the actions.
    /// </summary>
    public void OfferBriefing(string name) => Interlocked.Exchange(ref offeredBriefing, name);

    /// <summary>The offered briefing's name once, then <c>null</c> until the next offer.</summary>
    public string? TakeBriefing() => Interlocked.Exchange(ref offeredBriefing, null);

    /// <summary>
    /// Offers the Teams call <paramref name="appointment"/> that just started (job 986), for <c>Main</c> to show its
    /// open-the-note offer. An in-memory value only: nothing is written, and a newer offer replaces it. Called only by
    /// the reminder tick of the actions.
    /// </summary>
    public void OfferCall(Appointment appointment) => Interlocked.Exchange(ref offeredCall, appointment);

    /// <summary>The offered call once, then <c>null</c> until the next offer.</summary>
    public Appointment? TakeCall() => Interlocked.Exchange(ref offeredCall, null);

    /// <summary>
    /// Offers the start note <paramref name="name"/> (today's daily note, made sure of at start), for <c>Main</c> to
    /// open while nothing else is shown. An in-memory value only: nothing is written. Called only by the actions'
    /// start-up call.
    /// </summary>
    public void OfferStartNote(string name) => Interlocked.Exchange(ref offeredStartNote, name);

    /// <summary>
    /// Offers the changelog note <paramref name="name"/> of a new release (job 1062) as the start note, in place of
    /// today's, and keeps its name in <see cref="ChangelogNote"/>. Called only by the actions' start-up call.
    /// </summary>
    public void OfferChangelogNote(string name)
    {
        Volatile.Write(ref changelogNote, name);
        OfferStartNote(name);
    }

    /// <summary>The changelog note offered at this start (also after it was taken), or <c>null</c>.</summary>
    public string? ChangelogNote => Volatile.Read(ref changelogNote);

    /// <summary>The offered start note's name once, then <c>null</c> until the next offer.</summary>
    public string? TakeStartNote() => Interlocked.Exchange(ref offeredStartNote, null);

    /// <summary>
    /// Offers the raw red line (job 1181) for today's note that got the standard sections instead of the graph's
    /// template at start, for <c>Main</c> to show with the start note. An in-memory value only: nothing is written.
    /// Called only by the actions' start-up call.
    /// </summary>
    public void OfferStartProblem(string text) => Interlocked.Exchange(ref offeredStartProblem, text);

    /// <summary>The offered start problem once, then <c>null</c> until the next offer.</summary>
    public string? TakeStartProblem() => Interlocked.Exchange(ref offeredStartProblem, null);

    /// <summary>
    /// Offers the On this day banner (job 1005), for <c>Main</c> to show at the top of the main card. An in-memory flag
    /// only: nothing is written. Called only by the actions' start-up call.
    /// </summary>
    public void OfferOnThisDay() => Interlocked.Exchange(ref offeredOnThisDay, 1);

    /// <summary>True once after <see cref="OfferOnThisDay"/>, then <c>false</c> until the next offer.</summary>
    public bool TakeOnThisDay() => Interlocked.Exchange(ref offeredOnThisDay, 0) == 1;

    /// <summary>
    /// Offers the work item page asked for from the command line (job 280); <c>Main</c> takes it after the next
    /// <see cref="Changed"/> and opens it, saving or asking about unsaved changes first. A newer offer replaces it.
    /// </summary>
    public void OfferItemPage(string name) => Interlocked.Exchange(ref offeredItemPage, name);

    /// <summary>The offered work item page's name once, then <c>null</c> until the next offer.</summary>
    public string? TakeItemPage() => Interlocked.Exchange(ref offeredItemPage, null);

    /// <summary>
    /// Offers the result of the start-up todo marker conversion (job 329) for <c>Main</c> to show in its status line.
    /// An in-memory value only. Called only by the todo marker conversion of the actions (job 329).
    /// </summary>
    public void OfferConversion(ActionResult result) => Interlocked.Exchange(ref offeredConversion, result);

    /// <summary>The offered conversion result once, then <c>null</c> until the next offer.</summary>
    public ActionResult? TakeConversion() => Interlocked.Exchange(ref offeredConversion, null);

    /// <summary>How often <see cref="Tags"/> was called (job 936); tests check that a load asked the index.</summary>
    internal int TagsCalls => Volatile.Read(ref tagsCalls);

    /// <summary>How often <see cref="Links"/> was called (job 936); tests check that a sensitive note asks nothing.</summary>
    internal int LinksCalls => Volatile.Read(ref linksCalls);

    /// <summary>Counts one more running reload; called before a <see cref="Changed"/> handler dispatches it.</summary>
    internal void BeginReload() => Interlocked.Increment(ref reloads);

    /// <summary>Ends one reload begun by <see cref="BeginReload"/>; the last one completes <see cref="ReloadsSettled"/>.</summary>
    internal void EndReload()
    {
        if (Interlocked.Decrement(ref reloads) != 0)
        {
            return;
        }

        TaskCompletionSource? done = null;
        lock (reloadGate)
        {
            if (Volatile.Read(ref reloads) == 0)
            {
                done = reloadsSettled;
                reloadsSettled = null;
            }
        }

        done?.TrySetResult();
    }

    /// <summary>
    /// A completed task when no reload is running; otherwise one that completes when the running count drops to 0.
    /// </summary>
    internal Task ReloadsSettled()
    {
        lock (reloadGate)
        {
            if (Volatile.Read(ref reloads) == 0)
            {
                return Task.CompletedTask;
            }

            reloadsSettled ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            return reloadsSettled.Task;
        }
    }

    /// <summary>How many snapshots have been built so far.</summary>
    public int Builds => Volatile.Read(ref builds);

    /// <summary>
    /// Rebuilds the snapshot off the calling thread. While a refresh runs, another call returns the same task and
    /// makes it build once more when done, so a burst of requests costs at most one extra run. The build never waits
    /// for Outlook (job 949): it uses the day's last finished Outlook read and may start a missing one, whose end
    /// calls this once more.
    /// </summary>
    public Task<DesktopSnapshot> Refresh()
    {
        lock (gate)
        {
            if (running is not null)
            {
                pending = true;
                return running;
            }

            running = Task.Run(Loop);
            return running;
        }
    }

    /// <summary>
    /// Refreshes when the date changed or <see cref="MaxAge"/> passed since the last refresh started; otherwise
    /// does nothing. Returns true when it started (or joined) a refresh.
    /// </summary>
    public bool Tick() => TickOnce();

    /// <summary>
    /// Whether the meeting note of <paramref name="appointment"/> already exists (job 395, the appointment page's create
    /// link: <see cref="MeetingNote.Exists"/>), off the calling thread. Reads only and never throws: false on a failure,
    /// so the link then runs the <c>/meeting</c> steps, which report it.
    /// </summary>
    public Task<bool> MeetingNoteExists(Appointment appointment) => Task.Run(() =>
    {
        try
        {
            return MeetingNote.Exists(notes, appointment);
        }
        catch (Exception)
        {
            return false;
        }
    });

    private bool TickOnce()
    {
        DateOnly day;
        DateTime now;
        try
        {
            day = today();
            now = utcNow();
        }
        catch (Exception)
        {
            return false;
        }

        bool due;
        lock (gate)
        {
            due = lastDay != day || now - lastRefreshUtc >= MaxAge || now < lastRefreshUtc;
        }

        if (due)
        {
            _ = Refresh();
        }

        return due;
    }

    /// <summary>
    /// Reads the note called <paramref name="name"/> for editing (<see cref="NoteStore.ReadForEdit"/>) off the
    /// calling thread. A stored name must still match the plain-note listing exactly.
    /// <c>null</c> when there is no such note, or it can't be read.
    /// </summary>
    public Task<EditableNote?> ReadForEdit(string name, bool storedName = false) => Task.Run(() =>
    {
        try
        {
            NoteReference target = storedName ? NoteReference.Stored(name) : (NoteReference)name;
            return notes.TryFind(target, out NoteInfo? found) && found is not null ? notes.ReadForEdit(found) : null;
        }
        catch (Exception)
        {
            return (EditableNote?)null;
        }
    });

    /// <summary>
    /// How many plain notes would get their <c>[[links]]</c> rewritten when <paramref name="name"/> is renamed to
    /// <paramref name="newTitle"/> (<see cref="LinkRenamePlan"/>; the renamed note itself counts for a self-link), off
    /// the calling thread. Reads only, writes nothing; 0 for the same name, a case-only rename, a title the rename
    /// refuses, and on any error. It is the count of <see cref="LinkUpdateNotes"/>.
    /// </summary>
    public async Task<int> LinkUpdateCount(NoteReference name, string newTitle) =>
        (await LinkUpdateNotes(name, newTitle)).Count;

    /// <summary>
    /// The names of the plain notes <see cref="LinkUpdateCount"/> counts (<see cref="LinkRenamePlan.Notes"/>), off the
    /// calling thread, raw. Reads only, writes nothing; empty for the same name, a case-only rename, a title the rename
    /// refuses, and on any error. The rename question passes them back with its confirmation as the notes the user
    /// agreed to (job 947).
    /// </summary>
    public Task<IReadOnlyList<string>> LinkUpdateNotes(NoteReference name, string newTitle) => Task.Run(() =>
    {
        try
        {
            return LinkRenamePlan.For(notes, name, newTitle).Notes;
        }
        catch (Exception)
        {
            return (IReadOnlyList<string>)[];
        }
    });

    /// <summary>
    /// How many other plain notes merging <paramref name="source"/> into <paramref name="target"/> would update links in
    /// (<see cref="LinkRenamePlan.ForMerge"/>), off the calling thread. Reads only; 0 on any error.
    /// </summary>
    public Task<int> MergeLinkCount(string target, string source) => Task.Run(() =>
    {
        try
        {
            return LinkRenamePlan.ForMerge(notes, target, source).Notes.Count;
        }
        catch (Exception)
        {
            return 0;
        }
    });

    /// <summary>
    /// The images the plain note <paramref name="name"/> shows inline, off the calling thread: each source of
    /// <see cref="NoteAttachments.ImageSources"/> in <paramref name="text"/> that <see cref="NoteAttachments.TryResolve"/>
    /// accepts as an image, with its MIME type and base64 bytes, then (job 384) each source of
    /// <see cref="NoteAttachments.DrawingSources"/> that resolves to an Excalidraw drawing and renders through
    /// <see cref="ExcalidrawSvg.Render"/>, as <c>image/svg+xml</c> with the base64 of the SVG. Empty on any error. Reads only.
    /// </summary>
    public Task<IReadOnlyList<InlineImage>> InlineImages(NoteReference name, string text) => Task.Run(() =>
    {
        List<InlineImage> images = [];
        try
        {
            NoteAttachments attachments = new NoteAttachments(notes);
            foreach (string src in NoteAttachments.ImageSources(text))
            {
                ResolvedAttachment? resolved = attachments.TryResolve(name, src);
                if (resolved is not null && resolved.IsImage)
                {
                    images.Insert(images.Count, new InlineImage(src, resolved.Mime, Convert.ToBase64String(resolved.Bytes)));
                }
            }

            foreach (string src in NoteAttachments.DrawingSources(text))
            {
                ResolvedAttachment? resolved = attachments.TryResolve(name, src);
                string? svg = resolved is { Type: AttachmentType.Excalidraw } ? ExcalidrawSvg.Render(resolved.Bytes) : null;
                if (svg is not null)
                {
                    images.Insert(images.Count, new InlineImage(src, ExcalidrawSvg.Mime, Convert.ToBase64String(Encoding.UTF8.GetBytes(svg))));
                }
            }
        }
        catch (Exception)
        {
            return (IReadOnlyList<InlineImage>)[];
        }

        return images;
    });

    /// <summary>
    /// Opens the sensitive note called <paramref name="name"/> for editing, off the calling thread: reads its sealed
    /// file (found in <see cref="NoteStore.ListSensitive"/>, at most <see cref="SealedNote.MaxFileBytes"/>) and
    /// unwraps it with one <see cref="IKeyStore.Agree"/> call, which may make the OS ask the user. The opened note
    /// becomes the <see cref="Session"/>'s note; a note the session already holds under that name is returned
    /// without asking again. <c>null</c> when there is no such note or it can't be unlocked, whatever the reason.
    /// Nothing is written.
    /// </summary>
    public Task<EditableNote?> ReadSensitive(NoteReference name) => Task.Run(() =>
    {
        try
        {
            if (!notes.TryFindSensitive(name, out NoteInfo? found) || found is null)
            {
                return null;
            }

            EditableNote? open = Session.Note;
            if (open is not null
                && string.Equals(open.Name, found.Name, StringComparison.Ordinal)
                && string.Equals(open.Path, found.Path, StringComparison.Ordinal))
            {
                return open;
            }

            byte[]? machine = KeyStore.MachinePublicKey();
            if (machine is null)
            {
                return null;
            }

            byte[] file = BoundedFile.Read(found.Path, SealedNote.MaxFileBytes);
            string text = SealedNote.Open(found.Name, file, machine, KeyStore.Agree);
            EditableNote note = SensitiveSession.ToEditable(found, text, EditableNote.Hash(file));
            Session.Open(note);
            return note;
        }
        catch (Exception)
        {
            return (EditableNote?)null;
        }
    });

    /// <summary>
    /// The kept versions of the note called <paramref name="name"/> (plain, or the sensitive note the
    /// <see cref="Session"/> holds open), newest first, and its saved text, off the calling thread. Never asks the key
    /// store. <see cref="HistoryKind.Unreadable"/> when the note is gone, locked, or it or its history can't be read.
    /// </summary>
    public Task<HistoryView> History(NoteReference name) => Task.Run(() =>
    {
        try
        {
            if (notes.TryFind(name, out NoteInfo? plain) && plain is not null)
            {
                string text = NoteStore.ReadSelectedForEdit(plain, name.Resolved(plain)).Text;
                using NoteFileEdit? files = name.BeginEdit();
                IReadOnlyList<NoteVersion> versions = HistoryStore.Versions(plain, files);
                files?.Verify();
                return new HistoryView(HistoryKind.Shown, versions, text);
            }

            if (notes.TryFindSensitive(name, out NoteInfo? found) && found is not null
                && OpenNote(found) is { } open)
            {
                return new HistoryView(HistoryKind.Shown, HistoryStore.Versions(found), open.Text);
            }

            return HistoryView.Unreadable;
        }
        catch (Exception)
        {
            return HistoryView.Unreadable;
        }
    });

    // Test seam: runs inside the capture, so a test can fail it with an exception that is not an I/O one.
    internal Action? BeforeCaptureDelete { get; set; }

    internal Task<JournalDirectory.Edit.DeleteSelection?> CaptureDelete(NoteReference target, IReadOnlyList<NoteInfo> below) =>
        Task.Run(() =>
        {
            try
            {
                BeforeCaptureDelete?.Invoke();
                if (!notes.TryFind(target, out NoteInfo? page) || page is null)
                {
                    return null;
                }
                using JournalDirectory? owned = target.Source is null ? JournalDirectory.Bind(notes.Root) : null;
                using JournalDirectory.Edit edit = new(target.Source as JournalDirectory ?? owned ?? throw new IOException(), page);
                return new JournalDirectory.Edit.DeleteSelection(edit, below.Prepend(page));
            }
            catch (Exception)
            {
                // Any failure captures nothing, so nothing is deleted: Main shows the red line instead of the question.
                return null;
            }
        });

    /// <summary>
    /// The text of version <paramref name="id"/> of the note <paramref name="name"/>, as the editor would hold it, off
    /// the calling thread (see <see cref="ReadVersionText"/>).
    /// </summary>
    public Task<string?> ReadVersion(NoteReference name, string id) => Task.Run(() => ReadVersionText(name, id));

    /// <summary>
    /// The text of version <paramref name="id"/> of the note <paramref name="name"/> as the editor would hold it
    /// (<c>\n</c> line endings, no byte order mark). A plain version is decoded like a note; a sealed one is opened
    /// with <see cref="SealedNote.Open"/> under the title in its file name and one <see cref="IKeyStore.Agree"/>, only
    /// while the session holds the note open. <c>null</c> when there is no such version or it can't be read.
    /// </summary>
    public string? ReadVersionText(NoteReference name, string id)
    {
        try
        {
            if (notes.TryFind(name, out NoteInfo? plain) && plain is not null)
            {
                using NoteFileEdit? files = name.BeginEdit();
                return HistoryStore.TryRead(plain, id, out byte[]? bytes, files) && bytes is not null
                    ? NoteStore.DecodeText(bytes).Replace("\r\n", "\n", StringComparison.Ordinal)
                    : null;
            }

            if (!notes.TryFindSensitive(name, out NoteInfo? found) || found is null || OpenNote(found) is null)
            {
                return null;
            }

            NoteVersion? version = HistoryStore.Versions(found)
                .FirstOrDefault(v => string.Equals(v.Id, id, StringComparison.Ordinal));
            byte[]? machine = KeyStore.MachinePublicKey();
            if (version?.SealedTitle is not { } title || machine is null
                || !HistoryStore.TryRead(found, id, out byte[]? file) || file is null)
            {
                return null;
            }

            return SensitiveSession.ToEditable(found, SealedNote.Open(title, file, machine, KeyStore.Agree), string.Empty).Text;
        }
        catch (Exception)
        {
            return null;
        }
    }

    // The session's note when it is the sensitive note found on disk, else null.
    private EditableNote? OpenNote(NoteInfo found)
    {
        EditableNote? open = Session.Note;
        return open is not null
            && string.Equals(open.Name, found.Name, StringComparison.Ordinal)
            && string.Equals(open.Path, found.Path, StringComparison.Ordinal)
            ? open
            : null;
    }

    /// <summary>
    /// The notes tagged <paramref name="tag"/> (normalized like <see cref="TagIndex.NormalizeTag"/>) after syncing the
    /// index, sorted by name ignoring case, off the calling thread. <c>null</c> when the index can't be read.
    /// </summary>
    public Task<IReadOnlyList<string>?> NotesWithTag(string tag) => Task.Run(() =>
    {
        try
        {
            lock (indexGate)
            {
                index.Sync(notes);
                return (IReadOnlyList<string>?)index.NotesWithTag(tag)
                    .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(n => n, StringComparer.Ordinal)
                    .ToList();
            }
        }
        catch (Exception)
        {
            return null;
        }
    });

    /// <summary>
    /// Every tag with its note count (<see cref="TagsView.Build"/> without an argument) after syncing the index, off
    /// the calling thread. Never throws: any failure gives the <see cref="TagsViewKind.IndexUnreadable"/> view. Each
    /// call adds 1 to <see cref="TagsCalls"/> before it starts.
    /// </summary>
    public Task<TagsView> Tags()
    {
        Interlocked.Increment(ref tagsCalls);
        return Task.Run(() =>
        {
            try
            {
                lock (indexGate)
                {
                    return TagsView.Build(index, notes, string.Empty);
                }
            }
            catch (Exception)
            {
                return new TagsView(TagsViewKind.IndexUnreadable, string.Empty, [], []);
            }
        });
    }

    /// <summary>
    /// The <c>affiliation::</c> and <c>role::</c> values of the person pages (<see cref="Context.PeopleAttributes.Build"/>)
    /// after syncing the index, off the calling thread. Never throws: any failure gives the
    /// <see cref="PeopleAttributesKind.IndexUnreadable"/> view.
    /// </summary>
    public Task<PeopleAttributes> PeopleAttributes() => Task.Run(() =>
    {
        try
        {
            lock (indexGate)
            {
                return Context.PeopleAttributes.Build(index, notes);
            }
        }
        catch (Exception)
        {
            return Context.PeopleAttributes.Unreadable;
        }
    });

    /// <summary>
    /// The notes linked to the note called <paramref name="name"/> by shared tags or <c>[[note links]]</c>
    /// (<see cref="LinksView.Build"/>) after syncing the index, off the calling thread. Never throws: any failure
    /// gives the <see cref="LinksViewKind.IndexUnreadable"/> view. Each call adds 1 to <see cref="LinksCalls"/> before
    /// it starts.
    /// </summary>
    public Task<LinksView> Links(NoteReference name)
    {
        Interlocked.Increment(ref linksCalls);
        return Task.Run(() =>
        {
            try
            {
                lock (indexGate)
                {
                    return LinksView.Build(index, notes, name);
                }
            }
            catch (Exception)
            {
                return new LinksView(LinksViewKind.IndexUnreadable, string.Empty, null, []);
            }
        });
    }

    /// <summary>
    /// The <c>source::</c> lines of the plain note <paramref name="name"/> (job 660, <see cref="NoteSources.Parse"/>)
    /// from its saved text, whether one of them is a mail (job 932, from the text only) and whether a mail source can be
    /// opened (the Outlook setting is on and Outlook is <see cref="OutlookAvailability.Available"/>, asked only when
    /// there is a mail), off the calling thread. Reads only and never throws: a missing,
    /// sensitive or unreadable note gives <see cref="SourcesView.Unreadable"/>.
    /// </summary>
    public Task<SourcesView> Sources(NoteReference name) => Task.Run(() =>
    {
        try
        {
            if (!notes.TryFind(name, out NoteInfo? plain) || plain is null)
            {
                return SourcesView.Unreadable;
            }

            string text = NoteStore.ReadSelectedForEdit(plain, name.Resolved(plain)).Text;
            IReadOnlyList<NoteSource> sources = NoteSources.Parse(text);
            bool hasMail = sources.Any(s => s.Kind == NoteSourceKind.Mail);
            bool mail = hasMail && OutlookOn();
            return new SourcesView(SourcesViewKind.Found, sources, mail, hasMail);
        }
        catch (Exception)
        {
            return SourcesView.Unreadable;
        }
    });

    /// <summary>
    /// Asks Outlook to show the Inbox mail from <paramref name="sender"/> received in the minute of
    /// <paramref name="receivedUtc"/> (job 660, <see cref="IOutlookSource.OpenMail"/>), on the calling thread, bounded by
    /// <see cref="OutlookTimeout"/>. Off and nothing asked when Outlook is off, also when it was turned off while the call
    /// waited; Found is true only when a mail was shown. A call that timed out keeps running, so a slow Outlook may still
    /// show the mail later. Never cached and never throws. Outside the in-flight tracker (job 949): the user asked for
    /// it, so it runs even while a tracked read hangs and never sets <see cref="OutlookBusy"/>.
    /// </summary>
    internal (OutlookStatus Status, bool Found) OpenMail(string sender, DateTime receivedUtc)
    {
        try
        {
            if (!OutlookOn())
            {
                return (OutlookStatus.Off, false);
            }

            // The setting is asked again when the queued call starts and when it ends, so turning Outlook off while
            // the call waits on the Outlook scheduler means nothing is shown (an off result, as for the Journal).
            Func<bool> consent = () => new SettingsStore(notes.Root).ReadOutlook();
            DateTime nowUtc = DateTime.SpecifyKind(utcNow(), DateTimeKind.Utc);
            (OutlookStatus status, IReadOnlyList<bool> shown) =
                Finish(Start(nowUtc, () => outlook.OpenMail(sender, receivedUtc), consent), consent);
            return (status, status == OutlookStatus.Ok && shown.Contains(true));
        }
        catch (Exception)
        {
            return (OutlookStatus.Failed, false);
        }
    }

    /// <summary>
    /// Asks Outlook to show the mail whose EntryID is <paramref name="entryId"/> (job 1004, an inbox line's Open in
    /// Outlook link, <see cref="IOutlookSource.OpenMailById"/>) like <see cref="OpenMail"/>: on the calling thread,
    /// bounded by <see cref="OutlookTimeout"/>, Off and nothing asked when Outlook is off (also when it was turned off
    /// while the call waited), outside the in-flight tracker. Found is true only when a mail was shown. Never throws.
    /// </summary>
    internal (OutlookStatus Status, bool Found) OpenMailById(string entryId)
    {
        try
        {
            if (!OutlookOn())
            {
                return (OutlookStatus.Off, false);
            }

            Func<bool> consent = () => new SettingsStore(notes.Root).ReadOutlook();
            DateTime nowUtc = DateTime.SpecifyKind(utcNow(), DateTimeKind.Utc);
            (OutlookStatus status, IReadOnlyList<bool> shown) =
                Finish(Start(nowUtc, () => outlook.OpenMailById(entryId), consent), consent);
            return (status, status == OutlookStatus.Ok && shown.Contains(true));
        }
        catch (Exception)
        {
            return (OutlookStatus.Failed, false);
        }
    }

    /// <summary>
    /// The person page of <paramref name="name"/> (<see cref="PersonView.Build"/>): the notes that mention the person,
    /// their appointments from the calendar files and the cached published calendar, their open and done todos and the
    /// open note todos that mention them (job 487), after syncing the index, off
    /// the calling thread. Reads only (no download) and never throws: any failure gives a <c>NoMentions</c> view with
    /// <see cref="PersonView.IndexUnreadable"/> set.
    /// </summary>
    public Task<PersonView> Person(string name) => Task.Run(() =>
    {
        try
        {
            lock (indexGate)
            {
                return PersonView.Build(index, notes, calendar, feed, name, todos);
            }
        }
        catch (Exception)
        {
            return new PersonView(PersonViewKind.NoMentions, name, [], [], [], true, calendar.Zone);
        }
    });

    /// <summary>
    /// The work item page's data (job 280, <see cref="WorkItemView.Build"/>) for <c>#<paramref name="item"/></c>, under
    /// the index lock, off the calling thread. The repository folders come from <c>settings.json</c>; an unreadable
    /// file gives no commits and <see cref="WorkItemPageView.SettingsUnreadable"/>. Reads only (git too)
    /// and never throws: any other failure gives an empty view with <see cref="WorkItemView.IndexUnreadable"/>.
    /// </summary>
    public Task<WorkItemPageView> Item(int item) => Task.Run(() =>
    {
        bool settingsUnreadable = false;
        IReadOnlyList<string> repositories = [];
        try
        {
            repositories = new SettingsStore(notes.Root).ReadRepositories();
        }
        catch (Exception)
        {
            settingsUnreadable = true;
        }

        try
        {
            lock (indexGate)
            {
                return new WorkItemPageView(
                    WorkItemView.Build(index, notes, todos, calendar, feed, repositories, commitLog, item),
                    settingsUnreadable);
            }
        }
        catch (Exception)
        {
            WorkItemView empty = new WorkItemView(
                item, [], [], [], [], [], [], true, false, WorkItemCommitsKind.NotSetUp, [], calendar.Zone);
            return new WorkItemPageView(empty, settingsUnreadable);
        }
    });

    /// <summary>
    /// The graph registry over the app folder (job 666): read here for Settings' Graphs section, written only by the
    /// actions. Null leaves the section saying graphs can't be read.
    /// </summary>
    internal GraphRegistry? Graphs { get; init; }

    /// <summary>The name of the graph this window opened (job 666); <c>default</c> unless Program says otherwise.</summary>
    internal string ActiveGraph { get; init; } = GraphRegistry.DefaultName;

    /// <summary>
    /// Every graph for Settings' Graphs section (job 666): <c>default</c> (the app folder) first, then the registered ones
    /// in registry order, each marked open and saved; off the calling thread, never throws. An unreadable
    /// <c>graphs.json</c> gives no rows with the flag set.
    /// </summary>
    public Task<GraphsView> GraphList() => Task.Run(() =>
    {
        try
        {
            if (Graphs is null)
            {
                return new GraphsView([], true);
            }

            GraphFile file = Graphs.Read();
            if (file.Kind == GraphFileKind.Unreadable)
            {
                return new GraphsView([], true);
            }

            List<GraphRow> rows =
            [
                new GraphRow(GraphRegistry.DefaultName, Graphs.AppFolder, IsActive(GraphRegistry.DefaultName), GraphRegistry.IsDefault(file.Saved), false),
                .. file.Graphs.Select(g => new GraphRow(
                    g.Name, g.Path, IsActive(g.Name), string.Equals(g.Name, file.Saved, StringComparison.OrdinalIgnoreCase), true)),
            ];
            return new GraphsView(rows, false);
        }
        catch (Exception)
        {
            return new GraphsView([], true);
        }
    });

    private bool IsActive(string name) => string.Equals(name, ActiveGraph, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The repository folders saved in <c>settings.json</c> (job 280), in saved order, for the settings page, off the
    /// calling thread; never throws: a broken or unreadable file gives an empty list with the flag set.
    /// </summary>
    public Task<RepositoryFoldersView> RepositoryFolders() => Task.Run(() =>
    {
        try
        {
            return new RepositoryFoldersView(new SettingsStore(notes.Root).ReadRepositories(), false);
        }
        catch (Exception)
        {
            return new RepositoryFoldersView([], true);
        }
    });

    /// <summary>
    /// The appointments of <paramref name="day"/> (<see cref="CalendarStore.Day(DateOnly, IReadOnlyList{Appointment})"/>
    /// over the calendar files and the feed's cached copy) for the sidebar, with the unreadable files and the state's
    /// clock in the calendar's zone, off the calling thread. Reads only, never downloads and never throws: any failure
    /// gives an empty view with <see cref="DayAppointmentsView.Failed"/> set.
    /// </summary>
    public Task<DayAppointmentsView> DayAppointments(DateOnly day) => Task.Run(() =>
    {
        DateTime localNow = default;
        try
        {
            localNow = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utcNow(), DateTimeKind.Utc), calendar.Zone);
            (OutlookStatus status, IReadOnlyList<Appointment> fromOutlook) = OutlookDay(day);
            CalendarDay found = ReadDay(day, fromOutlook);
            return new DayAppointmentsView(day, found.Appointments, found.Unreadable, localNow, outlook: status);
        }
        catch (Exception)
        {
            return new DayAppointmentsView(day, [], [], localNow, failed: true);
        }
    });

    /// <summary>
    /// How many appointments the calendar files and the feed's cached copy have on each of the
    /// <see cref="MonthGrid.Days"/> days from <paramref name="start"/> on (job 1171, <see cref="CalendarStore.Counts"/>),
    /// off the calling thread. Reads only, never downloads, never waits for Outlook and never throws: a failure counts
    /// nothing.
    /// </summary>
    internal Task<IReadOnlyList<int>> MonthAppointments(DateOnly start) => Task.Run(() =>
    {
        try
        {
            return calendar.Counts(start, MonthGrid.Days, feed?.ReadCache());
        }
        catch (Exception)
        {
            return new int[MonthGrid.Days];
        }
    });

    /// <summary>
    /// How many appointments Outlook has on each of the <see cref="MonthGrid.Days"/> days from <paramref name="start"/>
    /// on (job 1171), off the calling thread, through the cache (<see cref="OutlookCacheAge"/>) and waiting at most
    /// <see cref="OutlookTimeout"/>. <c>null</c> when nothing was asked because another tracked read runs (job 949; its
    /// end raises <see cref="Changed"/>, so the calendar asks again) or because <paramref name="shown"/> says that the
    /// month is no longer shown. Off and nothing asked when Outlook is off, also when it was turned off while the read
    /// ran. Never throws.
    /// </summary>
    internal Task<(OutlookStatus Status, IReadOnlyList<int> Counts)?> OutlookMonth(DateOnly start, Func<bool> shown) =>
        Task.Run<(OutlookStatus Status, IReadOnlyList<int> Counts)?>(() =>
        {
            try
            {
                int optOuts = Volatile.Read(ref outlookOptOuts);
                Func<bool> consent = () =>
                    new SettingsStore(notes.Root).ReadOutlook() && optOuts == Volatile.Read(ref outlookOptOuts);
                if (!OutlookOn(consent))
                {
                    return (OutlookStatus.Off, []);
                }

                DateTime nowUtc = DateTime.SpecifyKind(utcNow(), DateTimeKind.Utc);
                OutlookCall<int>? call;
                lock (outlookGate)
                {
                    if (!outlookMonths.TryGetValue(start, out call) || !call.Usable(nowUtc))
                    {
                        call = shown()
                            ? StartTracked(nowUtc, () => outlook.Month(start, MonthGrid.Days, calendar.Zone), consent)
                            : null;
                        if (call is null)
                        {
                            return null;
                        }

                        // Paging through many months keeps only those that can still be used.
                        foreach (DateOnly old in outlookMonths.Where(m => !m.Value.Usable(nowUtc)).Select(m => m.Key).ToList())
                        {
                            outlookMonths.Remove(old);
                        }

                        outlookMonths[start] = call;
                    }
                }

                return Finish(call, consent);
            }
            catch (Exception)
            {
                return (OutlookStatus.Failed, []);
            }
        });

    /// <summary>
    /// The notes related to the appointments of <paramref name="day"/> whose title is ordinally
    /// <paramref name="title"/> (<see cref="MeetingPrep"/> with no cap, over the title and the union of their
    /// attendees) and their people by role (<see cref="MeetingPeople.For"/>, read before the index), off the calling
    /// thread. Syncs the index under its lock, then reads
    /// <see cref="TagIndex.NoteTags"/> and <see cref="NoteStore.List"/>. Reads only and never throws: an unreadable
    /// index (or note list) gives <see cref="AppointmentPageView.IndexUnreadable"/>. After the index, the series'
    /// earlier meeting notes (job 661, <see cref="MeetingSeries.Earlier"/> over the files, the feed's cached copy and
    /// Outlook when on); a failure there gives none and changes nothing else.
    /// </summary>
    public Task<AppointmentPageView> AppointmentPage(string title, DateOnly day) => Task.Run(() =>
    {
        Appointment? first = null;
        IReadOnlyList<MeetingPerson> people = [];
        try
        {
            List<Appointment> same = ReadDay(day, OutlookDay(day).Items).Appointments
                .Where(a => string.Equals(a.Title, title, StringComparison.Ordinal))
                .ToList();
            first = same.FirstOrDefault();
            people = MeetingPeople.For(same);
            List<string> attendees = same.SelectMany(a => a.Attendees).Distinct(StringComparer.Ordinal).ToList();
            Appointment merged = first is null
                ? new Appointment(title, null, day.ToDateTime(TimeOnly.MinValue), day.ToDateTime(TimeOnly.MinValue), false, attendees)
                : new Appointment(title, first.Location, first.Start, first.End, first.AllDay, attendees);

            IReadOnlyList<(string Note, string Tag)> noteTags;
            IReadOnlyList<NoteInfo> listed;
            IReadOnlyList<NoteTopic> topics;
            lock (indexGate)
            {
                index.Sync(notes);
                noteTags = index.NoteTags();
                listed = notes.List();
                topics = attendees.Count == 0 ? [] : MeetingTopics.For(index.Topics(), index.Aliases(), attendees);
            }

            IReadOnlyList<SeriesNote> earlier;
            try
            {
                // Job 661: the series' earlier meeting notes, from the same sources as NextMeeting (never downloads).
                string? cached = feed?.ReadCache();
                earlier = MeetingSeries.Earlier(listed, same, day, d => ReadDay(d, OutlookDay(d).Items, cached).Appointments);
            }
            catch (Exception)
            {
                earlier = [];
            }

            return new AppointmentPageView(
                title, day, MeetingPrep.Related(merged, listed, noteTags, null), first, false, topics, people, earlier);
        }
        catch (Exception)
        {
            // TagIndexException for a bad context.db; any other failure reads the same, with no exception text shown.
            return new AppointmentPageView(title, day, [], first, true, people: people);
        }
    });

    /// <summary>
    /// The appointments a <c>MeetingTodosPanel</c> works on (job 287), off the calling thread: those of
    /// <paramref name="day"/> (files, the feed's cached copy and Outlook when on, as <see cref="AppointmentPage"/>) whose
    /// title is ordinally <paramref name="title"/>, or, with <paramref name="title"/> <c>null</c>, those whose meeting
    /// note is <paramref name="noteName"/> (<see cref="MeetingNote.IsNoteOf"/>). In the day's order, so the first is the
    /// page's <see cref="AppointmentPageView.First"/>. Reads only, never downloads and never throws: none on a failure.
    /// </summary>
    public Task<IReadOnlyList<Appointment>> MeetingAppointments(DateOnly day, string? title, string? noteName) =>
        Task.Run<IReadOnlyList<Appointment>>(() =>
        {
            try
            {
                return ReadDay(day, OutlookDay(day).Items).Appointments
                    .Where(a => title is not null
                        ? string.Equals(a.Title, title, StringComparison.Ordinal)
                        : noteName is not null && MeetingNote.IsNoteOf(a, noteName))
                    .ToList();
            }
            catch (Exception)
            {
                return [];
            }
        });

    /// <summary>
    /// The day of the meeting note <paramref name="name"/> (<see cref="MeetingNote.DayOf"/>), or <c>null</c> when it
    /// isn't named like one or is <c>null</c>.
    /// </summary>
    internal static DateOnly? MeetingNoteDay(string? name) => name is null ? null : MeetingNote.DayOf(name);

    /// <summary>
    /// The open todos of <see cref="Snapshot"/> tied to one of <paramref name="appointments"/>
    /// (<see cref="MeetingLink.Matches"/>), in <see cref="TodoStore.List"/> order (job 287).
    /// </summary>
    internal IReadOnlyList<TodoItem> MeetingTodos(IReadOnlyList<Appointment> appointments) =>
        (snapshot?.Todos ?? [])
            .Where(t => t.Done is null && t.Meeting is { } link && appointments.Any(link.Matches))
            .ToList();

    /// <summary>
    /// The todos of the other occurrences of the series of <paramref name="appointments"/> (job 1061,
    /// <see cref="MeetingSeriesTodos.Select"/> over <c>todos.json</c> and the archive), off the calling thread: every
    /// open one, the first <paramref name="doneWanted"/> done ones and the count of all done ones. The ids to hint are
    /// those of returned todos whose occurrence is gone (<see cref="HintCheck"/>), checked on at most
    /// <see cref="MaxSeriesHintDays"/> distinct days, those nearest today first. Empty, with nothing read, when no
    /// appointment has a Uid. Reads only, never downloads, never waits for Outlook and never throws.
    /// </summary>
    internal Task<SeriesTodosView> SeriesTodos(IReadOnlyList<Appointment> appointments, int doneWanted) => Task.Run(() =>
    {
        if (MeetingSeriesTodos.Uids(appointments).Count == 0)
        {
            return SeriesTodosView.Empty;
        }

        MeetingSeriesTodosView found;
        bool archiveUnreadable;
        try
        {
            IReadOnlyList<TodoItem> open = todos.List();
            found = MeetingSeriesTodos.Select(open, todos.ListAllDone(out archiveUnreadable), appointments);
        }
        catch (Exception)
        {
            return new SeriesTodosView([], [], 0, new HashSet<Guid>(), todosUnreadable: true, archiveUnreadable: false);
        }

        List<TodoItem> done = found.Done.Take(doneWanted).ToList();
        return new SeriesTodosView(
            found.Open, done, found.Done.Count, SeriesHints([.. found.Open, .. done]), false, archiveUnreadable);
    });

    // The ids of the tied todos whose occurrence is gone, looking at the MaxSeriesHintDays distinct days nearest today
    // (the nearest first, so their Outlook reads start first). Never throws: none on a failure.
    private HashSet<Guid> SeriesHints(IReadOnlyList<TodoItem> tied)
    {
        try
        {
            DateOnly day = today();
            Func<MeetingLink, bool> hinted = HintCheck(day);
            return tied
                .GroupBy(t => t.Meeting!.Day)
                .OrderBy(g => Math.Abs(g.Key.DayNumber - day.DayNumber))
                .Take(MaxSeriesHintDays)
                .SelectMany(g => g)
                .Where(t => hinted(t.Meeting!))
                .Select(t => t.Id)
                .ToHashSet();
        }
        catch (Exception)
        {
            return [];
        }
    }

    /// <summary>
    /// The next occurrence of the meeting <paramref name="todo"/> is tied to (<see cref="MeetingLink.NextOccurrence"/>
    /// over the calendar files, the feed's cached copy and Outlook when on, with the state's clock in the calendar's
    /// zone), off the calling thread. Never downloads and never throws: <c>null</c> when there is none, the todo is
    /// untied, or reading fails.
    /// </summary>
    public Task<Appointment?> NextMeeting(TodoItem todo) => Task.Run(() =>
    {
        try
        {
            if (todo.Meeting is not { } link)
            {
                return null;
            }

            DateTime localNow = LocalNow();
            string? cached = feed?.ReadCache();
            return MeetingLink.NextOccurrence(link, d => ReadDay(d, OutlookDay(d).Items, cached).Appointments, localNow);
        }
        catch (Exception)
        {
            return null;
        }
    });

    /// <summary>
    /// The appointments with a Uid of <paramref name="today"/> through 13 days on (the same sources as
    /// <see cref="NextMeeting"/>), in day order, off the calling thread (job 287). Never throws: none on a failure.
    /// </summary>
    public Task<IReadOnlyList<Appointment>> UpcomingAppointments(DateOnly today) => Task.Run<IReadOnlyList<Appointment>>(() =>
    {
        try
        {
            List<Appointment> found = [];
            string? cached = feed?.ReadCache();
            for (int offset = 0; offset < UpcomingDays; offset++)
            {
                DateOnly day = today.AddDays(offset);
                found.AddRange(ReadDay(day, OutlookDay(day).Items, cached).Appointments
                    .Where(a => MeetingLink.For(a) is not null && DateOnly.FromDateTime(a.Start) == day));
            }

            return found;
        }
        catch (Exception)
        {
            return [];
        }
    });

    /// <summary>
    /// The open topics for the next 1:1 with <paramref name="names"/> (<see cref="MeetingTopics.For"/>) after syncing
    /// the index under its lock, on the calling thread. Reads only and never throws: none when the index can't be read.
    /// </summary>
    internal IReadOnlyList<NoteTopic> TopicsFor(IReadOnlyList<string> names)
    {
        if (names.Count == 0)
        {
            return [];
        }

        try
        {
            lock (indexGate)
            {
                index.Sync(notes);
                return MeetingTopics.For(index.Topics(), index.Aliases(), names);
            }
        }
        catch (Exception)
        {
            return [];
        }
    }

    /// <summary>
    /// The data of the handover note for <paramref name="from"/> to <paramref name="to"/> (job 998,
    /// <see cref="Handover.Read"/>) under the index lock, on the calling thread. Each day comes from the calendar
    /// files, the feed's cached copy and Outlook when it is on (reads only, never downloads); the clock is the
    /// state's, in the calendar's zone. Never throws.
    /// </summary>
    internal HandoverData HandoverFor(DateOnly from, DateOnly to)
    {
        DateTime localNow = LocalNow();
        string? cached = feed?.ReadCache();
        lock (indexGate)
        {
            return Handover.Read(
                index, notes, todos, d => ReadDay(d, OutlookDay(d).Items, cached).Appointments, from, to, localNow);
        }
    }

    /// <summary>
    /// Every review date of the plain notes (<see cref="TagIndex.Reviews"/>, unsorted) after syncing the index under its
    /// lock, on the calling thread, for the morning briefing (job 256). None without a notes folder; <c>null</c> when the
    /// index can't be read. Never throws.
    /// </summary>
    internal IReadOnlyList<NoteReview>? ReviewsForBriefing()
    {
        try
        {
            lock (indexGate)
            {
                if (!Directory.Exists(notes.Root))
                {
                    return [];
                }

                index.Sync(notes);
                return index.Reviews();
            }
        }
        catch (Exception)
        {
            return null;
        }
    }

    // The state's clock as the calendar zone's wall clock.
    private DateTime LocalNow() =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utcNow(), DateTimeKind.Utc), calendar.Zone);

    internal Action<DateOnly>? BeforeJournalDay { get; set; }

    // Runs as a journal opens, after its files are bound (a test can make the open fail).
    internal Action? BeforeJournalOpen { get; set; }

    public Task<(Journal Journal, JournalOutlook Outlook)> OpenJournal() => Task.Run(() => OpenJournal(null));

    internal JournalFiles BindJournalFiles() => new(notes, calendar, feed);

    internal (Journal Journal, JournalOutlook Outlook) OpenJournal(JournalFiles? boundFiles)
    {
        int optOutsAtOpen = Volatile.Read(ref outlookOptOuts);
        JournalFiles files = boundFiles ?? BindJournalFiles();
        // An explicit opt-out also applies to an open journal whose original store has since been moved.
        bool Consent() => files.ReadOutlook() && optOutsAtOpen == Volatile.Read(ref outlookOptOuts);
        try
        {
            BeforeJournalOpen?.Invoke();
            DateOnly day = today();
            DateOnly? localStart = calendar.Oldest(day, files.ReadCache(), files.ReadCalendars());
            (OutlookStatus status, IReadOnlyList<DateOnly> dates) = OutlookOn(Consent) ? JournalHistory(day, Consent) : (OutlookStatus.Off, []);
            JournalOutlook journalOutlook = new(status, dates.Count > 0 ? dates[0] : null, date => JournalOutlookDay(date, Consent));
            return (new Journal(files.ListNotes, files.OpenNote, day, localStart, date =>
            {
                BeforeJournalDay?.Invoke(date);
                return ReadDay(date, journalOutlook.Day(date), files.ReadCache(), files.ReadCalendars()).Appointments;
            }, () => journalOutlook.Oldest, files), journalOutlook);
        }
        catch
        {
            files.Dispose();
            throw;
        }
    }

    private (OutlookStatus Status, IReadOnlyList<DateOnly> Dates) JournalHistory(DateOnly day, Func<bool> consent)
    {
        OutlookCall<DateOnly> call;
        lock (outlookGate)
        {
            if (outlookHistory is { } pending && !pending.Call.Read.IsCompleted && pending.Day == day)
            {
                call = pending.Call;
            }
            else
            {
                // Job 949: any other running tracked read (an earlier day's search too) means TimedOut, no new thread.
                OutlookCall<DateOnly>? started = StartTracked(utcNow(), () => outlook.Oldest(day, calendar.Zone), consent);
                if (started is null)
                {
                    return (OutlookStatus.TimedOut, []);
                }

                call = started;
                outlookHistory = (day, call);
            }
        }
        return Finish(call, consent);
    }

    // A journal's day reads run one at a time and share the one in-flight tracker (job 949) with every other tracked
    // read: while another read runs, a different day gives TimedOut until Outlook returns.
    private (OutlookStatus Status, IReadOnlyList<Appointment> Items) JournalOutlookDay(DateOnly day, Func<bool> consent)
    {
        lock (journalDayGate)
        {
            return OutlookDay(day, consent);
        }
    }

    /// <summary>
    /// The appointments of <paramref name="day"/> for the Teams call check of the reminder tick (job 986): the calendar
    /// files, the feed's cached copy and Outlook's last finished read (<see cref="CachedOutlookDay"/>), on the calling
    /// thread. Never downloads, never waits for Outlook, writes nothing and never throws (nothing on an error).
    /// </summary>
    internal IReadOnlyList<Appointment> CallDay(DateOnly day)
    {
        try
        {
            return ReadDay(day, CachedOutlookDay(day).Items).Appointments;
        }
        catch (Exception)
        {
            return [];
        }
    }

    // The day's appointments from the calendar files, the feed's cached copy and Outlook's; never downloads.
    private CalendarDay ReadDay(DateOnly day, IReadOnlyList<Appointment> fromOutlook) =>
        ReadDay(day, fromOutlook, feed?.ReadCache());

    // ReadDay with the feed's cached text already read (null: no cache).
    private CalendarDay ReadDay(DateOnly day, IReadOnlyList<Appointment> fromOutlook, string? cached,
        IEnumerable<(string Name, string? Text)>? sources = null)
    {
        IReadOnlyList<Appointment> fromFeed = cached is null
            ? []
            : CurrentView.FeedEvents(new CalendarFeedResult(CalendarFeedStatus.Stale, cached), calendar.Zone, day);
        return calendar.Day(day, [.. fromFeed, .. fromOutlook], sources);
    }

    /// <summary>
    /// Forgets every cached Outlook read (also the last finished ones <see cref="Refresh"/> shows), so the next read
    /// asks the source again. Called when the Outlook setting changes. A tracked read that still runs stays tracked
    /// (job 949): <see cref="OutlookBusy"/> stays true and no new read starts until it ends.
    /// </summary>
    public void ForgetOutlook(bool disabled)
    {
        lock (outlookGate)
        {
            if (disabled)
            {
                Interlocked.Increment(ref outlookOptOuts);
            }
            outlookDays = new Dictionary<DateOnly, OutlookCall<Appointment>>();
            outlookShown = new Dictionary<DateOnly, OutlookCall<Appointment>>();
            outlookMonths = new Dictionary<DateOnly, OutlookCall<int>>();
        }
    }

    /// <summary>
    /// Whether Outlook can be read here (<see cref="IOutlookSource.Availability"/>) and whether the setting is on,
    /// off the calling thread. Never throws: an unreadable <c>settings.json</c> reads as off.
    /// </summary>
    public Task<OutlookSettingView> OutlookSetting() => Task.Run(() =>
    {
        OutlookAvailability availability = OutlookAvailability.Unsupported;
        try
        {
            availability = outlook.Availability();
            SettingsStore settings = new SettingsStore(notes.Root);
            return new OutlookSettingView(availability, settings.ReadOutlook(), false)
            {
                MailDigestEnabled = settings.ReadMailDigest(),
                FlaggedMailEnabled = settings.ReadFlaggedMail(),
            };
        }
        catch (Exception)
        {
            return new OutlookSettingView(availability, false, true);
        }
    });

    /// <summary>
    /// The watched screenshot folder (job 260) and whether it exists, off the calling thread. Never creates the folder
    /// and never throws: an unreadable <c>settings.json</c> or <c>screenshots</c> value is
    /// <see cref="ScreenshotFolderKind.Unreadable"/>.
    /// </summary>
    public Task<ScreenshotFolderView> ScreenshotFolderSetting() => Task.Run(() =>
    {
        try
        {
            string? folder = new SettingsStore(notes.Root).ReadScreenshotFolder();
            return folder is null
                ? new ScreenshotFolderView(ScreenshotFolderKind.NotSet, null, false)
                : new ScreenshotFolderView(ScreenshotFolderKind.Set, folder, Directory.Exists(folder));
        }
        catch (Exception)
        {
            return new ScreenshotFolderView(ScreenshotFolderKind.Unreadable, null, false);
        }
    });

    /// <summary>
    /// The backup folder and the time of the last backup (job 1079), off the calling thread. Never throws: an
    /// unreadable <c>settings.json</c> or <c>backup</c> value is <see cref="BackupView.Unreadable"/>.
    /// </summary>
    public Task<BackupView> BackupSetting() => Task.Run(() =>
    {
        try
        {
            BackupSetting? stored = new SettingsStore(notes.Root).ReadBackup();
            return new BackupView(stored?.Folder, stored?.LastUtc, unreadable: false);
        }
        catch (Exception)
        {
            return new BackupView(null, null, unreadable: true);
        }
    });

    /// <summary>
    /// The graph's habits and ticks from <c>habits.json</c> (job 1182), off the calling thread. Never throws: a file
    /// that can't be read is <see cref="HabitsView.UnreadableFile"/>.
    /// </summary>
    public Task<HabitsView> Habits() => Task.Run(() =>
    {
        try
        {
            HabitFile file = new HabitStore(notes.Root).Read();
            return new HabitsView(file.Active, file.Ticks, unreadable: false);
        }
        catch (Exception)
        {
            return HabitsView.UnreadableFile;
        }
    });

    /// <summary>
    /// Whether a pasted link's page may be downloaded for its title (<c>"paste":{"fetchTitles":true}</c>), off the
    /// calling thread. Never throws: a missing or unreadable <c>settings.json</c> reads as off.
    /// </summary>
    public Task<bool> FetchTitlesSetting() => Task.Run(FetchTitlesOn);

    /// <summary>
    /// Whether a Teams call's start raises a notification (job 986, <c>"calls":{"notify":true}</c>), off the calling
    /// thread. Never throws: a missing or unreadable <c>settings.json</c> reads as off.
    /// </summary>
    public Task<bool> CallNotifySetting() => Task.Run(() =>
    {
        try
        {
            return new SettingsStore(notes.Root).ReadCallNotify();
        }
        catch (Exception)
        {
            return false;
        }
    });

    /// <summary>
    /// The On this day setting (job 1005, <c>"onThisDay":{"banner":…}</c>), off the calling thread. Never throws: a
    /// missing, broken or unreadable <c>settings.json</c> gives <see cref="OnThisDayBannerChoice.Daily"/> and no date.
    /// </summary>
    public Task<OnThisDaySetting> OnThisDaySetting() => Task.Run(() =>
    {
        try
        {
            return new SettingsStore(notes.Root).ReadOnThisDay();
        }
        catch (Exception)
        {
            return new OnThisDaySetting(OnThisDayBannerChoice.Daily, null);
        }
    });

    /// <summary>The user's answer to thinning out note versions by age (job 1092), off the calling thread. Never throws.</summary>
    public Task<ThinByAgeAnswer> ThinByAgeSetting() => Task.Run(() =>
    {
        try
        {
            return new SettingsStore(notes.Root).ReadThinByAge() switch
            {
                true => ThinByAgeAnswer.Agreed,
                false => ThinByAgeAnswer.Declined,
                null => ThinByAgeAnswer.NotAnswered,
            };
        }
        catch (Exception)
        {
            return ThinByAgeAnswer.Unreadable;
        }
    });

    /// <summary>
    /// What thinning by age would remove now, per note (plain notes, subpages and sensitive notes, open or locked), off
    /// the calling thread. Reads file names and lengths only and never asks the key store. <c>null</c> when the notes
    /// can't be listed.
    /// </summary>
    public Task<HistoryThinPreview?> PreviewHistoryThinning() => Task.Run(() =>
    {
        try
        {
            return HistoryThinPreview.Of(HistoryStore.Thinnable());
        }
        catch (Exception)
        {
            return null;
        }
    });

    /// <summary>
    /// The saved theme (job 341, <c>"appearance":{"theme":…}</c>), off the calling thread. Never throws: a missing,
    /// broken or unreadable <c>settings.json</c> gives <see cref="AppTheme.System"/>.
    /// </summary>
    public Task<AppTheme> ThemeSetting() => Task.Run(ThemeNow);

    private AppTheme ThemeNow()
    {
        try
        {
            return new SettingsStore(notes.Root).ReadTheme();
        }
        catch (Exception)
        {
            return AppTheme.System;
        }
    }

    /// <summary>
    /// The chosen theme as the window shows it (job 579), off the calling thread: the stored choice and, for a custom
    /// one, its theme file. Never throws: an unreadable <c>settings.json</c> gives System, and a custom theme whose file
    /// is gone or can't be read shows System with no overrides.
    /// </summary>
    public Task<ResolvedTheme> ChosenTheme() => Task.Run(ChosenThemeNow);

    private ResolvedTheme ChosenThemeNow()
    {
        ThemeChoice stored;
        try
        {
            stored = new SettingsStore(notes.Root).ReadThemeChoice();
        }
        catch (Exception)
        {
            stored = ThemeChoice.Of(AppTheme.System);
        }

        try
        {
            return new ThemeStore(notes.Root).Resolve(stored);
        }
        catch (Exception)
        {
            return new ResolvedTheme(stored, null);
        }
    }

    /// <summary>
    /// The custom themes in <c>themes/</c> (job 579), sorted by name, at most <see cref="ThemeStore.MaxThemes"/>, off
    /// the calling thread. Never throws: a folder that can't be read lists nothing.
    /// </summary>
    public Task<IReadOnlyList<CustomTheme>> ThemeList() => Task.Run(ThemeListNow);

    private IReadOnlyList<CustomTheme> ThemeListNow()
    {
        try
        {
            return new ThemeStore(notes.Root).List();
        }
        catch (Exception)
        {
            return [];
        }
    }

    /// <summary>
    /// The saved sidebar layout (job 490, <c>"sidebars"</c> in <c>settings.json</c>), off the calling thread. Never
    /// throws: a missing, broken or unreadable <c>settings.json</c> gives <see cref="SidebarLayout.Default"/>.
    /// </summary>
    public Task<SidebarLayout> SidebarSetting() => Task.Run(SidebarsNow);

    /// <summary>
    /// The saved layout (jobs 806 and 1156, <c>"split"</c> in <c>settings.json</c>), read on the calling thread so the
    /// window can restore it before its first render. Never throws: a missing, broken or unreadable
    /// <c>settings.json</c> gives null (a start without a layout).
    /// </summary>
    public SplitLayout? SplitSetting()
    {
        try
        {
            return new SettingsStore(notes.Root).ReadSplit();
        }
        catch (Exception)
        {
            return null;
        }
    }

    private SidebarLayout SidebarsNow()
    {
        try
        {
            return new SettingsStore(notes.Root).ReadSidebars();
        }
        catch (Exception)
        {
            return SidebarLayout.Default;
        }
    }

    /// <summary>
    /// The folded sections of the left notes sidebar (job 696, <c>"sidebarFolds"</c> in <c>settings.json</c>), off the
    /// calling thread. Never throws: a missing, broken or unreadable <c>settings.json</c> gives none folded.
    /// </summary>
    public Task<IReadOnlySet<SidebarSection>> SidebarFolds() => Task.Run(SidebarFoldsNow);

    private IReadOnlySet<SidebarSection> SidebarFoldsNow()
    {
        try
        {
            return new SettingsStore(notes.Root).ReadSidebarFolds();
        }
        catch (Exception)
        {
            return new HashSet<SidebarSection>();
        }
    }

    /// <summary>
    /// The saved key bindings (job 688, <c>"keyBindings"</c> in <c>settings.json</c>), off the calling thread. Never
    /// throws: a missing, broken or unreadable <c>settings.json</c> gives <see cref="KeyBindingMap.Default"/>.
    /// </summary>
    public Task<KeyBindingMap> KeyBindingSetting() => Task.Run(KeyBindingsNow);

    private KeyBindingMap KeyBindingsNow()
    {
        try
        {
            return new SettingsStore(notes.Root).ReadKeyBindings();
        }
        catch (Exception)
        {
            return KeyBindingMap.Default;
        }
    }

    /// <summary>
    /// The page title for a link pasted into a plain note, or <c>null</c>. Asks the page-title source (once) only when
    /// the setting is on; with it off (or unreadable), without a source or once <paramref name="token"/> is cancelled,
    /// nothing is requested. Never throws.
    /// </summary>
    public async Task<string?> PageTitle(string url, CancellationToken token)
    {
        try
        {
            if (pageTitles is null || !await FetchTitlesSetting().ConfigureAwait(false) || token.IsCancellationRequested)
            {
                return null;
            }

            return await pageTitles.FetchAsync(url, token).ConfigureAwait(false);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private bool FetchTitlesOn()
    {
        try
        {
            return new SettingsStore(notes.Root).ReadFetchTitles();
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Whether Outlook can be read here; reads no calendar data and never throws.</summary>
    public OutlookAvailability ReadOutlookAvailability()
    {
        try
        {
            return outlook.Availability();
        }
        catch (Exception)
        {
            return OutlookAvailability.Unsupported;
        }
    }

    /// <summary>The days of Inbox mail the Mail digest reads.</summary>
    public const int MailDigestDays = 7;

    /// <summary>The most Inbox mails the Mail digest reads.</summary>
    public const int MailDigestMax = 200;

    /// <summary>
    /// Whether the Mail digest may read Outlook (job 286): its own setting and the Outlook setting are on and Outlook
    /// can be read here. Off the calling thread; never throws (an unreadable <c>settings.json</c> is off).
    /// </summary>
    public Task<bool> MailDigestOn() => Task.Run(MailOn);

    /// <summary>
    /// Reads the Inbox mail of the last <see cref="MailDigestDays"/> days (at most <see cref="MailDigestMax"/>),
    /// bounded by <see cref="OutlookTimeout"/>, and returns its suggestions without those accepted or dismissed in
    /// this session. With the digest off, nothing is asked. Off the calling thread, never cached, never throws. A
    /// tracked read (job 949): while another tracked read runs it gives TimedOut at once and asks nothing, and a read
    /// that timed out keeps <see cref="OutlookBusy"/> true until the call ends.
    /// </summary>
    public Task<MailDigestView> MailDigest() => Task.Run(() =>
    {
        try
        {
            if (!MailOn())
            {
                return new MailDigestView(OutlookStatus.Off, []);
            }

            DateTime nowUtc = DateTime.SpecifyKind(utcNow(), DateTimeKind.Utc);
            DateTime sinceUtc = nowUtc.AddDays(-MailDigestDays);
            OutlookCall<MailMessage>? call;
            lock (outlookGate)
            {
                call = StartTracked(nowUtc, () => outlook.RecentMail(sinceUtc, MailDigestMax), null);
            }

            if (call is null)
            {
                return new MailDigestView(OutlookStatus.TimedOut, []);
            }

            (OutlookStatus status, IReadOnlyList<MailMessage> mails) = Finish(call);
            if (status != OutlookStatus.Ok)
            {
                return new MailDigestView(status, []);
            }

            return new MailDigestView(OutlookStatus.Ok, Context.MailDigest.Suggest(mails, today(), IsMailHidden));
        }
        catch (Exception)
        {
            return new MailDigestView(OutlookStatus.Failed, []);
        }
    });

    /// <summary>The most flagged Inbox mails one <see cref="FlaggedMail"/> read asks for.</summary>
    public const int FlaggedMailMax = 200;

    /// <summary>
    /// Whether flagged mail may be read (job 1004): the <c>flaggedMail</c> setting and the Outlook setting are on and
    /// Outlook can be read here. Off the calling thread; never throws (an unreadable <c>settings.json</c> is off).
    /// </summary>
    public Task<bool> FlaggedMailOn() => Task.Run(FlaggedOn);

    /// <summary>
    /// Reads the flagged Inbox mails (at most <see cref="FlaggedMailMax"/>, <see cref="IOutlookSource.FlaggedMail"/>),
    /// bounded by <see cref="OutlookTimeout"/>. With flagged mail off nothing is asked (Off). Off the calling thread,
    /// never cached, never throws. A tracked read (job 949): while another tracked read runs it gives TimedOut at once
    /// and asks nothing, and a read that timed out keeps <see cref="OutlookBusy"/> true until the call ends.
    /// </summary>
    public Task<(OutlookStatus Status, IReadOnlyList<FlaggedMail> Mails)> FlaggedMail() => Task.Run(() =>
    {
        try
        {
            if (!FlaggedOn())
            {
                return (OutlookStatus.Off, (IReadOnlyList<FlaggedMail>)[]);
            }

            DateTime nowUtc = DateTime.SpecifyKind(utcNow(), DateTimeKind.Utc);
            OutlookCall<FlaggedMail>? call;
            lock (outlookGate)
            {
                call = StartTracked(nowUtc, () => outlook.FlaggedMail(FlaggedMailMax), null);
            }

            if (call is null)
            {
                return (OutlookStatus.TimedOut, (IReadOnlyList<FlaggedMail>)[]);
            }

            return Finish(call);
        }
        catch (Exception)
        {
            return (OutlookStatus.Failed, (IReadOnlyList<FlaggedMail>)[]);
        }
    });

    private bool FlaggedOn()
    {
        try
        {
            return new SettingsStore(notes.Root).ReadFlaggedMail() && OutlookOn();
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Leaves <paramref name="suggestion"/> out of every later <see cref="MailDigest"/> in this session.</summary>
    public void HideMailSuggestion(MailSuggestion suggestion)
    {
        lock (mailGate)
        {
            hiddenMail[MailSuggestionKey.Of(suggestion)] = true;
        }
    }

    private bool IsMailHidden(MailSuggestion suggestion)
    {
        lock (mailGate)
        {
            return hiddenMail.ContainsKey(MailSuggestionKey.Of(suggestion));
        }
    }

    private bool MailOn()
    {
        try
        {
            return new SettingsStore(notes.Root).ReadMailDigest() && OutlookOn();
        }
        catch (Exception)
        {
            return false;
        }
    }

    // Outlook is read only when the setting is on and the source can read it; an unreadable settings.json is off.
    private bool OutlookOn(Func<bool>? journalConsent = null)
    {
        try
        {
            bool enabled = journalConsent?.Invoke() ?? new SettingsStore(notes.Root).ReadOutlook();
            return enabled && outlook.Availability() == OutlookAvailability.Available;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Outlook's appointments of <paramref name="day"/> for the morning briefing (job 605): <see cref="OutlookDay"/>
    /// itself (the setting, the cache and <see cref="OutlookTimeout"/>), on the calling thread; Off and nothing asked
    /// when Outlook is off. Never throws.
    /// </summary>
    internal (OutlookStatus Status, IReadOnlyList<Appointment> Items) OutlookForBriefing(DateOnly day) => OutlookDay(day);

    // Outlook's appointments of the day, through the cache, waiting at most OutlookTimeout; Off and nothing asked when
    // Outlook is off. A running read of the same day is joined; while any other tracked read runs (job 949), a day
    // with no usable entry gives TimedOut at once, with no source call and no new thread. Never throws.
    private (OutlookStatus Status, IReadOnlyList<Appointment> Items) OutlookDay(DateOnly day, Func<bool>? journalConsent = null)
    {
        try
        {
            if (!OutlookOn(journalConsent))
            {
                return (OutlookStatus.Off, []);
            }

            DateTime nowUtc = DateTime.SpecifyKind(utcNow(), DateTimeKind.Utc);
            TimeZoneInfo zone = calendar.Zone;
            OutlookCall<Appointment> call;
            lock (outlookGate)
            {
                if (!outlookDays.TryGetValue(day, out OutlookCall<Appointment>? cached) || !cached.Usable(nowUtc))
                {
                    cached = StartDay(day, nowUtc, zone, journalConsent);
                    if (cached is null)
                    {
                        return (OutlookStatus.TimedOut, []);
                    }
                }

                call = cached;
            }

            return Finish(call, journalConsent);
        }
        catch (Exception)
        {
            return (OutlookStatus.Failed, []);
        }
    }

    // Job 949: the cache-only lookup of Build and HintCheck, which never waits for Outlook. It gives the last
    // finished read of the day (also one older than OutlookCacheAge while a newer read runs), or TimedOut with no
    // items when none has finished. When the day has no usable entry and no tracked read runs, it starts that read
    // without waiting; the read's end refreshes. Off and nothing asked when Outlook is off. Never throws.
    private (OutlookStatus Status, IReadOnlyList<Appointment> Items) CachedOutlookDay(DateOnly day)
    {
        try
        {
            if (!OutlookOn())
            {
                return (OutlookStatus.Off, []);
            }

            DateTime nowUtc = DateTime.SpecifyKind(utcNow(), DateTimeKind.Utc);
            TimeZoneInfo zone = calendar.Zone;
            OutlookCall<Appointment>? shown;
            lock (outlookGate)
            {
                if (!outlookDays.TryGetValue(day, out OutlookCall<Appointment>? latest) || !latest.Usable(nowUtc))
                {
                    _ = StartDay(day, nowUtc, zone, null);
                }

                shown = outlookDays.TryGetValue(day, out OutlookCall<Appointment>? current) && current.Read.IsCompleted
                    ? current
                    : outlookShown.GetValueOrDefault(day);
            }

            return shown is null ? (OutlookStatus.TimedOut, []) : Answer(shown.Read.Result);
        }
        catch (Exception)
        {
            return (OutlookStatus.Failed, []);
        }
    }

    // Under outlookGate: starts the day's read as the tracked read and caches it, keeping the day's last finished read
    // for CachedOutlookDay while the new one runs; null (nothing started) while another tracked read runs.
    private OutlookCall<Appointment>? StartDay(DateOnly day, DateTime nowUtc, TimeZoneInfo zone, Func<bool>? journalConsent)
    {
        OutlookCall<Appointment>? started = StartTracked(nowUtc, () => outlook.Appointments(day, zone), journalConsent);
        if (started is null)
        {
            return null;
        }

        if (outlookDays.TryGetValue(day, out OutlookCall<Appointment>? earlier) && earlier.Read.IsCompleted)
        {
            outlookShown[day] = earlier;
        }

        outlookDays[day] = started;
        return started;
    }

    // Job 949, under outlookGate: starts read as the one tracked Outlook read, or returns null (no source call, no
    // thread) while another tracked read runs. The read clears the tracker in its own body, before its result is
    // visible, and its end calls Refresh once, so the panels and the snapshot pick up the answer.
    private OutlookCall<T>? StartTracked<T>(DateTime startedUtc, Func<OutlookRead<T>> read, Func<bool>? journalConsent)
    {
        if (outlookInFlight is not null)
        {
            return null;
        }

        object token = new();
        outlookInFlight = token;
        OutlookCall<T> call;
        try
        {
            call = Start(startedUtc, read, journalConsent, token);
        }
        catch
        {
            outlookInFlight = null;
            throw;
        }

        outlookFollowUp = call.Read.ContinueWith(
            _ => RefreshAfterOutlook(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
        return call;
    }

    // The follow-up refresh of a tracked read that ended; never throws. Before the first refresh there is no snapshot to
    // update (and that first refresh reads the cache), so nothing is built then.
    private Task RefreshAfterOutlook()
    {
        try
        {
            lock (gate)
            {
                if (snapshot is null && running is null)
                {
                    return Task.CompletedTask;
                }
            }

            return Refresh();
        }
        catch (Exception)
        {
            return Task.CompletedTask;
        }
    }

    // One source call on its own thread (it may block on Outlook or its security prompt for long, so it neither waits
    // for nor holds a pool thread); a call that throws reads as Failed. A tracked call (job 949) clears its token from
    // the tracker before it returns.
    private OutlookCall<T> Start<T>(
        DateTime startedUtc, Func<OutlookRead<T>> read, Func<bool>? journalConsent = null, object? tracked = null) =>
        new(startedUtc, Task.Factory.StartNew(
            () =>
            {
                try
                {
                    // Consent can be withdrawn after this read is queued.
                    return journalConsent is null || journalConsent() ? read() : new OutlookRead<T>(OutlookReadKind.Off);
                }
                catch (Exception)
                {
                    return new OutlookRead<T>(OutlookReadKind.Failed);
                }
                finally
                {
                    if (tracked is not null)
                    {
                        lock (outlookGate)
                        {
                            if (ReferenceEquals(outlookInFlight, tracked))
                            {
                                outlookInFlight = null;
                            }
                        }
                    }
                }
            },
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            OutlookScheduler));

    // Waits for the call at most OutlookTimeout; the call itself keeps running and stays cached while it does. A tracked
    // call that timed out keeps OutlookBusy true until it ends (job 949), and its end refreshes.
    private (OutlookStatus Status, IReadOnlyList<T> Items) Finish<T>(OutlookCall<T> call, Func<bool>? journalConsent = null)
    {
        bool completed = call.Read.Wait(OutlookTimeout);
        // A source call may have been running when the user turned Outlook off.
        if (journalConsent is not null && !journalConsent())
        {
            return (OutlookStatus.Off, []);
        }
        if (!completed)
        {
            return (OutlookStatus.TimedOut, []);
        }

        return Answer(call.Read.Result);
    }

    // A finished read as its status and items.
    private static (OutlookStatus Status, IReadOnlyList<T> Items) Answer<T>(OutlookRead<T> read) =>
        read.Kind switch
        {
            OutlookReadKind.Off => (OutlookStatus.Off, []),
            OutlookReadKind.Ok => (OutlookStatus.Ok, read.Items),
            OutlookReadKind.NotRunning => (OutlookStatus.NotRunning, []),
            OutlookReadKind.Denied => (OutlookStatus.Denied, []),
            _ => (OutlookStatus.Failed, []),
        };

    // One suggestion as the session remembers it: its kind and text and the mail it came from.
    private sealed record MailSuggestionKey(
        MailSuggestionKind Kind, string Text, string Sender, string Subject, DateTime Received)
    {
        public static MailSuggestionKey Of(MailSuggestion s) =>
            new(s.Kind, s.Text, s.Source.Sender, s.Source.Subject, s.Source.Received);
    }

    // One Outlook source call and when it started. A call still running is shared; a finished one is kept for
    // OutlookCacheAge.
    private sealed class OutlookCall<T>
    {
        public OutlookCall(DateTime startedUtc, Task<OutlookRead<T>> read)
        {
            StartedUtc = startedUtc;
            Read = read;
        }

        public DateTime StartedUtc { get; }

        public Task<OutlookRead<T>> Read { get; }

        public bool Usable(DateTime nowUtc)
        {
            if (!Read.IsCompleted)
            {
                return true;
            }

            // Off is unusable: it only comes from a journal-consent read today, so the follow-up refresh cannot loop.
            TimeSpan age = nowUtc - StartedUtc;
            return Read.Result.Kind != OutlookReadKind.Off && age >= TimeSpan.Zero && age < OutlookCacheAge;
        }
    }

    /// <summary>
    /// The inbox lines to triage for today (<see cref="InboxTriage.Items"/> over the plain <c>inbox</c> note read through
    /// <see cref="NoteStore.ReadForEdit"/>), off the calling thread. A missing inbox is an empty queue; a sensitive inbox
    /// is <see cref="TriageKind.Sensitive"/> without any key-store call. Reads only and never throws.
    /// </summary>
    public Task<TriageView> Triage() => Task.Run(() =>
    {
        DateOnly day = today();
        try
        {
            if (notes.TryFindSensitive(Inbox.NoteName, out _))
            {
                return new TriageView(TriageKind.Sensitive, InboxQueue.Empty, day);
            }

            if (!notes.TryFind(Inbox.NoteName, out NoteInfo? found) || found is null)
            {
                return new TriageView(TriageKind.Shown, InboxQueue.Empty, day);
            }

            return new TriageView(TriageKind.Shown, InboxTriage.Items(notes.ReadForEdit(found).Text, day), day);
        }
        catch (Exception)
        {
            return new TriageView(TriageKind.Unreadable, InboxQueue.Empty, day);
        }
    });

    /// <summary>
    /// The weekly review (<see cref="ReviewView.Build"/>) for today: the notes changed and the todos done in the last 7
    /// days, the overdue todos and the next 7 days' appointments, off the calling thread. It never opens
    /// <c>context.db</c> and never throws: any failure gives an empty view with <see cref="ReviewView.TodosUnreadable"/>
    /// and <see cref="ReviewView.DoneLogUnreadable"/> set.
    /// </summary>
    public Task<ReviewView> Review() => Task.Run(() =>
    {
        DateOnly day = today();
        try
        {
            return ReviewView.Build(notes, todos, calendar, feed, day);
        }
        catch (Exception)
        {
            return new ReviewView(
                day.AddDays(-(ReviewView.WindowDays - 1)),
                day,
                calendar.Zone,
                [],
                true,
                [],
                true,
                [],
                [],
                calendar.Folder,
                [],
                CalendarFeedStatus.NotConfigured,
                null,
                null);
        }
    });

    /// <summary>
    /// The done log grouped by week (<see cref="DoneLogView.Build"/>), off the calling thread. Reads only, never opens
    /// <c>context.db</c> and never throws: any failure gives an empty view with <see cref="DoneLogView.Unreadable"/>.
    /// </summary>
    public Task<DoneLogView> DoneWeeks() => Task.Run(() =>
    {
        try
        {
            return DoneLogView.Build(notes);
        }
        catch (Exception)
        {
            return new DoneLogView([], true);
        }
    });

    /// <summary>How many closed note todos <see cref="RecordClosedNote"/> keeps (job 683).</summary>
    public const int MaxClosedSources = 20;

    /// <summary>
    /// Job 683: remembers a note todo the desktop just closed, newest first, so <see cref="LastClosed()"/> can open its
    /// note at its line. Kept in memory only (at most <see cref="MaxClosedSources"/>), never written to disk.
    /// </summary>
    public void RecordClosedNote(ClosedNoteSource source)
    {
        lock (closedGate)
        {
            closedSources.Insert(0, source);
            if (closedSources.Count > MaxClosedSources)
            {
                closedSources.RemoveRange(MaxClosedSources, closedSources.Count - MaxClosedSources);
            }
        }
    }

    /// <summary>
    /// Forgets <paramref name="source"/> again (job 1077): its Done was undone and its log line removed, so an equal
    /// line written later never opens that note.
    /// </summary>
    public void ForgetClosedNote(ClosedNoteSource source)
    {
        lock (closedGate)
        {
            closedSources.Remove(source);
        }
    }

    /// <summary>
    /// Job 683: the tasks closed most recently (<see cref="Context.LastClosed.Build"/> over the done log and the note
    /// todos closed in this session), off the calling thread. Reads only, never opens <c>context.db</c> and never
    /// throws: any failure gives an empty view with <see cref="LastClosedView.Unreadable"/>.
    /// </summary>
    public Task<LastClosedView> LastClosed() => Task.Run(() =>
    {
        try
        {
            DoneLogView log = DoneLogView.Build(notes);
            if (log.Unreadable)
            {
                return new LastClosedView([], true);
            }

            List<ClosedNoteSource> sources;
            lock (closedGate)
            {
                sources = [.. closedSources];
            }

            return Context.LastClosed.Build(log.Entries, sources, NoteExists);
        }
        catch (Exception)
        {
            return new LastClosedView([], true);
        }
    });

    // True when a plain note is called exactly name (job 683: a closed note todo's note still exists).
    private bool NoteExists(string name) =>
        notes.TryFind(name, out NoteInfo? match) && match is not null
        && string.Equals(match.Name, name, StringComparison.Ordinal);

    /// <summary>
    /// The notes with the attribute <paramref name="key"/><c>::</c> <paramref name="value"/> (<see cref="FindView.Build"/>)
    /// after syncing the index, off the calling thread. Reads only and never throws: any failure gives the
    /// <see cref="FindViewKind.IndexUnreadable"/> view.
    /// </summary>
    public Task<FindView> Find(string key, string value) => Task.Run(() =>
    {
        try
        {
            lock (indexGate)
            {
                return FindView.Build(index, notes, key, value);
            }
        }
        catch (Exception)
        {
            return new FindView(FindViewKind.IndexUnreadable, string.Empty, string.Empty, []);
        }
    });

    /// <summary>
    /// The plain notes that match the tag filter <paramref name="text"/> (<see cref="TagFilterView.Build"/>) after
    /// syncing the index, off the calling thread. Reads only and never throws: any failure gives the
    /// <see cref="TagFilterViewKind.IndexUnreadable"/> view.
    /// </summary>
    public Task<TagFilterView> TagFilter(string text) => Task.Run(() =>
    {
        try
        {
            lock (indexGate)
            {
                return TagFilterView.Build(index, notes, text);
            }
        }
        catch (Exception)
        {
            return new TagFilterView(TagFilterViewKind.IndexUnreadable, string.Empty, []);
        }
    });

    /// <summary>
    /// The notes whose text contains <paramref name="text"/> (job 379), limited to the inclusive range
    /// <paramref name="from"/>..<paramref name="to"/> (either may be <c>null</c>), through
    /// <see cref="SearchView.Build(TagIndex, NoteStore, string, DateOnly?, DateOnly?, TimeZoneInfo)"/> with
    /// <see cref="Zone"/>, after syncing the index, off the calling thread. Reads only and never
    /// throws: any failure gives the <see cref="SearchViewKind.IndexUnreadable"/> view.
    /// </summary>
    public Task<SearchView> Search(string text, DateOnly? from = null, DateOnly? to = null) => Task.Run(() =>
    {
        try
        {
            lock (indexGate)
            {
                return SearchView.Build(index, notes, text, from, to, calendar.Zone);
            }
        }
        catch (Exception)
        {
            return new SearchView(SearchViewKind.IndexUnreadable, string.Empty, []);
        }
    });

    /// <summary>
    /// Whether the last numbering found no decision numbers left (job 343): its markers stayed as typed. Main shows it
    /// until a later numbering gets numbers again.
    /// </summary>
    public bool DecisionNumbersRanOut => Volatile.Read(ref decisionNumbersRanOut) != 0;

    /// <summary>
    /// Whether the last try to read or create <c>decision-folder.json</c> failed (job 349): nothing is numbered, and Main
    /// shows the red <see cref="DecisionFolder.UnreadableText"/> line.
    /// </summary>
    public bool DecisionFolderUnreadable => Volatile.Read(ref decisionFolderUnreadable) != 0;

    /// <summary>The random source of a new folder prefix (job 349); tests set it. Cryptographic by default.</summary>
    internal Func<int, int>? DecisionRandom { get; init; }

    /// <summary>The GUID source of a new folder id (job 349); tests set it. <see cref="Guid.NewGuid"/> by default.</summary>
    internal Func<Guid>? DecisionGuid { get; init; }

    /// <summary>
    /// Whether the last try to read or write <c>decision-numbers.json</c> failed (job 1110): nothing is numbered, and Main
    /// shows the red <see cref="DecisionNumberFile.UnreadableText"/> line.
    /// </summary>
    public bool DecisionNumbersUnreadable => Volatile.Read(ref decisionNumbersUnreadable) != 0;

    /// <summary>
    /// The data folder's decision id (job 349, <see cref="DecisionNumbering.EnsureFolder"/>): read, or made on the first
    /// call. Read again every time, as another process may have taken a new prefix. <c>null</c> (and
    /// <see cref="DecisionFolderUnreadable"/>) when the file can't be read or made. Under the index lock.
    /// </summary>
    internal DecisionFolder? LoadDecisionFolder() =>
        WithDecisionFiles(
            refused => DecisionNumbering.EnsureFolder(index, notes, DecisionRandom, DecisionGuid, refused), numbers: false);

    // Runs numbering work under the index lock and keeps the two red lines by the file it was refused by, if any. The one
    // for decision-numbers.json goes only when the work uses that file (numbers) and got past decision-folder.json.
    private T WithDecisionFiles<T>(Func<Action<string>, T> work, bool numbers = true)
    {
        lock (indexGate)
        {
            string? unusable = null;
            T result = work(file => unusable = file);
            Volatile.Write(ref decisionFolderUnreadable, unusable == DecisionFolder.FileName ? 1 : 0);
            if (unusable == DecisionNumberFile.FileName)
            {
                Volatile.Write(ref decisionNumbersUnreadable, 1);
            }
            else if (numbers && unusable is null)
            {
                Volatile.Write(ref decisionNumbersUnreadable, 0);
            }

            return result;
        }
    }

    /// <summary>
    /// The data folder's decision id for a read: <see cref="DecisionFolder.Read"/> without creating the file (opening a
    /// note writes nothing). <c>null</c> when there is none or it can't be read.
    /// </summary>
    private DecisionFolder? PeekDecisionFolder()
    {
        try
        {
            return DecisionFolder.Read(notes.Root);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Job 349: numbers the <c>!d</c> and <c>?d</c> markers of the plain note <paramref name="note"/>'s new
    /// <paramref name="text"/> with the folder's prefix through <see cref="DecisionNumbering.Number"/>, under the index
    /// lock. With no numbers left the markers stay as typed (<see cref="DecisionEdits.Unnumbered"/>,
    /// <see cref="DecisionNumbersRanOut"/>). <c>null</c> when there is nothing to tell, the folder id can't be read, or
    /// anything fails: the note is then saved as typed.
    /// </summary>
    internal DecisionEdits? NumberDecisions(string note, string text)
    {
        // A text without a decision (as page?d=1) uses neither file, so it leaves the red lines as they are.
        if (!DecisionParser.MayHaveMarker(text) || DecisionParser.Parse(text).Count == 0)
        {
            return null;
        }

        try
        {
            DecisionEdits? edits = WithDecisionFiles(refused =>
                DecisionNumbering.EnsureFolder(index, notes, DecisionRandom, DecisionGuid, refused) is { } folder
                    ? DecisionNumbering.Number(index, notes, folder, note, text, DecisionRandom, refused)
                    : null);

            NoteRanOut(edits);
            return edits;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Job 1110: right after a save wrote <paramref name="text"/>, records its newly decided numbers
    /// (<see cref="DecisionNumbering.RecordSaved"/>), except while a decision file can't be used: nothing was numbered
    /// then. Never throws.
    /// </summary>
    internal void RecordSavedDecisions(string text)
    {
        if (!DecisionParser.MayHaveMarker(text) || DecisionFolderUnreadable || DecisionNumbersUnreadable)
        {
            return;
        }

        try
        {
            WithDecisionFiles(refused =>
            {
                DecisionNumbering.RecordSaved(index, notes, text, refused);
                return 0;
            });
        }
        catch (Exception)
        {
            // Left to the next numbering.
        }
    }

    /// <summary>
    /// Job 1110: before the app writes <paramref name="text"/> with other notes' markers into the plain note
    /// <paramref name="name"/> without a save (<see cref="DecisionNumbering.JoinPasted"/>). Never throws.
    /// </summary>
    internal void JoinPastedDecisions(string name, string text)
    {
        lock (indexGate)
        {
            DecisionNumbering.JoinPasted(index, notes, name, text);
        }
    }

    /// <summary>
    /// Job 349: after a write that was not a save, numbers the plain note <paramref name="name"/> in a second write
    /// (<see cref="DecisionNumbering.NumberWritten(TagIndex, NoteStore, NoteHistory, Func{DecisionFolder}, string, out DecisionEdits?, Func{int, int}, Action{string})"/>;
    /// the folder id is loaded only for a note with a marker; job 351: its previous bytes kept in <see cref="HistoryStore"/>)
    /// under the index lock, keeping <see cref="DecisionNumbersRanOut"/> like a save. Never throws.
    /// </summary>
    internal void NumberWritten(string name)
    {
        try
        {
            NoteHistory history = HistoryStore;
            DecisionEdits? edits = null;
            lock (indexGate)
            {
                // The red lines change only for a note with a marker: another one asks for no decision file.
                bool asked = false;
                string? unusable = null;
                DecisionNumbering.NumberWritten(
                    index,
                    notes,
                    history,
                    () =>
                    {
                        asked = true;
                        return DecisionNumbering.EnsureFolder(index, notes, DecisionRandom, DecisionGuid, file => unusable = file);
                    },
                    name,
                    out edits,
                    DecisionRandom,
                    file => unusable = file);
                if (asked)
                {
                    WithDecisionFiles(refused =>
                    {
                        if (unusable is not null)
                        {
                            refused(unusable);
                        }

                        return 0;
                    });
                }
            }

            NoteRanOut(edits);
        }
        catch (Exception)
        {
            // The write is done; the markers stay until the next save.
        }
    }

    /// <summary>
    /// The decision step at start, before the first numbering: <see cref="DecisionNumbering.Start"/> (job 1110: a new
    /// prefix when the counter is not known, and <c>decision-numbers.json</c>), then the one-time move of job 343's markers
    /// (job 349, <see cref="DecisionMigration.Run"/>) under the index lock, with the history. <c>null</c> when a decision
    /// file can't be used. <paramref name="beforeSave"/> is the test hook.
    /// </summary>
    internal DecisionMigrationReport? MigrateDecisions(Action<string>? beforeSave = null)
    {
        try
        {
            NoteHistory history = HistoryStore;
            return WithDecisionFiles(refused =>
            {
                if (DecisionNumbering.Start(index, notes, DecisionRandom, DecisionGuid, refused) is not { } folder)
                {
                    return null;
                }

                DecisionMigrationReport result = DecisionMigration.Run(index, notes, history, folder, beforeSave);
                if (result.Notes > 0)
                {
                    // The numbers the moved markers hold go into decision-numbers.json too.
                    DecisionNumbering.Start(index, notes, DecisionRandom, DecisionGuid, refused);
                }

                return result;
            });
        }
        catch (Exception)
        {
            return null;
        }
    }

    // Set while a numbering found no numbers left, cleared once one gets numbers again.
    private void NoteRanOut(DecisionEdits? edits)
    {
        if (edits is { Unnumbered: > 0 })
        {
            Volatile.Write(ref decisionNumbersRanOut, 1);
        }
        else if (edits is { Set.Count: > 0 })
        {
            Volatile.Write(ref decisionNumbersRanOut, 0);
        }
    }

    /// <summary>
    /// Job 343: after the app renamed or moved <paramref name="oldName"/> to <paramref name="newName"/>, its decision
    /// numbers (and its subpages') stay with it. Never throws; on a failure the next sync gives the numbers to the
    /// renamed note anyway, as no other note holds them.
    /// </summary>
    internal void MoveDecisionOwners(string oldName, string newName)
    {
        try
        {
            lock (indexGate)
            {
                index.MoveDecisionOwners(oldName, newName);
            }
        }
        catch (Exception)
        {
            // Left to the next sync.
        }
    }

    /// <summary>
    /// Job 349: the headline (raw) of each of <paramref name="references"/> (at most <see cref="MaxDecisionReferences"/>)
    /// that a readable owner holds, keyed by the reference as given (<see cref="DecisionRef.Text"/>: <c>1234</c> for the
    /// own prefix, <c>ab12-1234</c>); unknown ones are not in the result. Off the calling thread under the index lock.
    /// With <paramref name="sync"/> the index is synced first (a plain note); a sensitive note's lookups only read the
    /// index. <c>null</c> on any failure.
    /// </summary>
    public Task<IReadOnlyDictionary<DecisionRef, string>?> DecisionTitles(IReadOnlyList<DecisionRef> references, bool sync) => Task.Run(() =>
    {
        try
        {
            lock (indexGate)
            {
                if (sync)
                {
                    index.Sync(notes);
                }

                // A plain number is the current prefix's, else the newest earlier one's (job 1110).
                string[] own = [.. index.OwnFolder?.Prefixes ?? []];
                List<DecisionRef> wanted = [.. references.Distinct().Take(MaxDecisionReferences)];
                IReadOnlyDictionary<(string Prefix, int Number), string> headlines = index.DecisionHeadlines(
                    wanted.SelectMany(r => (r.Prefix is null ? own : [r.Prefix]).Select(p => (p, r.Number))));
                Dictionary<DecisionRef, string> titles = [];
                foreach (DecisionRef reference in wanted)
                {
                    foreach (string prefix in reference.Prefix is null ? own : [reference.Prefix])
                    {
                        if (headlines.TryGetValue((prefix, reference.Number), out string? headline))
                        {
                            titles[reference] = headline;
                            break;
                        }
                    }
                }

                return (IReadOnlyDictionary<DecisionRef, string>?)titles;
            }
        }
        catch (Exception)
        {
            return null;
        }
    });

    /// <summary>
    /// Job 349: the note that owns the decision <paramref name="reference"/> names, and the token its marker is written
    /// with there (<c>ab12-1234</c>, the folder's prefix for a clash alias), read from the index only, off the calling
    /// thread under the index lock; <c>null</c> when none does or the index can't be read.
    /// </summary>
    public Task<(string Note, string Token)?> DecisionNote(DecisionRef reference) => Task.Run(() =>
    {
        try
        {
            lock (indexGate)
            {
                if (index.DecisionByReference(reference, index.OwnFolder) is not { Prefix: string prefix } decision)
                {
                    return ((string, string)?)null;
                }

                string written = index.DecisionFolderAliases().FirstOrDefault(a => a.Alias == prefix)?.Prefix ?? prefix;
                return (decision.Note, DecisionParser.Label(written, reference.Number));
            }
        }
        catch (Exception)
        {
            return null;
        }
    });

    /// <summary>
    /// Job 1125: the open question <paramref name="reference"/> names, read for the decision page from its note as it is
    /// on disk now, after syncing the index; off the calling thread. Reads only and never throws: any failure gives
    /// <see cref="QuestionViewKind.Unreadable"/>.
    /// </summary>
    public Task<QuestionView> OpenQuestion(DecisionRef reference) => Task.Run(() =>
    {
        try
        {
            string name;
            string written;
            lock (indexGate)
            {
                index.Sync(notes);
                if (index.DecisionByReference(reference, index.OwnFolder) is not { Prefix: string prefix } decision)
                {
                    return new QuestionView(QuestionViewKind.NotOpen);
                }

                name = decision.Note;
                written = index.DecisionFolderAliases().FirstOrDefault(a => a.Alias == prefix)?.Prefix ?? prefix;
            }

            if (!notes.TryFind(name, out NoteInfo? found))
            {
                return new QuestionView(QuestionViewKind.NotOpen);
            }

            EditableNote note = notes.ReadForEdit(found!);
            return DecisionAnswer.Find(note.Text, written, reference.Number) is { } question
                ? new QuestionView(note, question, written, reference.Number)
                {
                    Standing = VerdictStandingOf(DecisionParser.Label(written, reference.Number)),
                }
                : new QuestionView(QuestionViewKind.NotOpen);
        }
        catch (Exception)
        {
            return new QuestionView(QuestionViewKind.Unreadable);
        }
    });

    /// <summary>
    /// Job 349: the prefixes the editor draws a note's Copy reference buttons with: the folder's own prefix and, for a
    /// note whose <c>decision-folder::</c> GUID is a clashing foreign folder's, the aliases its markers with a prefix of
    /// this folder show as, by that prefix (job 1110: also an earlier one).
    /// Off the calling thread; <c>null</c> when the folder id is missing or can't be read. Reads only: never creates it.
    /// </summary>
    public Task<(string Own, IReadOnlyDictionary<string, string> Aliases)?> DecisionPrefixes(string text) => Task.Run(() =>
    {
        if (PeekDecisionFolder() is not { } folder)
        {
            return ((string, IReadOnlyDictionary<string, string>)?)null;
        }

        Dictionary<string, string> aliases = [];
        if (DecisionFolder.NoteGuid(text ?? string.Empty) is Guid guid && guid != folder.Guid)
        {
            try
            {
                lock (indexGate)
                {
                    string key = guid.ToString("D");
                    foreach (DecisionFolderAlias alias in index.DecisionFolderAliases())
                    {
                        if (string.Equals(alias.Guid, key, StringComparison.OrdinalIgnoreCase) && folder.Clashes(guid, alias.Prefix))
                        {
                            aliases[alias.Prefix] = alias.Alias;
                        }
                    }
                }
            }
            catch (Exception)
            {
                aliases = [];
            }
        }

        return (folder.Prefix, aliases);
    });

    /// <summary>The most distinct references a note's lookup asks for (job 343).</summary>
    public const int MaxDecisionReferences = 500;

    /// <summary>The most rows the picker gets (job 349).</summary>
    public const int MaxDecisionPicks = 20;

    /// <summary>
    /// Job 349: the picker's rows for <paramref name="query"/> (trimmed; blank: every decision): the log's decisions
    /// and open questions (job 1110; <see cref="DecisionsView.Build"/>, so only plain notes, never a sensitive one)
    /// whose headline contains it (ignoring case), whose label starts with it or that it names, newest first, at most
    /// <see cref="MaxDecisionPicks"/>, as (label, reference, headline, open); raw headlines. Read only, off the calling
    /// thread; empty on any failure.
    /// </summary>
    public Task<IReadOnlyList<(string Label, string Reference, string Headline, bool Open)>> DecisionPicks(string query) => Task.Run(() =>
    {
        try
        {
            string wanted = (query ?? string.Empty).Trim();
            if (wanted.StartsWith(DecisionParser.Token, StringComparison.OrdinalIgnoreCase))
            {
                wanted = wanted[DecisionParser.Token.Length..];
            }

            DecisionsView view;
            lock (indexGate)
            {
                view = DecisionsView.Build(index, notes, string.Empty, calendar.Zone);
            }

            string? named = DecisionParser.TryParseReference(wanted, out DecisionRef reference) ? reference.Text : null;
            return (IReadOnlyList<(string, string, string, bool)>)[.. view.Decisions.Concat(view.Questions)
                .OrderByDescending(d => d.Date)
                .Where(d => d.Label is not null && (wanted.Length == 0
                    || d.Headline.Contains(wanted, StringComparison.OrdinalIgnoreCase)
                    || d.Label.StartsWith(wanted, StringComparison.OrdinalIgnoreCase)
                    || d.Label == named))
                .Take(MaxDecisionPicks)
                .Select(d => (d.Label!, d.Label!, d.Headline, d.Open))];
        }
        catch (Exception)
        {
            return [];
        }
    });

    /// <summary>The most rows the move picker gets (job 599).</summary>
    public const int MaxMoveTargets = 20;

    /// <summary>
    /// Job 599: the move picker's rows for the note <paramref name="source"/> and <paramref name="query"/> (trimmed,
    /// matched ignoring case; blank: all): <c>@next</c> first when the source is a meeting occurrence
    /// (<c>Meetings/&lt;part&gt;/yyyy-MM-dd</c>), then <c>&lt;part&gt;@next</c> for each meeting page
    /// <c>Meetings/&lt;part&gt;</c>, then every other note name, each containing the query, at most
    /// <see cref="MaxMoveTargets"/>. The source, occurrence notes and names a marker can't hold (over 200 chars, a
    /// bracket or a control char) are left out; sensitive notes are never listed. Reads <see cref="NoteStore.List"/>
    /// only, off the calling thread; empty on any failure. Raw names.
    /// </summary>
    public Task<IReadOnlyList<string>> MoveTargets(string source, string query) => Task.Run(() =>
    {
        try
        {
            string wanted = (query ?? string.Empty).Trim();
            IReadOnlyList<NoteInfo> list = notes.List();
            bool Matches(string row) => wanted.Length == 0 || row.Contains(wanted, StringComparison.OrdinalIgnoreCase);
            IEnumerable<string> current = TodoMove.TryOccurrence(source, out _, out _) ? [TodoMoveMarker.Next] : [];
            IEnumerable<string> meetings = list
                .Select(n => n.Name.Split('/'))
                .Where(s => s.Length == 2 && string.Equals(s[0], MeetingNote.FolderName, StringComparison.OrdinalIgnoreCase))
                .Select(s => s[1] + TodoMoveMarker.Next)
                .Where(Markable);
            IEnumerable<string> pages = list
                .Select(n => n.Name)
                .Where(n => !string.Equals(n, source, StringComparison.OrdinalIgnoreCase)
                    && !TodoMove.TryOccurrence(n, out _, out _) && Markable(n));
            return (IReadOnlyList<string>)[.. current.Concat(meetings).Concat(pages).Where(Matches).Take(MaxMoveTargets)];
        }
        catch (Exception)
        {
            return [];
        }
    });

    /// <summary>The most rows the <c>[[</c> note link picker gets (job 957).</summary>
    public const int MaxNoteLinkPicks = 20;

    /// <summary>
    /// Job 957: the <c>[[</c> note link picker's rows for <paramref name="query"/> (trimmed, matched ignoring case;
    /// blank: all): the plain notes' names (<see cref="NoteStore.List"/>) that contain it, in ordinal order, at most
    /// <see cref="MaxNoteLinkPicks"/>, one-line names only. Sensitive notes are never listed (a plain name that equals a
    /// sensitive one ignoring case is left out too); a link to one can still be typed by hand. Reads the note list only,
    /// off the calling thread; empty on any failure. Raw names: the editor escapes them (<c>NoteLinkText.Escape</c>).
    /// </summary>
    public Task<IReadOnlyList<string>> NoteLinkPicks(string query) => Task.Run(() =>
    {
        try
        {
            string wanted = (query ?? string.Empty).Trim();
            HashSet<string> sensitive = new(notes.ListSensitive().Select(n => n.Name), StringComparer.OrdinalIgnoreCase);
            return (IReadOnlyList<string>)[.. notes.List()
                .Select(n => n.Name)
                .Where(n => n.Length > 0 && DesktopText.OneLine(n) == n && !sensitive.Contains(n)
                    && (wanted.Length == 0 || n.Contains(wanted, StringComparison.OrdinalIgnoreCase)))
                .Order(StringComparer.Ordinal)
                .Take(MaxNoteLinkPicks)];
        }
        catch (Exception)
        {
            return [];
        }
    });

    // Whether a marker can hold name as its target: 1 to 200 chars, no bracket, no control char, no outer space.
    private static bool Markable(string name) =>
        name.Length is > 0 and <= TodoMoveMarker.MaxNameLength
        && name.Trim().Length == name.Length
        && !name.Any(c => c is '[' or ']' || char.IsControl(c));

    /// <summary>
    /// Job 349: whether <see cref="TakeDecisionClashes"/> may have a clash to show, as the index saw at its last sync or
    /// clash read (<see cref="CheckDecisionClashes"/> at start). Reads no file and takes no lock, so <c>Main</c> asks it
    /// at start and on every state change and starts the background read only when it is true.
    /// </summary>
    public bool DecisionClashesDue => index.HasUnwarnedDecisionFolders;

    /// <summary>
    /// Job 349: reads the stored clashes once at start (<c>Program</c>, right after the migration), so
    /// <see cref="DecisionClashesDue"/> also tells a clash another process stored. Never throws.
    /// </summary>
    internal void CheckDecisionClashes()
    {
        try
        {
            lock (indexGate)
            {
                _ = index.DecisionFolderAliases();
            }
        }
        catch (Exception)
        {
            // An unreadable index shows no clash line; the next sync tries again.
        }
    }

    /// <summary>
    /// Job 349: the clash lines not shown yet: each foreign folder that uses the own prefix and has not been
    /// <c>warned</c>, as (guid, prefix, alias), each then marked warned so it shows once. Empty on any failure.
    /// </summary>
    public Task<IReadOnlyList<DecisionFolderAlias>> TakeDecisionClashes() => Task.Run(() =>
    {
        try
        {
            lock (indexGate)
            {
                List<DecisionFolderAlias> fresh = [.. index.DecisionFolderAliases().Where(a => !a.Warned)];
                foreach (DecisionFolderAlias alias in fresh)
                {
                    index.MarkDecisionFolderWarned(alias.Guid);
                }

                return (IReadOnlyList<DecisionFolderAlias>)fresh;
            }
        }
        catch (Exception)
        {
            return [];
        }
    });

    /// <summary>
    /// The <c>#!d</c> decisions of every plain note, or of the notes with <paramref name="tag"/>
    /// (<see cref="DecisionsView.Build"/>, dated in the calendar's zone) after syncing the index, off the calling
    /// thread. Reads only and never throws: any failure gives the <see cref="DecisionsViewKind.IndexUnreadable"/> view.
    /// </summary>
    public Task<DecisionsView> Decisions(string tag) => Task.Run(() =>
    {
        try
        {
            lock (indexGate)
            {
                return DecisionsView.Build(index, notes, tag, calendar.Zone);
            }
        }
        catch (Exception)
        {
            return new DecisionsView(DecisionsViewKind.IndexUnreadable, string.Empty, []);
        }
    });

    /// <summary>
    /// Verdict's data folder (job 1136, docs/verdict.md), where open questions are sent to and their status is read
    /// from; <c>null</c> leaves the whole feature out. Reading it never writes and never creates it.
    /// </summary>
    internal string? VerdictFolder { get; init; }

    /// <summary>The injected clock (UTC), for the time of a send to Verdict (job 1136).</summary>
    internal DateTime UtcNow => DateTime.SpecifyKind(utcNow(), DateTimeKind.Utc);

    /// <summary>The last send of each question to Verdict (job 1136); only the actions write it.</summary>
    internal VerdictSent VerdictSends => new(notes.Root);

    /// <summary>
    /// How the question with the marker token <paramref name="key"/> (<c>ab12-1234</c>) stands in Verdict now, read on
    /// the calling thread; <c>null</c> without <see cref="VerdictFolder"/>. Never throws for a file.
    /// </summary>
    internal VerdictStanding? VerdictStandingOf(string key) =>
        VerdictFolder is string folder ? VerdictStanding.Read(folder, VerdictSends, [key], UtcNow)[key] : null;

    /// <summary>
    /// Job 1136: how each numbered one of <paramref name="questions"/> stands in Verdict, by its label
    /// (<see cref="Decision.Label"/>), read once for all of them off the calling thread. Empty without
    /// <see cref="VerdictFolder"/> or when the own folder's id or the index can't be read. Reads only, never throws.
    /// </summary>
    public Task<IReadOnlyDictionary<string, VerdictStanding>> VerdictStandings(IReadOnlyList<Decision> questions) => Task.Run(() =>
    {
        Dictionary<string, VerdictStanding> none = [];
        try
        {
            if (VerdictFolder is not string folder || !questions.Any(q => q.Label is not null))
            {
                return (IReadOnlyDictionary<string, VerdictStanding>)none;
            }

            string? own;
            IReadOnlyList<DecisionFolderAlias> aliases;
            lock (indexGate)
            {
                own = index.OwnPrefix;
                aliases = index.DecisionFolderAliases();
            }

            // The label leaves out the own prefix and shows a clash alias; Verdict knows the token as the note has it.
            Dictionary<string, string> keys = new(StringComparer.Ordinal);
            foreach (Decision question in questions)
            {
                if (question.Label is string label && DecisionParser.TryParseReference(label, out DecisionRef reference)
                    && (reference.Prefix ?? own) is string prefix)
                {
                    string written = aliases.FirstOrDefault(a => a.Alias == prefix)?.Prefix ?? prefix;
                    keys[label] = DecisionParser.Label(written, reference.Number);
                }
            }

            IReadOnlyDictionary<string, VerdictStanding> standings =
                VerdictStanding.Read(folder, VerdictSends, keys.Values, UtcNow);
            return keys.ToDictionary(k => k.Key, k => standings[k.Value], StringComparer.Ordinal);
        }
        catch (Exception)
        {
            return none;
        }
    });

    /// <summary>The decisions of Verdict taken into a note or dismissed (job 1138); only the actions write it.</summary>
    internal VerdictTaken VerdictTakenDecisions => new(notes.Root);

    /// <summary>
    /// Job 1138: what came back from Verdict (<see cref="ReadVerdictInbox"/>), off the calling thread; <c>null</c> without
    /// <see cref="VerdictFolder"/>, <see cref="VerdictInbox.Unreadable"/> when the index or a note can't be read. Reads
    /// only, never throws.
    /// </summary>
    public Task<VerdictInbox?> VerdictDecisions() => Task.Run(() =>
    {
        try
        {
            return ReadVerdictInbox();
        }
        catch (Exception)
        {
            return new VerdictInbox { Unreadable = true };
        }
    });

    /// <summary>
    /// The decisions in Verdict's folder, with where each goes in the notes as they are on disk now; <c>null</c> without
    /// <see cref="VerdictFolder"/>. Throws when the index or the notes can't be read.
    /// </summary>
    internal VerdictInbox? ReadVerdictInbox()
    {
        if (VerdictFolder is not string folder)
        {
            return null;
        }

        DateTimeOffset now = new(DateTime.SpecifyKind(utcNow(), DateTimeKind.Utc));
        VerdictDecisionFiles files = VerdictDecision.ReadAll(folder, now);
        if (files.Decisions.Count == 0)
        {
            return new VerdictInbox { Refused = files.Refused };
        }

        IReadOnlyList<VerdictTakenDecision> taken;
        try
        {
            taken = VerdictTakenDecisions.Read();
        }
        catch (VerdictTakenException)
        {
            return new VerdictInbox { Refused = files.Refused, RecordUnreadable = true };
        }

        lock (indexGate)
        {
            index.Sync(notes);
        }

        Lazy<IReadOnlyList<NoteInfo>> listed = new(() => notes.List());
        Lazy<IReadOnlyList<NoteInfo>> hidden = new(() => notes.ListSensitive());
        Lazy<Func<string, string>> links = new(
            () => PrivateLinks(listed.Value, hidden.Value, PrivateText.TaggedInStore(notes, listed.Value)));
        Lazy<HashSet<string>> sent = new(SentToVerdict);
        VerdictNames names = VerdictNames.Read(folder);

        // Each note is read and parsed once per load, however many decisions belong to it.
        Dictionary<string, List<VerdictPlace>> read = new(StringComparer.Ordinal);
        List<VerdictPlace> Places(string note) => read.TryGetValue(note, out List<VerdictPlace>? places)
            ? places
            : read[note] = PlacesIn(note);
        Lazy<List<VerdictPlace>> entries = new(
            () => Places(VerdictArrivals.NoteName).Where(p => p.Marker is { Open: false, Token: not null }).ToList());
        VerdictArrivals arrivals = new(
            files.Decisions, taken, key => VerdictPlacesOf(key, Places).Count > 0 || sent.Value.Contains(key));
        IReadOnlyList<VerdictOffer> offers = arrivals.Offers(
            token => VerdictPlacesOf(token, Places),
            () => entries.Value,
            text => VerdictIntake.Line(text, links.Value),
            names,
            Zone);
        Dictionary<VerdictRefusal, int> refused = new(files.Refused);
        if (arrivals.Unknown > 0)
        {
            refused[VerdictRefusal.UnknownQuestion] = arrivals.Unknown;
        }

        return new VerdictInbox { Offers = offers, Refused = refused, Names = names, Arrivals = arrivals };
    }

    // The keys ever sent to Verdict from here; none when the record can't be read.
    private HashSet<string> SentToVerdict()
    {
        try
        {
            return VerdictSends.Read().Select(q => q.Key).ToHashSet(StringComparer.Ordinal);
        }
        catch (VerdictSentException)
        {
            return [];
        }
    }

    // The markers with this full token, as written, in the plain notes that own it: this folder's and those of folders
    // with the same prefix. placesIn gives a note's markers.
    private List<VerdictPlace> VerdictPlacesOf(string token, Func<string, List<VerdictPlace>> placesIn)
    {
        if (!DecisionParser.TryParseReference(token, out DecisionRef reference) || reference.Prefix is not string prefix
            || DecisionParser.Label(prefix, reference.Number) != token)
        {
            return [];
        }

        List<string> owners;
        lock (indexGate)
        {
            owners = index.DecisionFolderAliases().Where(a => a.Prefix == prefix).Select(a => a.Alias).Prepend(prefix)
                .Select(p => index.DecisionByKey(p, reference.Number)?.Note)
                .OfType<string>()
                .Distinct(StringComparer.Ordinal)
                .ToList();
        }

        return owners
            .SelectMany(n => placesIn(n).Where(p => p.Marker.Prefix == prefix && p.Marker.Number == reference.Number).Take(1))
            .ToList();
    }

    // The markers in the plain note called name; none when it is gone.
    private List<VerdictPlace> PlacesIn(string name) =>
        notes.TryFind(name, out NoteInfo? found) ? VerdictPlace.All(found!.Name, notes.ReadForEdit(found!).Text) : [];

    /// <summary>
    /// A question's text as it leaves Context (job 1136): links to sealed notes are hidden like those to
    /// <c>#private</c> ones (<paramref name="tagged"/>), as their names don't leave Context either.
    /// </summary>
    internal static Func<string, string> PrivateLinks(
        IReadOnlyList<NoteInfo> listed, IReadOnlyList<NoteInfo> hidden, Func<string, bool> tagged)
    {
        HashSet<string> closed = hidden.Select(n => n.Name).ToHashSet(StringComparer.Ordinal);
        NameLookup names = new(listed.Select(n => n.Name).Concat(closed));
        return text => PrivateText.ReplaceLinks(
            text, names, name => closed.Contains(name) || PrivateText.IsPrivateName(name, tagged));
    }

    /// <summary>
    /// The glossary (job 380, <see cref="GlossaryView.Build"/> after syncing the index), kept to the terms that match
    /// <paramref name="filter"/>, off the calling thread under the index lock. Reads only and never throws: any failure
    /// gives the <see cref="GlossaryViewKind.IndexUnreadable"/> view.
    /// </summary>
    public Task<GlossaryView> Glossary(string filter) => Task.Run(() =>
    {
        try
        {
            lock (indexGate)
            {
                return GlossaryView.Build(index, notes, filter);
            }
        }
        catch (Exception)
        {
            return new GlossaryView(GlossaryViewKind.IndexUnreadable, []);
        }
    });

    /// <summary>The most glossary terms the editor gets to decorate (job 380), longest first.</summary>
    public const int MaxGlossaryTerms = 500;

    /// <summary>The most meanings one term's hover lists; the rest is one <c>… n more</c> line.</summary>
    public const int MaxGlossaryMeanings = 20;

    // One line per meaning, "<meaning> (<note title>)", at most MaxGlossaryMeanings, then "… n more".
    private static string GlossaryTitle(GlossaryTerm term)
    {
        IEnumerable<string> lines = term.Meanings
            .Take(MaxGlossaryMeanings)
            .Select(m => $"{DesktopText.OneLine(m.Meaning)} ({DesktopText.NoteName(m.Title)})");
        if (term.Meanings.Count > MaxGlossaryMeanings)
        {
            string more = (term.Meanings.Count - MaxGlossaryMeanings).ToString(CultureInfo.InvariantCulture);
            lines = lines.Append($"{CurrentView.Outside} {more} more");
        }

        return string.Join('\n', lines);
    }

    /// <summary>
    /// Job 380: every glossary term for the editor's hover, each through <see cref="DesktopText.OneLine"/>, with its
    /// title: one <c>&lt;meaning&gt; (&lt;note title&gt;)</c> line per meaning (at most <see cref="MaxGlossaryMeanings"/>),
    /// joined with <c>\n</c>. Longest term first (then ordinal), at most <see cref="MaxGlossaryTerms"/>. Off the calling
    /// thread under the index lock; with <paramref name="sync"/> the index is synced first (a plain note), a sensitive
    /// note's lookups only read it. <c>null</c> on any failure.
    /// </summary>
    public Task<IReadOnlyList<(string Term, string Title)>?> GlossaryTitles(bool sync) => Task.Run(() =>
    {
        try
        {
            lock (indexGate)
            {
                if (sync)
                {
                    index.Sync(notes);
                }

                GlossaryView view = GlossaryView.FromRows(index.Glossary());
                IEnumerable<(string Term, string Title)> terms = view.Terms
                    .Select(term => (Term: DesktopText.OneLine(term.Term), Title: GlossaryTitle(term)))
                    .Where(t => t.Term.Length > 0);
                return (IReadOnlyList<(string Term, string Title)>?)terms
                    .OrderByDescending(t => t.Term.Length)
                    .ThenBy(t => t.Term, StringComparer.Ordinal)
                    .Take(MaxGlossaryTerms)
                    .ToList();
            }
        }
        catch (Exception)
        {
            return null;
        }
    });

    /// <summary>
    /// The similar plain notes (job 268, <see cref="SimilarNotesView.Build"/> after syncing the index), off the calling
    /// thread under the index lock. Reads only and never throws: any failure is
    /// <see cref="SimilarNotesKind.IndexUnreadable"/>.
    /// </summary>
    public Task<SimilarNotesView> Similar() => Task.Run(() =>
    {
        try
        {
            lock (indexGate)
            {
                return SimilarNotesView.Build(index, notes);
            }
        }
        catch (Exception)
        {
            return new SimilarNotesView(SimilarNotesKind.IndexUnreadable, []);
        }
    });

    /// <summary>
    /// The board of <paramref name="tag"/> (job 242): its setting from <c>settings.json</c>
    /// (<see cref="SettingsStore.ReadBoards"/>), then <see cref="BoardView.Build"/> after syncing the index, off the
    /// calling thread. Reads only and never throws: a bad tag is <see cref="BoardPageKind.InvalidTag"/> without reading,
    /// a broken <c>settings.json</c> <see cref="BoardPageKind.SettingsUnreadable"/>, any other failure
    /// <see cref="BoardPageKind.Unreadable"/>.
    /// </summary>
    public Task<BoardPage> Board(string tag) => Task.Run(() =>
    {
        if (!BoardView.TryNormalizeTag(tag, out string normalized))
        {
            return new BoardPage(BoardPageKind.InvalidTag, string.Empty, null);
        }

        try
        {
            IReadOnlyList<BoardSetting> boards;
            try
            {
                boards = new SettingsStore(notes.Root).ReadBoards();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new BoardPage(BoardPageKind.SettingsUnreadable, normalized, null);
            }

            BoardSetting? setting = boards.FirstOrDefault(b => string.Equals(b.Tag, normalized, StringComparison.Ordinal));
            if (setting is null)
            {
                return new BoardPage(BoardPageKind.NoBoard, normalized, null);
            }

            lock (indexGate)
            {
                BoardView view = BoardView.Build(notes, index, setting);
                return new BoardPage(view.Unreadable ? BoardPageKind.Unreadable : BoardPageKind.Shown, normalized, view);
            }
        }
        catch (Exception)
        {
            return new BoardPage(BoardPageKind.Unreadable, normalized, null);
        }
    });

    /// <summary>
    /// The calendar link as the settings page shows it (<see cref="CalendarLinkView.Show"/>): the masked link and
    /// the time of the cached copy, <c>NotSet</c> or <c>Unreadable</c>, off the calling thread. The link itself never
    /// leaves Core. Reads only (no download) and never throws: any failure gives the <c>Unreadable</c> view.
    /// </summary>
    public Task<CalendarLinkView> CalendarLinkSetting() => Task.Run(() =>
    {
        try
        {
            if (calendarLink is null || feed is null)
            {
                return new CalendarLinkView(CalendarLinkViewKind.NotSet);
            }

            return CalendarLinkView.Show(calendarLink, feed);
        }
        catch (Exception)
        {
            return new CalendarLinkView(CalendarLinkViewKind.Unreadable);
        }
    });

    /// <summary>
    /// The key that opens sensitive notes on this machine (<see cref="IKeyStore.MachineKeyDetails"/>), off the
    /// calling thread. Public data only: no private-key call, and no key is created or stored. Never throws: a
    /// failing key store gives <see cref="SensitiveKeyKind.Unreadable"/>.
    /// </summary>
    public Task<SensitiveKeyView> SensitiveKey() => Task.Run(() =>
    {
        try
        {
            if (!KeyStore.Supported)
            {
                return new SensitiveKeyView(SensitiveKeyKind.Unsupported);
            }

            KeyDetails? details = KeyStore.MachineKeyDetails();
            return details is null
                ? new SensitiveKeyView(SensitiveKeyKind.NotSetUp)
                : new SensitiveKeyView(SensitiveKeyKind.Shown, details);
        }
        catch (Exception)
        {
            return new SensitiveKeyView(SensitiveKeyKind.Unreadable);
        }
    });

    /// <summary>
    /// The Azure DevOps work item lookup (job 992), with its cache; <c>null</c> when the app has none. Set in
    /// <c>Program.cs</c>'s initializer; the actions clear its cache.
    /// </summary>
    public DevOpsLookup? DevOps { get; init; }

    /// <summary>
    /// The key store item of the Azure DevOps token (job 992), the same one <see cref="DevOps"/> reads; only the actions
    /// write or delete it. <c>null</c> when the app has none.
    /// </summary>
    public ILicenceStore? DevOpsToken { get; init; }

    /// <summary>
    /// The Azure DevOps status of work item <paramref name="item"/> (job 992; the item page, and job 1012's editor
    /// hover). The setting is read first: off or unreadable gives <see cref="DevOpsStatusKind.Off"/> and neither the key
    /// store is read nor a request sent; a stored URL that <see cref="DevOpsUrl.TryParse"/> rejects gives
    /// <see cref="DevOpsStatusKind.BadUrl"/>. Then <see cref="DevOpsLookup.LookupAsync"/> answers from its cache or
    /// reads the token and asks. Never throws.
    /// </summary>
    public async Task<DevOpsStatus> DevOpsStatus(int item, CancellationToken token)
    {
        try
        {
            (bool enabled, string? url) = await Task.Run(DevOpsSettingNow, token).ConfigureAwait(false);
            if (!enabled || DevOps is not { } lookup)
            {
                return new DevOpsStatus(DevOpsStatusKind.Off, item);
            }

            if (!DevOpsUrl.TryParse(url, out Uri? address))
            {
                return new DevOpsStatus(DevOpsStatusKind.BadUrl, item);
            }

            return await lookup.LookupAsync(address, item, token).ConfigureAwait(false);
        }
        catch (Exception)
        {
            return new DevOpsStatus(DevOpsStatusKind.Off, item);
        }
    }

    /// <summary>
    /// Whether the Azure DevOps status is on (job 992): a lookup and the setting on (unreadable counts as off), so the
    /// item page shows its loading line only then (and the editor draws its work item hover targets, job 1012). Reads no
    /// key store and sends nothing. Never throws.
    /// </summary>
    public async Task<bool> DevOpsOn()
    {
        try
        {
            return DevOps is not null && (await Task.Run(DevOpsSettingNow).ConfigureAwait(false)).Enabled;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Whether AI is on in this graph (job 1116), so the editor shows its rewrite popup only then; unreadable counts as
    /// off. Reads <c>settings.json</c> only, never the key store or the cost log. Never throws.
    /// </summary>
    public async Task<bool> AiOn()
    {
        try
        {
            return Ai is not null && await Task.Run(() => new SettingsStore(notes.Root).ReadAi().Enabled).ConfigureAwait(false);
        }
        catch (Exception)
        {
            return false;
        }
    }

    // The stored setting; unreadable counts as off.
    private (bool Enabled, string? Url) DevOpsSettingNow()
    {
        try
        {
            return new SettingsStore(notes.Root).ReadDevOps();
        }
        catch (Exception)
        {
            return (false, null);
        }
    }

    /// <summary>
    /// The Azure DevOps section of Settings (job 992), off the calling thread, since reading a Keychain item may show the
    /// macOS prompt: the enabled flag, the stored URL and whether a token is stored for that URL (never the token;
    /// <see cref="DevOpsTokenState.OtherUrl"/> when the stored one was saved for another URL or no URL is valid). Never
    /// throws.
    /// </summary>
    public Task<DevOpsSettingView> DevOpsSettings() => Task.Run(() =>
    {
        bool unreadable = false;
        (bool Enabled, string? Url) setting = (false, null);
        try
        {
            setting = new SettingsStore(notes.Root).ReadDevOps();
        }
        catch (Exception)
        {
            unreadable = true;
        }

        DevOpsTokenState tokenState;
        try
        {
            if (DevOpsToken is not { IsSupported: true } store)
            {
                tokenState = DevOpsTokenState.NoKeyStore;
            }
            else
            {
                string? stored = store.Read();
                tokenState = string.IsNullOrEmpty(stored)
                    ? DevOpsTokenState.None
                    : DevOpsUrl.TryParse(setting.Url, out Uri url) && DevOpsTokenEntry.TokenFor(stored, url) is not null
                        ? DevOpsTokenState.Stored
                        : DevOpsTokenState.OtherUrl;
            }
        }
        catch (Exception)
        {
            tokenState = DevOpsTokenState.Unreadable;
        }

        return new DevOpsSettingView(setting.Enabled, setting.Url, tokenState, unreadable);
    });

    /// <summary>
    /// The one way an AI request leaves the computer (job 1087), this graph's; <c>null</c> when the app has none. Only
    /// the actions send through it.
    /// </summary>
    public AiRequests? Ai { get; init; }

    /// <summary>
    /// The key store item of the Claude API key (job 1087), the same one <see cref="Ai"/> reads; only the actions write
    /// or delete it. <c>null</c> when the app has none.
    /// </summary>
    public ILicenceStore? ClaudeKey { get; init; }

    /// <summary>
    /// Ends when the test request of Settings that was sent last has ended; <c>null</c> when none was sent. It is kept
    /// here so that Settings, closed and opened again meanwhile, still shows that it runs.
    /// </summary>
    public Task? AiTest { get; set; }

    /// <summary>
    /// The preview of <paramref name="request"/> to ask the user about, or why it can't be sent (job 1087), off the
    /// calling thread, since it reads notes and maybe a Keychain item. Sends nothing, never throws.
    /// </summary>
    public Task<AiPrepared> PrepareAi(AiRequest request) =>
        Task.Run(() => Ai?.Prepare(request) ?? new AiPrepared(AiRefusal.Off));

    /// <summary>
    /// The usable todo suggestions in Claude's <paramref name="reply"/> about the sent <paramref name="noteText"/>, or
    /// <c>null</c> when it is no list (job 1101, <see cref="AiTodoSuggestions.Read"/>), off the calling thread, since it
    /// reads the open todos. When <c>todos.json</c> can't be read none is left out for them; Add then says why.
    /// </summary>
    internal Task<IReadOnlyList<AiTodoSuggestion>?> ReadTodoSuggestions(string reply, string noteText) => Task.Run(() =>
    {
        IReadOnlyList<TodoItem> open;
        try
        {
            open = todos.List();
        }
        catch (Exception)
        {
            open = [];
        }

        return AiTodoSuggestions.Read(reply, noteText, open.Select(t => t.Text), Today);
    });

    /// <summary>
    /// The AI section of Settings (job 1087), off the calling thread like <see cref="DevOpsSettings"/>: the graph's
    /// switch and model, its budget, prices and this month's costs (job 1094), and whether a key is stored (never the
    /// key). Never throws.
    /// </summary>
    public Task<AiSettingView> AiSettings() => Task.Run(() =>
    {
        bool unreadable = false;
        (bool Enabled, AiModel Model) setting = (false, AiModels.Default);
        AiCostSetting? costs = null;
        AiMonth? month = null;
        try
        {
            SettingsStore settings = new SettingsStore(notes.Root);
            setting = settings.ReadAi();
            costs = settings.ReadAiCosts();
            month = new AiCosts(notes.Root).Month(utcNow());
        }
        catch (Exception)
        {
            unreadable = true;
        }

        AiKeyState keyState;
        try
        {
            if (ClaudeKey is not { IsSupported: true } store)
            {
                keyState = AiKeyState.NoKeyStore;
            }
            else
            {
                string? stored = store.Read();
                keyState = string.IsNullOrEmpty(stored)
                    ? AiKeyState.None
                    : AiKeyNames.IsValidKey(stored) ? AiKeyState.Stored : AiKeyState.Unreadable;
            }
        }
        catch (Exception)
        {
            keyState = AiKeyState.Unreadable;
        }

        return new AiSettingView(setting.Enabled, setting.Model, keyState, unreadable, costs, month);
    });

    /// <summary>The one Context Pro gate (job 367); the actions write its store and clears its cache.</summary>
    public Pro Pro { get; }

    /// <summary>
    /// The old licence item (job 634), which the actions move into <see cref="Pro"/>'s store once at start and also
    /// clear on a remove; <c>null</c> when there is none to move from.
    /// </summary>
    public ILicenceStore? OldLicenceStore { get; }

    /// <summary><c>SuitePro/activation.json</c>, shown only (never trusted); <c>null</c> when there is none to read.</summary>
    public LicenceActivationFile? ActivationFile { get; }

    /// <summary>
    /// The Context Pro state for Settings (job 367), off the calling thread, since reading a Keychain item
    /// may show the macOS prompt. The gate reads only the store; the activation file is read only for the
    /// <see cref="ProViewKind.FileOnly"/> hint. Never throws.
    /// </summary>
    public Task<ProView> ProStatus() => Task.Run(() =>
    {
        try
        {
            ProStatus status = Pro.Status();
            switch (status.Kind)
            {
                case ProStatusKind.Unsupported:
                    return new ProView(ProViewKind.Unsupported);
                case ProStatusKind.Unreadable:
                    return new ProView(ProViewKind.Unreadable);
                case ProStatusKind.Invalid:
                    return new ProView(ProViewKind.Invalid, problem: status.Problem, keyStored: true);
                case ProStatusKind.Valid when status.Licence is { } licence:
                    if (Pro.BuildDate is not { } buildDate)
                    {
                        return new ProView(ProViewKind.NoBuildDate, licence, keyStored: true);
                    }

                    return status.Covered
                        ? new ProView(ProViewKind.Active, licence, keyStored: true)
                        : new ProView(ProViewKind.NotCovered, licence, buildDate: buildDate, keyStored: true);
                default:
                    return new ProView(ProViewKind.None, licensee: FileLicensee());
            }
        }
        catch (Exception)
        {
            return new ProView(ProViewKind.Unreadable);
        }
    });

    // The licensee activation.json names, or null when there is no readable file.
    private string? FileLicensee()
    {
        try
        {
            return ActivationFile?.Read()?.Licensee;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>
    /// The note a <c>[[link]]</c> target or a typed name names, resolved like <c>/open</c>
    /// (<see cref="NameLookup.Resolve"/>, trimmed) against the notes in the latest snapshot, sensitive ones included
    /// (by name only). <c>null</c> if none.
    /// </summary>
    public string? ResolveNote(string target)
    {
        DesktopSnapshot? current = snapshot;
        if (current is null)
        {
            return null;
        }

        return new NameLookup(current.Notes.Concat(current.Sensitive).Select(n => n.Name)).Resolve(target.Trim());
    }

    /// <summary>
    /// The note and heading a <c>[[link]]</c> target names (<see cref="NameLookup.ResolveLink"/>, trimmed: the whole
    /// target first, then the part before the first <c>#</c>) against the notes in the latest snapshot, sensitive ones
    /// included (by name only). <c>null</c> if no note matches.
    /// </summary>
    public NoteLinkTarget? ResolveLink(string target)
    {
        DesktopSnapshot? current = snapshot;
        if (current is null)
        {
            return null;
        }

        return new NameLookup(current.Notes.Concat(current.Sensitive).Select(n => n.Name)).ResolveLink(target.Trim());
    }

    private DesktopSnapshot Loop()
    {
        while (true)
        {
            DesktopSnapshot built = Build();
            snapshot = built;
            Interlocked.Increment(ref builds);
            RaiseChanged();
            lock (gate)
            {
                if (!pending)
                {
                    running = null;
                    return built;
                }

                pending = false;
            }
        }
    }

    /// <summary>
    /// Raises <see cref="Changed"/> once per listener, swallowing a listener's exception. Also used without a refresh
    /// (the snapshot stays as it is) after <see cref="Recent"/> changed.
    /// </summary>
    internal void RaiseChanged()
    {
        Action? handlers = Changed;
        if (handlers is null)
        {
            return;
        }

        foreach (Delegate handler in handlers.GetInvocationList())
        {
            try
            {
                ((Action)handler)();
            }
            catch (Exception)
            {
                // A failing listener must not stop the refresh loop or the other listeners.
            }
        }
    }

    // True when notes can be marked sensitive: the key store has this machine's key and the recovery public key.
    private bool RecoveryReady()
    {
        try
        {
            return KeyStore.Supported && KeyStore.MachinePublicKey() is not null && KeyStore.RecoveryPublicKey() is not null;
        }
        catch (KeyStoreException)
        {
            return false;
        }
    }

    // The open tied todos whose day is today through MaxSearchDays on and whose occurrence is gone (job 287, HintCheck).
    // Never downloads and never throws: none on a failure.
    private HashSet<Guid> MeetingHints(IReadOnlyList<TodoItem> todoList, DateOnly today)
    {
        try
        {
            Func<MeetingLink, bool> hinted = HintCheck(today);
            return todoList
                .Where(t => t.Done is null
                    && t.Meeting is { } link
                    && link.Day >= today
                    && link.Day.DayNumber <= (long)today.DayNumber + MeetingLink.MaxSearchDays
                    && hinted(link))
                .Select(t => t.Id)
                .ToHashSet();
        }
        catch (Exception)
        {
            return [];
        }
    }

    // A check whether a link's occurrence is Missing from a source that was read (job 287): an outlook: Uid from an Ok
    // Outlook read of the day (the last finished one, never waiting for Outlook, job 949); any other from the calendar
    // files plus the feed's cached copy, when no file is unreadable and, without a cache, only for a Uid the files have.
    // Before today (job 1061), any other Uid also needs an event with it that starts on or before the day: a calendar
    // that no longer reaches that far back says nothing. Never downloads; what one check read, the next ones reuse.
    private Func<MeetingLink, bool> HintCheck(DateOnly today)
    {
        string? cached = null;
        bool cacheRead = false;
        HashSet<string>? fileUids = null;
        Dictionary<string, DateOnly>? firstStarts = null;
        Dictionary<DateOnly, CalendarDay> days = [];

        return link =>
        {
            if (link.Uid.StartsWith(MeetingLink.OutlookUidPrefix, StringComparison.Ordinal))
            {
                (OutlookStatus status, IReadOnlyList<Appointment> items) = CachedOutlookDay(link.Day);
                return status == OutlookStatus.Ok && MeetingLink.Missing(link, items);
            }

            if (!cacheRead)
            {
                cached = feed?.ReadCache();
                cacheRead = true;
            }

            if (!days.TryGetValue(link.Day, out CalendarDay? read))
            {
                read = ReadDay(link.Day, [], cached);
                days[link.Day] = read;
            }

            if (read.Unreadable.Count > 0 || !MeetingLink.Missing(link, read.Appointments))
            {
                return false;
            }

            if (link.Day < today)
            {
                firstStarts ??= FirstStarts(cached);
                return firstStarts.TryGetValue(link.Uid, out DateOnly first) && first <= link.Day;
            }

            // Without a cached feed, a Uid the files don't have may be the feed's: it can't be checked.
            fileUids ??= cached is null
                ? calendar.All([]).Appointments.Select(a => a.Uid).OfType<string>().ToHashSet(StringComparer.Ordinal)
                : null;
            return cached is not null || fileUids!.Contains(link.Uid);
        };
    }

    // The day of the earliest event of each Uid in the calendar files and the feed's cached text (null: no cache).
    private Dictionary<string, DateOnly> FirstStarts(string? cached)
    {
        IReadOnlyList<Appointment> fromFeed = [];
        if (cached is not null)
        {
            try
            {
                fromFeed = IcsParser.Parse(cached, calendar.Zone);
            }
            catch (FormatException)
            {
                // A cache changed by hand holds no events, as in CurrentView.FeedEvents.
            }
        }

        return calendar.All(fromFeed).Appointments
            .Where(a => a.Uid is not null)
            .GroupBy(a => a.Uid!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => DateOnly.FromDateTime(g.Min(a => a.Start)), StringComparer.Ordinal);
    }

    // Never throws: any failure becomes the fixed failure snapshot, so no exception text reaches the page.
    private DesktopSnapshot Build()
    {
        string folder = notes.Root;
        ReloadOutline();
        DateOnly day = default;
        try
        {
            day = today();
            DateTime now = utcNow();
            lock (gate)
            {
                lastDay = day;
                lastRefreshUtc = now;
            }

            IReadOnlyList<NoteInfo> noteList;
            bool notesUnreadable = false;
            try
            {
                noteList = notes.List();
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                noteList = [];
                notesUnreadable = true;
            }

            IReadOnlyList<TodoItem> todoList;
            bool todosUnreadable = false;
            try
            {
                todoList = todos.List();
            }
            catch (TodoStoreException)
            {
                todoList = [];
                todosUnreadable = true;
            }

            // Outlook's appointments of the day go into the current view with the feed's, outside the index lock: the
            // last finished read of the day, never waiting for Outlook (job 949).
            IReadOnlyList<Appointment> fromOutlook = CachedOutlookDay(day).Items;

            CurrentView current;
            IReadOnlyList<NoteTodo> noteTodos;
            bool noteTodosUnreadable = false;
            IReadOnlyList<NoteReview> reviews = [];
            bool reviewsUnreadable = false;
            lock (indexGate)
            {
                current = CurrentView.Build(todos, index, notes, calendar, feed, day, extra: fromOutlook);
                try
                {
                    // Syncs first: the current view skips the sync when nothing needs the index.
                    noteTodos = NoteTodos.Load(notes, index);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    noteTodos = [];
                    noteTodosUnreadable = true;
                }

                // The review dates come from the same synced index (job 256); a failed sync leaves them unread too.
                if (noteTodosUnreadable)
                {
                    reviewsUnreadable = true;
                }
                else if (Directory.Exists(notes.Root))
                {
                    try
                    {
                        reviews = NoteReviews.Due(index.Reviews(), day);
                    }
                    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                    {
                        reviewsUnreadable = true;
                    }
                }
            }

            IReadOnlyList<NoteInfo> sensitive = [];
            if (!notesUnreadable)
            {
                try
                {
                    sensitive = notes.ListSensitive();
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    notesUnreadable = true;
                }
            }

            IReadOnlyList<SavedSearch> savedSearches;
            bool savedSearchesUnreadable = false;
            try
            {
                savedSearches = new SettingsStore(notes.Root).ReadSavedSearches();
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                savedSearches = [];
                savedSearchesUnreadable = true;
            }

            // Job 1005: the notes from this day in earlier months and years, from the notes listed above (read only).
            OnThisDayView onThisDay = notesUnreadable ? new OnThisDayView([], true) : OnThisDay.Find(notes, noteList, day);

            return new DesktopSnapshot(
                false, day, current, todoList, todosUnreadable, noteList, notesUnreadable, folder, sensitive,
                KeyStore.Supported, RecoveryReady(), noteTodos, noteTodosUnreadable, savedSearches,
                savedSearchesUnreadable, reviews, reviewsUnreadable, MeetingHints(todoList, day), onThisDay);
        }
        catch (Exception)
        {
            return DesktopSnapshot.ForFailure(folder, day);
        }
    }
}

/// <summary>
/// Whether the Azure DevOps token is stored (job 992): <see cref="Stored"/> for the URL in the setting,
/// <see cref="OtherUrl"/> for another one (it is not sent); the token itself is never part of a view.
/// </summary>
internal enum DevOpsTokenState
{
    None,
    Stored,
    OtherUrl,
    NoKeyStore,
    Unreadable,
}

/// <summary>
/// The Azure DevOps section of Settings (job 992): the enabled flag, the stored URL (raw, may be one the lookup rejects)
/// and the token's state; <see cref="SettingsUnreadable"/> when <c>settings.json</c> could not be read.
/// </summary>
internal sealed record DevOpsSettingView
{
    public DevOpsSettingView(bool enabled, string? url, DevOpsTokenState token, bool settingsUnreadable)
    {
        Enabled = enabled;
        Url = url;
        Token = token;
        SettingsUnreadable = settingsUnreadable;
    }

    public bool Enabled { get; }

    public string? Url { get; }

    public DevOpsTokenState Token { get; }

    public bool SettingsUnreadable { get; }

    /// <summary>Only the type name, so the raw text never leaks through formatting.</summary>
    public override string ToString() => nameof(DevOpsSettingView);
}

/// <summary>Whether the Claude API key is stored (job 1087); the key itself is never part of a view.</summary>
internal enum AiKeyState
{
    None,
    Stored,
    NoKeyStore,
    Unreadable,
}

/// <summary>
/// The AI section of Settings (job 1087): the graph's switch and model, the key's state, and (job 1094) the budget and
/// prices and this month's costs, both <c>null</c> with <see cref="SettingsUnreadable"/>, when <c>settings.json</c>
/// could not be read.
/// </summary>
internal sealed record AiSettingView
{
    public AiSettingView(
        bool enabled, AiModel model, AiKeyState key, bool settingsUnreadable, AiCostSetting? costs, AiMonth? month)
    {
        Costs = costs;
        Month = month;
        Enabled = enabled;
        Model = model;
        Key = key;
        SettingsUnreadable = settingsUnreadable;
    }

    public bool Enabled { get; }

    public AiModel Model { get; }

    public AiKeyState Key { get; }

    public bool SettingsUnreadable { get; }

    public AiCostSetting? Costs { get; }

    public AiMonth? Month { get; }
}

/// <summary>
/// The todos of the other occurrences of a meeting series (job 1061, <see cref="DesktopState.SeriesTodos"/>): every
/// open one, the wanted done ones and the count of all of them, the ids whose occurrence was cancelled or moved, and
/// which of the two files can't be read. Raw text.
/// </summary>
internal sealed record SeriesTodosView
{
    /// <summary>No todos, both files readable: the block shows nothing.</summary>
    public static readonly SeriesTodosView Empty = new([], [], 0, new HashSet<Guid>(), false, false);

    public SeriesTodosView(
        IReadOnlyList<TodoItem> open,
        IReadOnlyList<TodoItem> done,
        int doneCount,
        IReadOnlySet<Guid> hints,
        bool todosUnreadable,
        bool archiveUnreadable)
    {
        Open = open;
        Done = done;
        DoneCount = doneCount;
        Hints = hints;
        TodosUnreadable = todosUnreadable;
        ArchiveUnreadable = archiveUnreadable;
    }

    /// <summary>The open todos, the earliest occurrence first.</summary>
    public IReadOnlyList<TodoItem> Open { get; }

    /// <summary>The first done todos, latest done first, at most as many as were wanted.</summary>
    public IReadOnlyList<TodoItem> Done { get; }

    /// <summary>The number of all done todos of the series, the ones not in <see cref="Done"/> included.</summary>
    public int DoneCount { get; }

    /// <summary>The ids of the todos in <see cref="Open"/> and <see cref="Done"/> whose occurrence is gone.</summary>
    public IReadOnlySet<Guid> Hints { get; }

    /// <summary>True when <c>todos.json</c> can't be read; then there are no todos at all.</summary>
    public bool TodosUnreadable { get; }

    /// <summary>True when <c>todos-archive.json</c> can't be read; only <c>todos.json</c> todos are here then.</summary>
    public bool ArchiveUnreadable { get; }

    /// <summary>Only the type name, so the raw text never leaks through formatting.</summary>
    public override string ToString() => nameof(SeriesTodosView);
}
