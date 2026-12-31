namespace Context;

/// <summary>
/// The modifier keys of the click that is being handled (job 1144): a click with Cmd (Ctrl outside macOS) opens its note
/// or page in the split view's other pane. The keys travel with the click's own asynchronous flow, through the callbacks
/// of the components in between, so another event, even one handled meanwhile, never sees them.
/// </summary>
internal static class PaneClick
{
    private static readonly AsyncLocal<Keys> Held = new();

    /// <summary>Whether the click being handled asks for the other pane; false outside a click.</summary>
    public static bool OtherPane(bool isMac) => isMac ? Held.Value.Meta : Held.Value.Ctrl;

    /// <summary>Runs an event's callback with the click's modifier keys set for its flow only.</summary>
    public static Task During(bool ctrl, bool meta, Func<Task> callback)
    {
        Keys before = Held.Value;
        Held.Value = new Keys(ctrl, meta);
        try
        {
            return callback();
        }
        finally
        {
            Held.Value = before;
        }
    }

    /// <summary>A click in the editor, which tells whether its platform's key was held.</summary>
    public static Task During(bool other, Func<Task> callback) => During(other, other, callback);

    private readonly record struct Keys(bool Ctrl, bool Meta);
}
