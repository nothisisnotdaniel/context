namespace Context;

/// <summary>What <see cref="DesktopState.OpenQuestion"/> found.</summary>
internal enum QuestionViewKind
{
    /// <summary>The question is open; the other members are set.</summary>
    Open,

    /// <summary>No readable plain note has the open question any more: it was decided, removed or its note is gone.</summary>
    NotOpen,

    /// <summary>The index or the note can't be read.</summary>
    Unreadable,
}

/// <summary>
/// An open question with the note it stands in, read for deciding it (job 1125): the note's exact text and version, so
/// that a write is refused when the note changed since.
/// </summary>
internal sealed record QuestionView
{
    public QuestionView(QuestionViewKind kind)
    {
        Kind = kind;
    }

    public QuestionView(EditableNote note, DecisionQuestion question, string prefix, int number)
        : this(QuestionViewKind.Open)
    {
        Note = note;
        Question = question;
        Prefix = prefix;
        Number = number;
    }

    /// <summary>Returns only the type name: the contents are raw note text.</summary>
    public override string ToString() => nameof(QuestionView);

    /// <summary>What was found; read it first.</summary>
    public QuestionViewKind Kind { get; }

    /// <summary>The note as read, or <c>null</c> when the question is not open.</summary>
    public EditableNote? Note { get; }

    /// <summary>The question and its options (raw), or <c>null</c> when it is not open.</summary>
    public DecisionQuestion? Question { get; }

    /// <summary>The prefix the marker is written with in the note, in lower case.</summary>
    public string Prefix { get; } = string.Empty;

    /// <summary>The question's number.</summary>
    public int Number { get; }

    /// <summary>How it stands in Verdict (job 1136), or <c>null</c> when this app has no Verdict folder.</summary>
    public VerdictStanding? Standing { get; init; }

    /// <summary>The marker's token (<c>ab12-1234</c>), which the editor jumps to.</summary>
    public string Token => DecisionParser.Label(Prefix, Number);
}
