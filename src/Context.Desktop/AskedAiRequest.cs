namespace Context;

/// <summary>
/// The AI request <c>AiRequestDialog</c> asks about (job 1087): a preview of the layer, so the dialog can show nothing
/// but what is sent. Public only because a component parameter carries it; nothing outside this assembly can create or
/// read one.
/// </summary>
public sealed class AskedAiRequest
{
    internal AskedAiRequest(AiPreview preview)
    {
        Preview = preview;
    }

    internal AiPreview Preview { get; }

    public override string ToString() => nameof(AskedAiRequest);
}
