namespace Context;

/// <summary>
/// Brings the window back on a show request of a second desktop copy (job 315, job 518): on the window's thread it
/// restores the window when it is minimized at that request, raises it, and flashes its taskbar button when the raise
/// is refused. No native call and no Photino here: the window does those (<see cref="IFrontWindow"/>).
/// </summary>
internal static class FrontRaise
{
    /// <summary>
    /// Runs restore (only when <see cref="IFrontWindow.IsMinimized"/>), raise and, when the raise is refused, flash
    /// inside one <see cref="IFrontWindow.Invoke"/>. Never throws: a failure, also from <c>Invoke</c> while the window
    /// closes, leaves the window where it is and never reaches the watcher's pool thread.
    /// </summary>
    public static void Bring(IFrontWindow window)
    {
        try
        {
            window.Invoke(() =>
            {
                try
                {
                    if (window.IsMinimized)
                    {
                        window.Restore();
                    }

                    if (!window.Raise())
                    {
                        window.Flash();
                    }
                }
                catch (Exception)
                {
                    // The window stays where it is.
                }
            });
        }
        catch (Exception)
        {
            // The window is closing or gone.
        }
    }
}
