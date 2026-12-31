namespace Context;

/// <summary>
/// The feedback of the desktop window (job 455), shown by <see cref="StatusBarView"/> in the status bar along the
/// bottom. The ordinary message is the result of a save, share, move, copy, setting change or failed action. Each
/// <see cref="Show(string, string)"/> replaces what is shown and returns the message's id; <see cref="Clear"/> with
/// that id empties the bar only while the message is still the one shown, so one panel never clears another's message.
/// Job 1148: recovery warnings (<see cref="ShowRecovery"/>) are a list of their own. No message touches it; a warning
/// stays until <see cref="CloseWarning"/>.
/// Job 1077: next to the message it holds at most one <see cref="Offer"/> to undo a Done, which another message doesn't
/// end: only its pause, a newer Done, the undo itself or <see cref="EndOffer"/> does.
/// Thread-safe; <see cref="Changed"/> is raised after each change, on the thread that made it, and a throwing handler
/// is ignored.
/// </summary>
internal sealed class StatusBar
{
    private readonly object gate = new();
    private long next;
    private readonly IUndoPause pause;
    private Message current = Message.Empty;
    private UndoOffer? offer;

    // The open recovery warnings, newest first; replaced as a whole, so a list handed out never changes.
    private IReadOnlyList<Warning> warnings = [];

    // The id of an undo's result while its own pause runs, else 0.
    private long held;

    public StatusBar(IUndoPause pause)
    {
        this.pause = pause;
    }

    /// <summary>Raised after the shown message, the warnings, the offer or <see cref="View.Held"/> changed.</summary>
    public event Action? Changed;

    /// <summary>The text shown on one line; empty while nothing or a multi-line message is shown.</summary>
    public string Text
    {
        get
        {
            lock (gate)
            {
                return current.Text;
            }
        }
    }

    /// <summary>The colour class of <see cref="Text"/> (<c>grey</c>, <c>accent</c>, <c>red</c> or empty).</summary>
    public string Css
    {
        get
        {
            lock (gate)
            {
                return current.Css;
            }
        }
    }

    /// <summary>The lines of a multi-line message, each with its colour class; empty for a one-line message.</summary>
    public IReadOnlyList<(string Text, string Css)> Lines
    {
        get
        {
            lock (gate)
            {
                return current.Lines;
            }
        }
    }

    /// <summary>The message shown now, with its id (0 while the bar is empty); for <see cref="Restore"/>.</summary>
    public Message Current
    {
        get
        {
            lock (gate)
            {
                return current;
            }
        }
    }

    /// <summary>The Done that can be undone now; <c>null</c> without one.</summary>
    public UndoOffer? Offer
    {
        get
        {
            lock (gate)
            {
                return offer;
            }
        }
    }

    /// <summary>Everything the bar shows, read at once.</summary>
    public View Shown
    {
        get
        {
            lock (gate)
            {
                return new View(current, warnings, offer, held != 0 && current.Id == held);
            }
        }
    }

    /// <summary>
    /// Shows the result of a Done like <see cref="Show(string, string)"/> and offers <paramref name="undo"/> until the
    /// pause ends; an offer still open is replaced.
    /// </summary>
    public void ShowDone(string text, string css, DoneUndo undo)
    {
        long id = Set(
            new Message(0, DesktopText.OneLine(text), css, []),
            shown => offer = new UndoOffer(shown, DesktopText.OneLine(undo.Text), undo));
        _ = AfterPause(() => EndOffer(id));
    }

    /// <summary>
    /// Ends offer <paramref name="offerId"/> (a newer one stays) and shows the undo's result like
    /// <see cref="Show(string, string)"/>; it is <see cref="View.Held"/> until a pause of its own ends.
    /// </summary>
    public void ShowUndone(long offerId, string text, string css)
    {
        long id = Set(new Message(0, DesktopText.OneLine(text), css, []), shown =>
        {
            held = shown;
            if (offer?.Id == offerId)
            {
                offer = null;
            }
        });
        _ = AfterPause(() => Release(id));
    }

    /// <summary>Ends offer <paramref name="offerId"/>, unless a newer one replaced it. The message stays.</summary>
    public void EndOffer(long offerId)
    {
        lock (gate)
        {
            if (offer?.Id != offerId)
            {
                return;
            }

            offer = null;
        }

        Raise();
    }

    /// <summary>Shows <paramref name="text"/> (through <see cref="DesktopText.OneLine"/>) in <paramref name="css"/>.</summary>
    /// <returns>The message's id, for <see cref="Clear"/>.</returns>
    public long Show(string text, string css) => Set(new Message(0, DesktopText.OneLine(text), css, []));

    /// <summary>
    /// Adds the recovery warning <paramref name="text"/> (through <see cref="DesktopText.OneLine"/>) in
    /// <paramref name="css"/> on top of the open ones and empties the ordinary message. Unlike a message the warning
    /// wraps, can be focused and selected, stays until <see cref="CloseWarning"/>, and carries the
    /// <paramref name="paths"/> that <see cref="StatusBarView"/> lists under <c>Recovery paths</c> (none: no list).
    /// </summary>
    /// <returns>The warning's id, for <see cref="CloseWarning"/>; it is no message's id.</returns>
    public long ShowRecovery(string text, string css, RecoveryPathList paths)
    {
        long id;
        lock (gate)
        {
            next++;
            id = next;
            warnings = [new Warning(id, DesktopText.OneLine(text), css, paths), .. warnings];
            current = Message.Empty;
        }

        Raise();
        return id;
    }

