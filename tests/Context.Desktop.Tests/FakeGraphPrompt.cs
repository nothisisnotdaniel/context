namespace Context.Tests;

/// <summary>A start-up graph prompt that records the text it was asked and returns a set answer (job 666).</summary>
internal sealed class FakeGraphPrompt : IGraphPrompt
{
    public FakeGraphPrompt(GraphPromptChoice answer)
    {
        Answer = answer;
    }

    /// <summary>What <see cref="Ask"/> returns.</summary>
    public GraphPromptChoice Answer { get; }

    /// <summary>Every text asked, in order.</summary>
    public List<string> Asked { get; } = [];

    public GraphPromptChoice Ask(string text)
    {
        Asked.Add(text);
        return Answer;
    }
}
