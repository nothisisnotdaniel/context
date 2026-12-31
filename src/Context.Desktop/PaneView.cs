using Microsoft.AspNetCore.Components;

namespace Context;

/// <summary>The pages that take the note's place in a pane; <see cref="None"/> shows the note.</summary>
internal enum Page
{
    None,
    Triage,
    People,
    Tags,
    Settings,
    Appointment,
    Board,
    Search,
    MailDigest,
    Journal,
    Done,
    Todos,
    Glossary,
    Decisions,
    Decide,
    OnThisDay,
}

/// <summary>
/// What one pane shows besides its note (job 1144): its page, the panels above the note, and what the steps back to a
/// view need. Main has one for the active pane and one for the other; without a split only the first is shown.
/// </summary>
internal sealed class PaneView
{
    public Page Page { get; set; }

    /// <summary>The page the journal was opened over; closing the journal returns to it.</summary>
    public Page JournalReturn { get; set; }

    public bool ReviewShown { get; set; }

    public string? TagShown { get; set; }

    public (string Key, string Value)? FindShown { get; set; }

    public bool SimilarShown { get; set; }

    /// <summary>The text the Search page was asked for, while <see cref="Page.Search"/> is shown.</summary>
    public string? SearchShown { get; set; }

    /// <summary>The text the Search page searched last, for the pane's label; null: <see cref="SearchShown"/>.</summary>
    public string? SearchTitle { get; set; }

    /// <summary>Bumped each time the search panel is asked for, so asking again for the same text starts it over.</summary>
    public int SearchRequest { get; set; }

    /// <summary>The note whose row Back to search focuses on the shown Search page (null: its input).</summary>
    public string? SearchFocus { get; set; }

    /// <summary>While set, the note came from the Search page with this query: Back to search shows it again (job 285).</summary>
    public (string Note, string Text)? SearchBack { get; set; }

    /// <summary>
    /// The Decisions view's tag (blank: every note) while <see cref="Page.Decisions"/> or a question's page over it is
    /// shown; null on a question's page that was opened without the view behind it.
    /// </summary>
    public string? DecisionsShown { get; set; }

    /// <summary>Job 1125: the label of the open question (1234, ab12-1234) while <see cref="Page.Decide"/> is shown.</summary>
    public string? QuestionShown { get; set; }

    /// <summary>The board's tag (normalized) while <see cref="Page.Board"/> is shown (job 242).</summary>
    public string? BoardShown { get; set; }

    /// <summary>The appointment page's title (raw) and day while <see cref="Page.Appointment"/> is shown.</summary>
    public (string Title, DateOnly Day)? AppointmentShown { get; set; }

    /// <summary>Job 380: the filter typed after /glossary, and a new number per request so the panel resets its field.</summary>
    public string GlossaryShown { get; set; } = string.Empty;

    public int GlossaryRequest { get; set; }

    /// <summary>
    /// Job 1156: the pane came back at start beside the active one, so its page and its editor don't take the focus as
    /// they load, which would make the pane active; ends when the pane becomes active.
    /// </summary>
    public bool Quiet { get; set; }

    /// <summary>The scroll top the pane gets after the next render (its note's editor stayed mounted).</summary>
    public double? RegionScroll { get; set; }

    /// <summary>The state slot of the trail entry shown (job 1150); a page is made anew when it changes.</summary>
    public PageSlot? Slot { get; set; }

    /// <summary>Bumped by each step, so the panels above the note are made anew and report their first load.</summary>
    public int Stepped { get; set; }

    /// <summary>The scroll top a step gives the pane once <see cref="StepWaits"/> first loads have rendered.</summary>
    public double StepScroll { get; set; }

    /// <summary>How many first loads the step's scroll place still waits for; 0: none is waiting.</summary>
    public int StepWaits { get; set; }

    /// <summary>Whether one of them is the first load of the note's new editor, under a panel.</summary>
    public bool StepEditor { get; set; }

    public NoteEditor? Editor { get; set; }

    public JournalPanel? Journal { get; set; }

    /// <summary>The pane's own element, its scroller while the view is split.</summary>
    public ElementReference Element { get; set; }

    /// <summary>Whether a page or a panel shows, so the pane has content without a note.</summary>
    public bool Covered =>
        Page != Page.None || ReviewShown || TagShown is not null || FindShown is not null || SimilarShown;

