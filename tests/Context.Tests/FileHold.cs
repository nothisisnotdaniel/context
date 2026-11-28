namespace Context.Tests;

/// <summary>
/// PR #7: keeps a file from being removed in a test, shared by the Core and Desktop test projects. Windows holds an
/// open handle; elsewhere the file's folder is made read-only, which does not stop root.
/// </summary>
internal static class FileHold
{
    private static readonly Lazy<bool> Works = new(Probe);

    /// <summary>
    /// False when <see cref="HoldOpen"/> can't block a delete here (running as root on a Unix file system), so a test
    /// that relies on it returns early instead of failing.
    /// </summary>
    public static bool Blocks => Works.Value;

    /// <summary>Keeps <paramref name="path"/> from being removed until disposed.</summary>
    public static IDisposable HoldOpen(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        }
        string folder = Path.GetDirectoryName(path)!;
        UnixFileMode mode = File.GetUnixFileMode(folder);
        File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        return new Restore(() =>
        {
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(folder, mode);
            }
        });
    }

    // Holds a file in a scratch folder and tries to delete it: true when the delete is refused.
    private static bool Probe()
    {
        string folder = Path.Combine(Path.GetTempPath(), "context-hold-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string file = Path.Combine(folder, "held");
        File.WriteAllText(file, "x");
        try
        {
            using (HoldOpen(file))
            {
                try
                {
                    File.Delete(file);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    return true;
                }
            }

            return File.Exists(file);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private sealed class Restore(Action undo) : IDisposable
    {
        public void Dispose() => undo();
    }
}