    /// <summary>
    /// Closes warning <paramref name="id"/>; the other warnings, the message and every file on disk stay as they are.
    /// </summary>
    public void CloseWarning(long id)
    {
        lock (gate)
        {
            Warning[] left = [.. warnings.Where(warning => warning.Id != id)];
            if (left.Length == warnings.Count)
            {
                return;
            }

            warnings = left;
        }

        Raise();
    }

    /// <summary>Shows one line per item (each through <see cref="DesktopText.OneLine"/>) with its colour class.</summary>
    /// <returns>The message's id, for <see cref="Clear"/>.</returns>
    public long Show(IReadOnlyList<(string Text, string Css)> lines)
    {
        List<(string Text, string Css)> shown = [];
        foreach ((string text, string css) in lines)
        {
            shown.Insert(shown.Count, (DesktopText.OneLine(text), css));
        }

        return Set(new Message(0, string.Empty, string.Empty, shown));
    }

    /// <summary>
    /// A component's one status line: shows <paramref name="text"/> in <paramref name="css"/> and returns its id, or,
    /// for an empty text, clears the component's own message <paramref name="id"/> and returns 0.
    /// </summary>
    public long Update(long id, string text, string css)
    {
        if (text.Length == 0)
        {
            Clear(id);
            return 0;
        }

        return Show(text, css);
    }

    /// <summary>Empties the bar if message <paramref name="id"/> is the one shown; otherwise leaves it.</summary>
    public void Clear(long id)
    {
        lock (gate)
        {
            if (id == 0 || current.Id != id)
            {
                return;
            }

            current = Message.Empty;
        }

        Raise();
    }

    /// <summary>
    /// Shows <paramref name="before"/> again if message <paramref name="id"/> is still the one shown (the editor's
    /// <c>Saving…</c> after a save refused as busy); otherwise leaves the bar.
    /// </summary>
    public void Restore(long id, Message before)
    {
        lock (gate)
        {
            if (id == 0 || current.Id != id)
            {
                return;
            }

            current = before;
        }

        Raise();
    }

    // Ends the hold of an undo's result, unless a newer one took over.
    private void Release(long id)
    {
        lock (gate)
        {
            if (held != id)
            {
                return;
            }

            held = 0;
        }

        Raise();
    }

    private async Task AfterPause(Action end)
    {
        try
        {
            await pause.WaitAsync().ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Nobody awaits this task; a pause that fails counts as over, so no offer stays for ever.
        }

        end();
    }

    // Shows the message under a new id; also (if any) runs with that id in the same step.
    private long Set(Message message, Action<long>? also = null)
    {
        long id;
        lock (gate)
        {
            next++;
            id = next;
            current = message with { Id = id };
            also?.Invoke(id);
        }

        Raise();
        return id;
    }

    private void Raise()
    {
        try
        {
            Changed?.Invoke();
        }
        catch (Exception)
        {
            // A broken listener must not break the action that showed the message.
        }
    }

    /// <summary>What the bar shows at one moment.</summary>
    /// <param name="Message">The message (<see cref="Message.Empty"/> for none).</param>
    /// <param name="Warnings">The open recovery warnings, newest first.</param>
    /// <param name="Offer">The Done that can be undone, or <c>null</c>.</param>
    /// <param name="Held">Whether the message is an undo's result whose pause still runs.</param>
    internal readonly record struct View(
        Message Message, IReadOnlyList<Warning> Warnings, UndoOffer? Offer, bool Held);

    /// <summary>One open recovery warning.</summary>
    internal sealed record Warning
    {
        public Warning(long id, string text, string css, RecoveryPathList paths)
        {
            Id = id;
            Text = text;
            Css = css;
            Paths = paths;
        }

        public long Id { get; }

        public string Text { get; }

        public string Css { get; }

        public RecoveryPathList Paths { get; }
    }

    /// <summary>One offer to undo a Done. Its id is the id of the message that announced it.</summary>
    internal sealed record UndoOffer
    {
        public UndoOffer(long id, string text, DoneUndo undo)
        {
            Id = id;
            Text = text;
            Undo = undo;
        }

        /// <summary>Returns only the type name, so the todo's text never leaks through formatting.</summary>
        public override string ToString() => nameof(UndoOffer);

        public long Id { get; }

        /// <summary>The todo's text on one line.</summary>
        public string Text { get; }

        public DoneUndo Undo { get; }
    }

    /// <summary>One shown message: its id (0 for none), one-line text and class, or its lines.</summary>
    internal sealed record Message
    {
        public Message(long id, string text, string css, IReadOnlyList<(string Text, string Css)> lines)
        {
            Id = id;
            Text = text;
            Css = css;
            Lines = lines;
        }

        /// <summary>The empty bar.</summary>
        public static Message Empty { get; } = new(0, string.Empty, string.Empty, []);

        public long Id { get; init; }

        public string Text { get; }

        public string Css { get; }

        public IReadOnlyList<(string Text, string Css)> Lines { get; }
    }
}
