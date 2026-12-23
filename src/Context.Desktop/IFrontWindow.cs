namespace Context;

/// <summary>
/// The window a show request of a second desktop copy brings back to the front (job 518, see
/// <see cref="FrontRaise.Bring"/>): the Win32 window on Windows, Photino's calls elsewhere, a fake in the tests.
/// </summary>
internal interface IFrontWindow
{
    /// <summary>Runs <paramref name="action"/> on the window's thread.</summary>
    public void Invoke(Action action);

    /// <summary>True while the window is minimized; read fresh on every request.</summary>
    public bool IsMinimized { get; }

    /// <summary>Restores the minimized window.</summary>
    public void Restore();

    /// <summary>Raises the window above the others; true when it is now the window in front.</summary>
    public bool Raise();

    /// <summary>Flashes the window's taskbar button until it comes to the front (when the raise was refused).</summary>
    public void Flash();
}
