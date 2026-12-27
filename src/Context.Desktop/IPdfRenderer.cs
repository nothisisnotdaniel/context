namespace Context;

/// <summary>
/// Turns a shared note's HTML page into an A4 PDF (#339) with the web view the system ships. Only the real renderers,
/// chosen in <c>Program.cs</c>, touch a web view; tests use a fake.
/// </summary>
internal interface IPdfRenderer
{
    /// <summary>False where no renderer exists; Share then offers no PDF.</summary>
    public bool Available { get; }

    /// <summary>
    /// The PDF bytes of the whole page <paramref name="html"/>: A4 with 56 pt margins, no page scripts, nothing loaded but
    /// that page. Throws on any failure and when it takes longer than its time limit.
    /// </summary>
    public Task<byte[]> Render(string html);
}
