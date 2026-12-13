using Photino.NET;

namespace Context;

/// <summary>
/// The real <see cref="IAppIcon"/> off macOS (job 663): writes the icon with the accent bookmark to
/// <c>&lt;app folder&gt;/.desktop/app-icon.ico</c> on Windows (<see cref="AccentIcon.Ico"/>) or <c>app-icon.png</c> elsewhere
/// (<see cref="AccentIcon.Png"/>), as a new temp file through <see cref="PrivateFile"/> moved over the old one, then
/// sets it as the window's icon on the window's thread. It is Context's own derived image, never user data, in the
/// owner-only <c>.desktop</c> folder. Before the window exists, without layers, for the accent shown last and on any
/// failure the icon stays as it was.
/// </summary>
internal sealed class WindowAppIcon : IAppIcon
{
    private readonly string folder;
    private readonly bool windows;
    private readonly Func<PhotinoWindow?> window;
    private readonly (IconImage Base, IconImage Bookmark)? layers;
    private readonly object gate = new();
    private string? shown;

    public WindowAppIcon(string root, bool windows, Func<PhotinoWindow?> window, (IconImage Base, IconImage Bookmark)? layers)
    {
        folder = Path.Combine(root, DesktopRequest.FolderName);
        this.windows = windows;
        this.window = window;
        this.layers = layers;
    }

    public Task Show(string accent) => Task.Run(() => Apply(accent));

    private void Apply(string accent)
    {
        try
        {
            lock (gate)
            {
                if (layers is not { } parts || window() is not { } shownIn
                    || string.Equals(accent, shown, StringComparison.Ordinal))
                {
                    return;
                }

                IconImage image = AccentIcon.Compose(parts.Base, parts.Bookmark, accent);
                byte[] bytes = windows ? AccentIcon.Ico(image) : AccentIcon.Png(image);
                string path = Path.Combine(folder, windows ? "app-icon.ico" : "app-icon.png");
                Write(path, bytes);
                shownIn.Invoke(() => shownIn.SetIconFile(path));
                shown = accent;
            }
        }
        catch (Exception)
        {
            // The icon stays as it was; the next theme tries again.
        }
    }

    private void Write(string path, byte[] bytes)
    {
        PrivateFile.CreateFolder(folder);
        string temp = Path.Combine(folder, $".app-icon.{Guid.NewGuid():N}.tmp");
        try
        {
            PrivateFile.Write(temp, bytes);
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }
}
