namespace Context;

/// <summary>The answer to the start-up graph prompt (job 666).</summary>
internal enum GraphPromptChoice
{
    /// <summary>Save <c>default</c> as the choice and start on it.</summary>
    OpenDefault,

    /// <summary>Exit; nothing is written.</summary>
    Quit,
}

/// <summary>
/// Asks what to do when the saved graph can't be opened at start (job 666). The real one is
/// <see cref="PhotinoGraphPrompt"/>, shown inside the main window; tests use a fake. <see cref="Ask"/> blocks until the
/// answer is given, so it is never called on the window's thread.
/// </summary>
internal interface IGraphPrompt
{
    /// <summary>Shows <paramref name="text"/> with <c>Open default</c> and <c>Quit</c> and returns the answer.</summary>
    public GraphPromptChoice Ask(string text);
}
