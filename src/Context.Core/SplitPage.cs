using System.Globalization;

namespace Context;

/// <summary>
/// One page or panel of a saved split view pane (job 1156): a fixed stored word and, for the few that exist once per
/// subject, that subject. Never a search text, a filter or anything else that was typed into a page. Values come from
/// <c>settings.json</c>, so <see cref="Of"/> checks them.
/// </summary>
internal sealed record SplitPage
{
    /// <summary>The longest subject; a longer one is neither saved nor read.</summary>
    public const int MaxSubject = 500;

    public const string Triage = "triage";
    public const string People = "people";
    public const string Tags = "tags";
    public const string Settings = "settings";
    public const string Appointment = "appointment";
    public const string Board = "board";
    public const string Search = "search";
    public const string MailDigest = "mail-digest";
    public const string Journal = "journal";
    public const string Done = "done";
    public const string Todos = "todos";
    public const string Glossary = "glossary";
    public const string Decisions = "decisions";
    public const string Question = "question";
    public const string OnThisDay = "on-this-day";
    public const string Review = "review";
    public const string Tag = "tag";
    public const string Similar = "similar";

    // The pages that take the note's place, then the panels above it in the order they are stored.
    private static readonly string[] Full =
    [
        Triage, People, Tags, Settings, Appointment, Board, Search, MailDigest, Journal, Done, Todos, Glossary, Decisions, Question, OnThisDay,
    ];

    private static readonly string[] Panels = [Review, Tag, Similar];

    /// <summary>The most a pane holds: one page and the three panels.</summary>
    public const int MaxInPane = 4;

    private SplitPage(string word, string? subject, DateOnly? day)
    {
        Word = word;
        Subject = subject;
        Day = day;
    }

    /// <summary>The stored word, one of the constants.</summary>
    public string Word { get; }

    /// <summary>The tag of a board or tag panel, the title of an appointment, the label of a question; else null.</summary>
    public string? Subject { get; }

    /// <summary>The day of an appointment; else null.</summary>
    public DateOnly? Day { get; }

    /// <summary>
    /// The page <paramref name="word"/> stands for, or null for an unknown word or a subject that is missing, malformed or
    /// over <see cref="MaxSubject"/> characters. A subject the page doesn't have is dropped.
    /// </summary>
    public static SplitPage? Of(string? word, string? subject = null, DateOnly? day = null)
    {
        switch (word)
        {
            case Board or Tag:
                return Fits(subject) && BoardView.TryNormalizeTag(subject!, out string tag) ? new SplitPage(word, tag, null) : null;
            case Appointment:
                return Fits(subject) && day is not null ? new SplitPage(word, subject, day) : null;
            case Question:
                return Fits(subject) && DecisionParser.TryParseReference(subject!, out _) ? new SplitPage(word, subject, null) : null;
            default:
                return word is not null && (Full.Contains(word, StringComparer.Ordinal) || Panels.Contains(word, StringComparer.Ordinal))
                    ? new SplitPage(word, null, null)
                    : null;
        }
    }

    /// <summary>
    /// What one pane can show of <paramref name="pages"/>, in the stored order: the first page, then the first of each panel.
    /// The Journal hides the panels, and on the Tags page a tag is only a choice made there, so these are left out.
    /// </summary>
    public static IReadOnlyList<SplitPage> InPane(IEnumerable<SplitPage> pages)
    {
        List<SplitPage> all = pages.ToList();
        List<SplitPage> kept = [];
        SplitPage? page = all.FirstOrDefault(p => Full.Contains(p.Word, StringComparer.Ordinal));
        if (page is not null)
        {
            kept.Add(page);
        }

        if (page?.Word != Journal)
        {
            foreach (string panel in Panels)
            {
                if (!(panel == Tag && page?.Word == Tags) && all.Find(p => p.Word == panel) is { } shown)
                {
                    kept.Add(shown);
                }
            }
        }

        return kept;
    }

    /// <summary>The type name only, so no title or tag ends up in a log by accident.</summary>
    public override string ToString() => nameof(SplitPage);

    private static bool Fits(string? subject) => subject is not null && subject.Length <= MaxSubject;
}
