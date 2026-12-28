using System.Runtime.InteropServices;

namespace Context;

/// <summary>
/// Can the updater replace this macOS app in place? Only when the running executable is in
/// <c>&lt;x&gt;.app/Contents/MacOS</c>, macOS does not run it from a translocated (read-only, random) path, and this
/// user may write both the bundle and the folder it is in. Otherwise the updater would ask for an administrator
/// password, so such a copy never updates (job 1066). The check asks the system and writes nothing.
/// </summary>
internal static class MacAppBundle
{
    // The folder macOS starts a quarantined app from when it was not moved after the download.
    private const string TranslocationFolder = "AppTranslocation";

    // access(2): may the calling user write there?
    private const int WriteAccess = 2;

    /// <summary>Can the running copy be replaced in place? Always true on an OS other than macOS.</summary>
    public static bool CanReplaceRunning()
    {
        return !OperatingSystem.IsMacOS() || CanReplace(Environment.ProcessPath);
    }

    /// <summary>Can the bundle around <paramref name="executable"/> be replaced in place? False on any error.</summary>
    public static bool CanReplace(string? executable)
    {
        try
        {
            string? bundle = BundleOf(executable);
            string? parent = Path.GetDirectoryName(bundle);
            return bundle is not null && !string.IsNullOrEmpty(parent) && IsWritable(bundle) && IsWritable(parent);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// The <c>&lt;x&gt;.app</c> folder whose <c>Contents/MacOS</c> holds <paramref name="executable"/>; <c>null</c>
    /// when there is none, or when the path is a translocated one.
    /// </summary>
    internal static string? BundleOf(string? executable)
    {
        if (string.IsNullOrEmpty(executable) || !Path.IsPathFullyQualified(executable))
        {
            return null;
        }

        string? programs = Path.GetDirectoryName(executable);
        string? contents = Path.GetDirectoryName(programs);
        string? bundle = Path.GetDirectoryName(contents);
        if (Path.GetFileName(programs) != "MacOS" || Path.GetFileName(contents) != "Contents" || bundle is null)
        {
            return null;
        }

        string name = Path.GetFileName(bundle);
        bool isApp = name.Length > ".app".Length && name.EndsWith(".app", StringComparison.OrdinalIgnoreCase);
        bool translocated = bundle.Split(Path.DirectorySeparatorChar).Contains(TranslocationFolder, StringComparer.Ordinal);
        return isApp && !translocated ? bundle : null;
    }

    private static bool IsWritable(string folder)
    {
        return Access(folder, WriteAccess) == 0;
    }

    [DllImport("libc", EntryPoint = "access", SetLastError = true)]
    private static extern int Access([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int mode);
}
