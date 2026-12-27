namespace Context;

/// <summary>The <see cref="IPdfRenderer"/> of a system without one (#339): never available.</summary>
internal sealed class UnsupportedPdfRenderer : IPdfRenderer
{
    public bool Available => false;

    public Task<byte[]> Render(string html) => Task.FromException<byte[]>(new PlatformNotSupportedException());
}
