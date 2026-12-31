namespace Context;

/// <summary>
/// What a pane showed at one stop of its trail (job 1150): the note, the page with its subject and the panels, as
/// <see cref="PaneView"/> had them. Names, tags and search text only, never note text.
/// </summary>
internal sealed record PaneShown
{
    /// <summary>The note, also the one under a page; null while none is open.</summary>
    public string? Note { get; init; }

    public Page Page { get; init; }

    public Page JournalReturn { get; init; }

    public bool Review { get; init; }

    public string? Tag { get; init; }

    public (string Key, string Value)? Find { get; init; }

    public bool Similar { get; init; }

    /// <summary>The text the Search page searched last.</summary>
    public string? Search { get; init; }

    /// <summary>The note opened from the Search page, whose row gets the focus again.</summary>
    public string? SearchFocus { get; init; }

    public string? Decisions { get; init; }

    public string? Question { get; init; }

    public string? Board { get; init; }

    public (string Title, DateOnly Day)? Appointment { get; init; }

    public string Glossary { get; init; } = string.Empty;

    /// <summary>Whether a page takes the note's place or a panel stands above it.</summary>
    public bool Covered => Page != Page.None || Review || Tag is not null || Find is not null || Similar;

    /// <summary>The note's name for a plain note, else the name of the page or of the topmost panel.</summary>
    public string Name => Page != Page.None ? Page.ToString()
        : Review ? nameof(Review)
        : Tag is not null ? nameof(Tag)
        : Find is not null ? nameof(Find)
        : Similar ? nameof(Similar)
        : Note ?? string.Empty;

    /// <summary>The type name only, so no name or typed text ends up in a log by accident.</summary>
    public override string ToString() => nameof(PaneShown);

    /// <summary>A note with nothing over it.</summary>
    public static PaneShown Plain(string note) => new PaneShown { Note = note };

    /// <summary>What <paramref name="view"/> shows with the note <paramref name="note"/>, or null when it shows nothing.</summary>
    public static PaneShown? Of(PaneView view, string? note) => note is null && !view.Covered
        ? null
        : new PaneShown
        {
            Note = note,
            Page = view.Page,
            JournalReturn = view.JournalReturn,
            Review = view.ReviewShown,
            Tag = view.TagShown,
            Find = view.FindShown,
            Similar = view.SimilarShown,
            Search = view.SearchTitle ?? view.SearchShown,
            SearchFocus = view.SearchFocus,
            Decisions = view.DecisionsShown,
            Question = view.QuestionShown,
            Board = view.BoardShown,
            Appointment = view.AppointmentShown,
            Glossary = view.GlossaryShown,
        };

    /// <summary>
    /// Whether <paramref name="other"/> is the same stop: the same note, or the same page with the same subject. The text
    /// of a search, the glossary's filter and the tag inside Decisions and Tags make no other stop, nor does the note under
    /// a page.
    /// </summary>
    public bool Same(PaneShown other) => Page == other.Page && Page switch
    {
        Page.None => string.Equals(Note, other.Note, StringComparison.Ordinal) && SamePanels(other, tag: true),
        Page.Journal => true,
        Page.Tags => SamePanels(other, tag: false),
        Page.Board => string.Equals(Board, other.Board, StringComparison.Ordinal) && SamePanels(other, tag: true),
        Page.Appointment => Appointment == other.Appointment && SamePanels(other, tag: true),
        Page.Decide => string.Equals(Question, other.Question, StringComparison.Ordinal) && SamePanels(other, tag: true),
        _ => SamePanels(other, tag: true),
    };

    /// <summary>Whether <paramref name="other"/> has the same page with the same subject, whatever panels are shown.</summary>
    public bool SamePage(PaneShown other) => Page != Page.None && Page == other.Page && Page switch
    {
        Page.Board => string.Equals(Board, other.Board, StringComparison.Ordinal),
        Page.Appointment => Appointment == other.Appointment,
        Page.Decide => string.Equals(Question, other.Question, StringComparison.Ordinal),
        _ => true,
    };

    /// <summary>Gives <paramref name="view"/> this stop's page and panels; the note is the caller's.</summary>
    public void ApplyTo(PaneView view)
    {
        view.Page = Page;
        view.JournalReturn = JournalReturn;
        view.ReviewShown = Review;
        view.TagShown = Tag;
        view.FindShown = Find;
        view.SimilarShown = Similar;
        view.SearchShown = Search;
        view.SearchTitle = null;
        view.SearchFocus = SearchFocus;
        view.DecisionsShown = Decisions;
        view.QuestionShown = Question;
        view.BoardShown = Board;
        view.AppointmentShown = Appointment;
        view.GlossaryShown = Glossary;
    }

    /// <summary>This stop after the note oldName was renamed or moved to newName.</summary>
    public PaneShown Renamed(string oldName, string newName) => this with
    {
        Note = Note is null ? null : NoteTrail.RenamedName(Note, oldName, newName),
        SearchFocus = SearchFocus is null ? null : NoteTrail.RenamedName(SearchFocus, oldName, newName),
    };

    private bool SamePanels(PaneShown other, bool tag) =>
        Review == other.Review && Find == other.Find && Similar == other.Similar
        && (!tag || string.Equals(Tag, other.Tag, StringComparison.Ordinal));
}
