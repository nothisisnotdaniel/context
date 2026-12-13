namespace Context;

/// <summary>
/// The window icon file (job 284): <c>Assets/Context.ico</c> on Windows, else <c>Assets/Context.png</c>, under the
/// app's own folder. The macOS Dock icon comes from the bundle's <c>Contents/Resources/Context.icns</c> instead. Job 663:
/// once the saved theme applies, <see cref="IAppIcon"/> replaces both while the app runs with the bookmark in the
/// theme's accent, made from the two layers <see cref="Layers"/> reads.
/// </summary>
internal static class AppIcon
{
    /// <summary>
    /// The full path of the window icon under <paramref name="baseDirectory"/>, or <c>null</c> when that file does
    /// not exist (the window then keeps the default icon).
    /// </summary>
    public static string? File(string baseDirectory, bool windows)
    {
        string path = Path.Combine(baseDirectory, "Assets", windows ? "Context.ico" : "Context.png");
        return System.IO.File.Exists(path) ? path : null;
    }

    /// <summary>
    /// The running icon's layers (job 663), <c>Assets/Context-base.png</c> and <c>Assets/Context-bookmark.png</c> under
    /// <paramref name="baseDirectory"/>, or <c>null</c> when either is missing, can't be read or isn't a PNG of the
    /// same size as the other (the icon then stays as it is).
    /// </summary>
    public static (IconImage Base, IconImage Bookmark)? Layers(string baseDirectory)
    {
        try
        {
            string assets = Path.Combine(baseDirectory, "Assets");
            IconImage? under = IconPng.Read(System.IO.File.ReadAllBytes(Path.Combine(assets, "Context-base.png")));
            IconImage? bookmark = IconPng.Read(System.IO.File.ReadAllBytes(Path.Combine(assets, "Context-bookmark.png")));
            if (under is null || bookmark is null || under.Width != bookmark.Width || under.Height != bookmark.Height)
            {
                return null;
            }

            return (under, bookmark);
        }
        catch (Exception)
        {
            return null;
        }
    }
}
