namespace Context;

/// <summary>
/// The bytes one import may still read of its images and assets (job 927): one per <c>ImportNote</c> call and one per
/// <see cref="LogseqImport.ImportGraph"/> call, limited to <see cref="NoteStore.MaxImportTotalBytes"/>. Files are taken
/// in order; a file is taken in full before it is read, so one that a later check rejects still counts.
/// </summary>
internal sealed class ImportBudget
{
    private readonly long limit;

    public ImportBudget(long limit)
    {
        this.limit = limit;
    }

    /// <summary>The bytes taken so far.</summary>
    public long Taken { get; private set; }

    /// <summary>
    /// True, adding <paramref name="bytes"/> to <see cref="Taken"/>, when they fit (<c>Taken + bytes</c> is at most the
    /// limit); false, taking nothing, when they don't.
    /// </summary>
    public bool TryTake(long bytes)
    {
        if (bytes < 0 || Taken + bytes > limit)
        {
            return false;
        }

        Taken += bytes;
        return true;
    }
}

/// <summary>
/// Thrown by <see cref="NoteStore.ReadImportImage(string, ImportBudget)"/> when the file would take its import over the
/// total (job 927); the file was not read. The message is fixed.
/// </summary>
internal sealed class ImportOverTotalException : Exception
{
    public ImportOverTotalException()
        : base("Over the import total.")
    {
    }
}
