namespace Context;

/// <summary>
/// The desktop's start-up graph (job 666): the saved choice of <c>graphs.json</c> (no flag, no variable), checked like
/// every open. When it can't be opened, <see cref="IGraphPrompt"/> asks: <c>Open default</c> saves <c>default</c> (this
/// file's one <see cref="GraphRegistry.SaveChoice"/>) and starts on it, <c>Quit</c> exits with nothing written.
/// </summary>
internal sealed class GraphStart
{
    /// <summary>The prompt line when <c>graphs.json</c> can't be read, so no graph name is known.</summary>
    public const string UnreadablePrompt = "Context can't read graphs.json.";

    /// <summary>The window title of a test start, so nobody takes it for the real app.</summary>
    public const string TestTitle = "Context (test folder)";

    private readonly GraphRegistry registry;

    public GraphStart(GraphRegistry registry)
    {
        this.registry = registry;
    }

    /// <summary>
    /// The window title: <c>Context</c> for <c>default</c>, <c>Context · &lt;name&gt;</c> otherwise; in a test start
    /// (job 1173, <see cref="DesktopHome.IsTest"/>) always <see cref="TestTitle"/>.
    /// </summary>
    public static string Title(string graph, bool testStart) =>
        testStart ? TestTitle : GraphRegistry.IsDefault(graph) ? "Context" : $"Context · {DesktopText.OneLine(graph)}";

    /// <summary>The prompt line for a failed <paramref name="resolution"/>.</summary>
    public static string PromptText(GraphResolution resolution) =>
        resolution.Kind == GraphResolveKind.Failed && resolution.Name is { } name && resolution.Reason is { } reason
            ? $"Context can't open graph {DesktopText.OneLine(name)}: {reason}."
            : UnreadablePrompt;

    /// <summary>The saved graph without asking: opened, or the failure the prompt is about. Never writes.</summary>
    public GraphResolution TryOpen() => registry.Resolve(null, null);

    /// <summary>
    /// Asks <paramref name="prompt"/> about the failed <paramref name="failure"/>: null for <c>Quit</c> (nothing
    /// written); for <c>Open default</c> the choice is saved (a refused or failed save still starts on <c>default</c>,
    /// the file is left as it is) and the default graph is returned.
    /// </summary>
    public GraphResolution? Ask(GraphResolution failure, IGraphPrompt prompt)
    {
        if (prompt.Ask(PromptText(failure)) != GraphPromptChoice.OpenDefault)
        {
            return null;
        }

        _ = registry.SaveChoice(GraphRegistry.DefaultName);
        return new GraphResolution(GraphResolveKind.Opened, GraphRegistry.DefaultName, registry.AppFolder, null, GraphRegistry.DefaultName);
    }

    /// <summary>The start-up graph: opened at once, or asked about; null when the answer is <c>Quit</c>.</summary>
    public GraphResolution? Resolve(IGraphPrompt prompt)
    {
        GraphResolution first = TryOpen();
        return first.Kind == GraphResolveKind.Opened ? first : Ask(first, prompt);
    }
}
