namespace Context.Tests;

/// <summary>A PDF renderer (#339) that records the HTML it gets and answers what a test set; it opens no web view.</summary>
internal sealed class FakePdfRenderer : IPdfRenderer
{
    private readonly List<string> pages = [];
    private readonly TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public bool Available { get; set; } = true;

    /// <summary>The bytes a render gives.</summary>
    public byte[] Pdf { get; set; } = "%PDF-1.4 fake"u8.ToArray();

    /// <summary>When set, a render throws this.</summary>
    public Exception? Throws { get; set; }

    /// <summary>When set, a render waits for it before it answers.</summary>
    public TaskCompletionSource? Hold { get; set; }

    /// <summary>Runs in a render right before it answers.</summary>
    public Action? BeforeAnswer { get; set; }

    /// <summary>Ends when the first render has started.</summary>
    public Task Started => started.Task;

    /// <summary>The page of every render so far, oldest first.</summary>
    public IReadOnlyList<string> Pages
    {
        get
        {
            lock (pages)
            {
                return pages.ToArray();
            }
        }
    }

    public async Task<byte[]> Render(string html)
    {
        lock (pages)
        {
            pages.Add(html);
        }

        started.TrySetResult();
        if (Hold is { } hold)
        {
            await hold.Task;
        }

        BeforeAnswer?.Invoke();
        return Throws is { } failure ? throw failure : Pdf;
    }
}
