namespace Context;

/// <summary>One graph of Settings' Graphs section (job 666).</summary>
internal sealed record GraphRow
{
    public GraphRow(string name, string path, bool open, bool saved, bool registered)
    {
        Name = name;
        Path = path;
        Open = open;
        Saved = saved;
        Registered = registered;
    }

    /// <summary>The graph's name as registered (raw).</summary>
    public string Name { get; }

    /// <summary>The graph's folder (raw); empty when unknown.</summary>
    public string Path { get; }

    /// <summary>True for the graph this window opened.</summary>
    public bool Open { get; }

    /// <summary>True for the saved choice the next start opens.</summary>
    public bool Saved { get; }

    /// <summary>True for a graph of <c>graphs.json</c>; false for <c>default</c>.</summary>
    public bool Registered { get; }

    /// <summary>Only the type name, like the view records.</summary>
    public override string ToString() => nameof(GraphRow);
}

/// <summary>Settings' Graphs section (job 666): every graph, or the flag when <c>graphs.json</c> can't be read.</summary>
internal sealed record GraphsView
{
    public GraphsView(IReadOnlyList<GraphRow> rows, bool unreadable)
    {
        Rows = rows;
        Unreadable = unreadable;
    }

    /// <summary><c>default</c> first, then the registered graphs in registry order.</summary>
    public IReadOnlyList<GraphRow> Rows { get; }

    /// <summary>True when <c>graphs.json</c> could not be read.</summary>
    public bool Unreadable { get; }

    /// <summary>Only the type name, like the view records.</summary>
    public override string ToString() => nameof(GraphsView);
}
