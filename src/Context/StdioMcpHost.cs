namespace Context;

/// <summary>
/// The <see cref="IMcpHost"/> of <c>context mcp</c> (job 668): runs <see cref="ContextMcpServer"/> over the two given
/// streams and waits until the client closes the input. <c>Program.cs</c> builds it over the process's standard
/// input and output; this class names no console itself.
/// </summary>
internal sealed class StdioMcpHost : IMcpHost
{
    private readonly Stream input;
    private readonly Stream output;
    private readonly Func<DateOnly> today;
    private readonly TimeZoneInfo zone;
    private readonly ICommitLog commitLog;

    /// <param name="input">The client's messages.</param>
    /// <param name="output">Where the protocol messages go; nothing else is written there.</param>
    /// <param name="today">The local date, taken once when serving starts.</param>
    /// <param name="zone">The calendar's zone.</param>
    /// <param name="commitLog">Reads the commits of a work item.</param>
    public StdioMcpHost(Stream input, Stream output, Func<DateOnly> today, TimeZoneInfo zone, ICommitLog commitLog)
    {
        this.input = input;
        this.output = output;
        this.today = today;
        this.zone = zone;
        this.commitLog = commitLog;
    }

    /// <inheritdoc/>
    public int Serve(string root) =>
        new ContextMcpServer(input, output, root, today(), zone, commitLog)
            .RunAsync(CancellationToken.None)
            .GetAwaiter()
            .GetResult();
}
