namespace Context;

/// <summary>Serves a graph to an MCP client (job 668: <c>context mcp</c>); <see cref="Cli"/> calls it, tests fake it.</summary>
internal interface IMcpHost
{
    /// <summary>Serves the data folder <paramref name="root"/> until the client closes the connection; returns the exit code.</summary>
    public int Serve(string root);
}
