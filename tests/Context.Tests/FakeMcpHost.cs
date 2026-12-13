namespace Context.Tests;

/// <summary>
/// An <see cref="IMcpHost"/> in memory (job 668): records the root of every <see cref="Serve"/> call and returns a set
/// exit code. It serves nothing and never reads the standard input.
/// </summary>
internal sealed class FakeMcpHost : IMcpHost
{
    private readonly List<string> roots = [];

    /// <summary>What <see cref="Serve"/> returns.</summary>
    public int Code { get; init; }

    /// <summary>The roots served so far, in order.</summary>
    public IReadOnlyList<string> Roots => roots;

    public int Serve(string root)
    {
        roots.Add(root);
        return Code;
    }
}
