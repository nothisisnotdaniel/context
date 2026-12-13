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
    /// same size as the other (the icon then stays as it is). A file that isn't a regular file or is over
    /// <see cref="MaxLayerBytes"/> isn't read.
    /// </summary>
    public static (IconImage Base, IconImage Bookmark)? Layers(string baseDirectory)
    {
        try
        {
            string assets = Path.Combine(baseDirectory, "Assets");
            IconImage? under = ReadLayer(Path.Combine(assets, "Context-base.png"));
            IconImage? bookmark = ReadLayer(Path.Combine(assets, "Context-bookmark.png"));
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

    /// <summary>The largest layer file <see cref="Layers"/> reads (the committed ones are well under 100 KB).</summary>
    public const long MaxLayerBytes = 4 * 1024 * 1024;

    // The PNG at path, or null when it isn't a regular file of at most MaxLayerBytes or isn't a PNG IconPng takes.
    private static IconImage? ReadLayer(string path)
    {
        FileInfo file = new FileInfo(path);
        if (!file.Exists || (file.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device)) != 0
            || file.Length > MaxLayerBytes)
        {
            return null;
        }

        return IconPng.Read(System.IO.File.ReadAllBytes(path));
    }
}
