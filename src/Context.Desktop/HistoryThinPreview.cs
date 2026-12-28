namespace Context;

/// <summary>The user's answer to thinning out note versions by age (job 1092).</summary>
internal enum ThinByAgeAnswer
{
    /// <summary>Not asked or not answered yet in this graph.</summary>
    NotAnswered,

    /// <summary>Each kept version thins its note.</summary>
    Agreed,

    /// <summary><c>Not now</c>: the History panel offers it.</summary>
    Declined,

    /// <summary><c>settings.json</c> can't be read: nothing is thinned and nothing is asked.</summary>
    Unreadable,
}

/// <summary>One line of the preview: a note's raw name and how many of its versions would go.</summary>
internal sealed record HistoryThinNote
{
    public HistoryThinNote(string name, bool sensitive, int count)
    {
        Name = name;
        Sensitive = sensitive;
        Count = count;
    }

    public string Name { get; }

    public bool Sensitive { get; }

    public int Count { get; }

    public override string ToString() => nameof(HistoryThinNote);
}

/// <summary>What thinning by age would remove now: one line per note that would lose a version (none: nothing would go).</summary>
internal sealed record HistoryThinPreview
{
    public HistoryThinPreview(IReadOnlyList<HistoryThinNote> notes)
    {
        Notes = notes;
    }

    public IReadOnlyList<HistoryThinNote> Notes { get; }

    /// <summary>How many versions would go from all notes together.</summary>
    public int Versions => Notes.Sum(n => n.Count);

    public static HistoryThinPreview Of(ThinnableHistory history) =>
        new HistoryThinPreview([.. history.Notes.Select(n => new HistoryThinNote(n.Note.Name, n.Sensitive, n.Count))]);

    public override string ToString() => nameof(HistoryThinPreview);
}
