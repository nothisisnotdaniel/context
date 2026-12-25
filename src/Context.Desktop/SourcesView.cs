namespace Context;

/// <summary>How reading a note's sources ended (job 660).</summary>
internal enum SourcesViewKind
{
    /// <summary>The note was read; <see cref="SourcesView.Sources"/> holds its sources (maybe none).</summary>
    Found,

    /// <summary>The note is gone or couldn't be read.</summary>
    Unreadable,
}

/// <summary>
/// The open note's sources for the Sources box (<see cref="DesktopState.Sources"/>): the kind, the sources (raw note
/// text), whether a mail source can be opened now (the Outlook setting is on and Outlook can be read here) and whether
/// the note has a mail source at all (job 932).
/// </summary>
internal sealed record SourcesView
{
    public SourcesView(SourcesViewKind kind, IReadOnlyList<NoteSource> sources, bool mailOpenable, bool hasMail)
    {
        Kind = kind;
        Sources = sources;
        MailOpenable = mailOpenable;
        HasMail = hasMail;
    }

    /// <summary>The view of a note that couldn't be read.</summary>
    public static SourcesView Unreadable { get; } = new(SourcesViewKind.Unreadable, [], false, false);

    public SourcesViewKind Kind { get; }

    public IReadOnlyList<NoteSource> Sources { get; }

    public bool MailOpenable { get; }

    /// <summary>
    /// True when a source is a mail, from the parsed note text only (job 932); with <see cref="MailOpenable"/> false it
    /// means the mail could be opened once Outlook is on.
    /// </summary>
    public bool HasMail { get; }

    /// <summary>Only the type name, like the other view records.</summary>
    public override string ToString() => nameof(SourcesView);
}
