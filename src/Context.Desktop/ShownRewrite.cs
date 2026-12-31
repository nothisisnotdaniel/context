namespace Context;

/// <summary>
/// The rewrite <c>RewriteDialog</c> shows (job 1116). Public only because a component parameter carries it, like
/// <see cref="AskedAiRequest"/>; nothing outside this assembly can create or read one.
/// </summary>
public sealed class ShownRewrite
{
    internal ShownRewrite(AiRewriteKind kind, string passage, string? text)
    {
        Kind = kind;
        Passage = passage;
        Text = text;
    }

    internal AiRewriteKind Kind { get; }

    /// <summary>The passage as it was sent.</summary>
    internal string Passage { get; }

    /// <summary>Its rewrite, or <c>null</c> while Claude writes.</summary>
    internal string? Text { get; }

    /// <summary>Only the type name, so the text never leaks through formatting.</summary>
    public override string ToString() => nameof(ShownRewrite);
}
