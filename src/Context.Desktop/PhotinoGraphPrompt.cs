namespace Context;

/// <summary>
/// The real start-up graph prompt (job 666), shown inside the main window by <c>GraphPromptView</c> before the graph's
/// stores exist (a native message box can't be shown before the window runs, and after a first window closes Photino
/// ends the process). <see cref="Ask"/> blocks a pool thread until a button answers; <see cref="Open"/> then lets the
/// window show the app.
/// </summary>
internal sealed class PhotinoGraphPrompt : IGraphPrompt
{
    private readonly object gate = new();
    private TaskCompletionSource<GraphPromptChoice>? answer;
    private string? text;
    private bool started;

    /// <summary>A prompt whose app is shown at once (the saved graph opened) or held back until <see cref="Open"/>.</summary>
    public PhotinoGraphPrompt(bool started)
    {
        this.started = started;
    }

    /// <summary>Raised on any thread when the question or the started state changes.</summary>
    public event Action? Changed;

    /// <summary>The question being asked, or null.</summary>
    public string? Text
    {
        get
        {
            lock (gate)
            {
                return text;
            }
        }
    }

    /// <summary>True once the graph's stores are built and the app may show.</summary>
    public bool Started
    {
        get
        {
            lock (gate)
            {
                return started;
            }
        }
    }

    /// <inheritdoc/>
    public GraphPromptChoice Ask(string question)
    {
        TaskCompletionSource<GraphPromptChoice> pending =
            new TaskCompletionSource<GraphPromptChoice>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (gate)
        {
            text = question;
            answer = pending;
        }

        Changed?.Invoke();
        return pending.Task.GetAwaiter().GetResult();
    }

    /// <summary>A button's answer; the first one counts.</summary>
    public void Answer(GraphPromptChoice choice)
    {
        TaskCompletionSource<GraphPromptChoice>? pending;
        lock (gate)
        {
            pending = answer;
            answer = null;
            text = null;
        }

        if (pending is not null)
        {
            pending.TrySetResult(choice);
            Changed?.Invoke();
        }
    }

    /// <summary>The app may show now.</summary>
    public void Open()
    {
        lock (gate)
        {
            started = true;
        }

        Changed?.Invoke();
    }
}
