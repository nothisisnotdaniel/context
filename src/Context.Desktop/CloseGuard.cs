namespace Context;

/// <summary>
/// Asked by the window's closing handler (<see cref="Closing"/>): with unsaved changes in the open note it cancels the
/// close and runs the save asynchronously (never blocking the window thread on the Blazor dispatcher). When the save
/// leaves nothing unsaved it calls the close action once; otherwise <c>Main</c> asks <c>Discard changes to
/// &lt;name&gt;?</c> and calls <see cref="Discard"/> on Discard; when the save throws, <c>Main</c> shows a red line and the
/// window stays open (job 616). A close while the save runs is cancelled and starts nothing; once the save has failed,
/// the next close saves and asks again, even while the page is still showing the question or the red line (job 1167).
/// One per app (a singleton).
/// </summary>
internal sealed class CloseGuard
{
    private readonly Action close;
    private readonly object gate = new();
    private Func<bool>? hasUnsaved;
    private Func<Task<bool>>? saveFirst;
    private Func<Task>? askDiscard;
    private Func<Task>? saveFailed;
    private bool allowed;
    private bool saving;

    /// <param name="close">Closes the window for good; it marshals the close onto the window thread itself.</param>
    public CloseGuard(Action close)
    {
        this.close = close;
    }

    /// <summary>
    /// Wires the guard to the page: <paramref name="unsaved"/> tells (without waiting) whether the open note has
    /// unsaved changes or a save pending, <paramref name="save"/> saves first (true when nothing unsaved is left) and
    /// <paramref name="ask"/> shows the discard question and <paramref name="failed"/> shows that a save threw.
    /// </summary>
    public void Attach(Func<bool> unsaved, Func<Task<bool>> save, Func<Task> ask, Func<Task> failed)
    {
        lock (gate)
        {
            hasUnsaved = unsaved;
            saveFirst = save;
            askDiscard = ask;
            saveFailed = failed;
        }
    }

    /// <summary>Unwires the page (it is gone); a later close proceeds.</summary>
    public void Detach()
    {
        lock (gate)
        {
            hasUnsaved = null;
            saveFirst = null;
            askDiscard = null;
            saveFailed = null;
        }
    }

    /// <summary>
    /// The window is closing: true cancels the close. Nothing unsaved (or a close already allowed) lets it proceed;
    /// otherwise the save starts in the background and the close is cancelled.
    /// </summary>
    public bool Closing()
    {
        Func<Task<bool>> save;
        Func<Task> ask;
        Func<Task> failed;
        lock (gate)
        {
            if (allowed || hasUnsaved is not { } unsaved || saveFirst is null || askDiscard is null || saveFailed is null
                || !unsaved())
            {
                return false;
            }

            if (saving)
            {
                return true;
            }

            saving = true;
            save = saveFirst;
            ask = askDiscard;
            failed = saveFailed;
        }

        _ = SaveThenCloseAsync(save, ask, failed);
        return true;
    }

    /// <summary>The user chose Discard in the close question: the window closes without saving.</summary>
    public void Discard() => CloseNow();

    /// <summary>
    /// Closes the window from the page (job 666, <c>Switch and close</c>; job 1175, <c>Close Context</c>): unsaved edits
    /// are saved first as on any close (the save then closes); with nothing unsaved the window closes at once.
    /// </summary>
    public void Close()
    {
        if (!Closing())
        {
            CloseNow();
        }
    }

    private async Task SaveThenCloseAsync(Func<Task<bool>> save, Func<Task> ask, Func<Task> failed)
    {
        bool saved = false;
        bool threw = false;
        try
        {
            saved = await save();
        }
        catch (Exception)
        {
            // The save threw (job 616): the window stays open and the page says so below.
            threw = true;
        }

        if (saved)
        {
            // saving stays set until CloseNow has set allowed, so no close in between starts a second save.
            CloseNow();
            return;
        }

        // Cleared before the page answers (job 1167): a close right after Cancel must ask again.
        lock (gate)
        {
            saving = false;
        }

        try
        {
            if (threw)
            {
                await failed();
            }
            else
            {
                await ask();
            }
        }
        catch (Exception)
        {
            // The page is gone or its callback threw; the window stays open and nothing is lost by closing it later.
        }
    }

    private void CloseNow()
    {
        lock (gate)
        {
            if (allowed)
            {
                return;
            }

            allowed = true;
        }

        close();
    }
}