    /// <summary>The shown tag, find, review or similar panel counts only while the journal doesn't hide it.</summary>
    public bool PanelsShown => Page != Page.Journal;

    /// <summary>How many panels stand above the note or page.</summary>
    public int Panels =>
        (ReviewShown ? 1 : 0) + (TagShown is not null ? 1 : 0) + (FindShown is not null ? 1 : 0) + (SimilarShown ? 1 : 0);

    /// <summary>The title of the page (or, with none, of the topmost panel), as its heading says; null: only the note.</summary>
    public string? Title => Page switch
    {
        Page.Triage => "Inbox triage",
        Page.People => "People",
        Page.Tags => "Tags",
        Page.Settings => "Settings",
        Page.Appointment => AppointmentPanel.HeadingFor(AppointmentShown?.Title ?? string.Empty),
        Page.Board => BoardPanel.HeadingFor(BoardShown ?? string.Empty),
        Page.Search => SearchPanel.HeadingFor(SearchTitle ?? SearchShown ?? string.Empty),
        Page.MailDigest => "Mail digest",
        Page.Journal => "Journal",
        Page.Done => "Done log",
        Page.Todos => "Todos",
        Page.Glossary => "Glossary",
        Page.Decisions => DecisionsPanel.HeadingFor(DecisionsShown ?? string.Empty),
        Page.Decide => DecisionPanel.LabelFor(QuestionShown ?? string.Empty),
        Page.OnThisDay => "On this day",
        _ when ReviewShown => "Week review",
        _ when TagShown is { } tag => TagPanel.HeadingFor(tag),
        _ when FindShown is { } find => FindPanel.HeadingFor(find.Key, find.Value),
        _ when SimilarShown => "Similar notes",
        _ => null,
    };

    /// <summary>
    /// Job 1156: what of the pane is saved: its page and panels with their subject, without any typed text or filter, so no
    /// Find result, no chosen tag of the Tags page and nothing the journal hides.
    /// </summary>
    public IReadOnlyList<SplitPage> SavedPages()
    {
        if (!Covered)
        {
            return [];
        }

        string? word = PaneShown.WordOf(Page);
        SplitPage?[] pages =
        [
            Page switch
            {
                Page.Board => SplitPage.Of(word, BoardShown),
                Page.Appointment => SplitPage.Of(word, AppointmentShown?.Title, AppointmentShown?.Day),
                Page.Decide => SplitPage.Of(word, QuestionShown),
                _ => SplitPage.Of(word),
            },
            ReviewShown && PanelsShown ? SplitPage.Of(SplitPage.Review) : null,
            PanelsShown && Page != Page.Tags ? SplitPage.Of(SplitPage.Tag, TagShown) : null,
            SimilarShown && PanelsShown ? SplitPage.Of(SplitPage.Similar) : null,
        ];
        return SplitPage.InPane(pages.OfType<SplitPage>());
    }

    /// <summary>
    /// Whether this pane's page is the one <paramref name="view"/> has or returns to as <paramref name="page"/>: most
    /// pages exist once; a board, an appointment and a question only count with the same subject.
    /// </summary>
    public bool Shows(Page page, PaneView view) => page != Page.None && Page == page && page switch
    {
        Page.Board => string.Equals(BoardShown, view.BoardShown, StringComparison.Ordinal),
        Page.Appointment => AppointmentShown == view.AppointmentShown,
        Page.Decide => string.Equals(QuestionShown, view.QuestionShown, StringComparison.Ordinal),
        _ => true,
    };

    /// <summary>Takes over the tag or text the same page has in <paramref name="view"/>, which gives the page up.</summary>
    public void TakeSubject(PaneView view)
    {
        switch (Page)
        {
            case Page.Decisions when view.DecisionsShown is { } tag:
                DecisionsShown = tag;
                break;
            case Page.Search when view.SearchShown is { } text && !string.Equals(text, SearchTitle ?? SearchShown, StringComparison.Ordinal):
                SearchShown = text;
                SearchTitle = null;
                SearchFocus = null;
                SearchRequest++;
                break;
            case Page.Glossary when !string.Equals(GlossaryShown, view.GlossaryShown, StringComparison.Ordinal):
                GlossaryShown = view.GlossaryShown;
                GlossaryRequest++;
                break;
        }
    }
}
