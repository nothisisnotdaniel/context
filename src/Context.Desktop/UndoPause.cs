namespace Context;

/// <summary>
/// How long the status bar offers <c>Undo</c> after a todo was marked done, and how long focus mode shows the result of
/// that undo (job 1077). Tests replace it with a pause that ends only when they say so.
/// </summary>
internal interface IUndoPause
{
    /// <summary>Completes when the pause has elapsed.</summary>
    public Task WaitAsync();
}

/// <summary>The real pause: <see cref="Pause"/> on the clock.</summary>
internal sealed class UndoPause : IUndoPause
{
    /// <summary>How long Undo is offered (10 seconds).</summary>
    public static readonly TimeSpan Pause = TimeSpan.FromSeconds(10);

    public Task WaitAsync() => Task.Delay(Pause);
}
