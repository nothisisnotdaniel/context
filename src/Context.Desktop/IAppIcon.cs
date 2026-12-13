namespace Context;

/// <summary>
/// Job 663: the running app's icon with its bookmark in the theme's accent: the Dock icon on macOS, the window and
/// taskbar icon elsewhere. <c>Main</c> calls it each time it applies the saved theme (never for an unsaved preview).
/// The icon the app's bundle and exe carry for when it isn't running is never changed.
/// </summary>
internal interface IAppIcon
{
    /// <summary>
    /// Shows the icon with its bookmark in <paramref name="accent"/> (<c>#rrggbb</c>). An accent equal to the last one
    /// shown does nothing; a failure leaves the icon as it was and never reaches the caller.
    /// </summary>
    public Task Show(string accent);
}
