namespace Context;

/// <summary>
/// The summary <c>SummaryDialog</c> shows (job 1096). Public only because a component parameter carries it, like
/// <see cref="AskedAiRequest"/>; nothing outside this assembly can create or read one.
/// </summary>
public sealed class ShownAiSummary
{
    internal ShownAiSummary(AiSummary summary)
    {
        Summary = summary;
    }

    internal AiSummary Summary { get; }

    public override string ToString() => nameof(ShownAiSummary);
}
