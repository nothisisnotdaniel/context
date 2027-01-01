namespace Context;

/// <summary>
/// The folder the desktop app starts on (job 1173). Without <see cref="VariableName"/> it is the normal app folder, as
/// always. With it, the start is a test start on the folder the variable names, for looking at the real app with made-up
/// notes; <see cref="OutsideParts"/> then turns off what lies outside that folder. A value that can't be used is refused
/// and never falls back to the normal folder, which a test start must not touch.
/// </summary>
internal sealed class DesktopHome
{
    /// <summary>The environment variable that names a test start's folder.</summary>
    public const string VariableName = "CONTEXT_DESKTOP_HOME";

    public const string EmptyText =
        VariableName + " is set but empty. Give it the full path of a new folder, or unset it to start Context as usual.";

    public const string RelativeText = VariableName + " needs the full path of a folder.";
    public const string UnresolvableText = VariableName + " names a path Context can't use. Use a new, empty folder.";
    public const string OwnFolderText =
        VariableName + " names your own Context folder, or a folder inside or around it. Use a new, empty folder.";

    public const string NotFolderText = VariableName + " names a file, not a folder.";
    public const string NotWritableText = VariableName + " names a folder Context can't create or write in.";

    private DesktopHome(string folder, bool isTest, string? refusal)
    {
        Folder = folder;
        IsTest = isTest;
        Refusal = refusal;
    }

    /// <summary>The app folder; in a test start its real path, with every link resolved. Empty when refused.</summary>
    public string Folder { get; }

    /// <summary>True for a start on the folder of <see cref="VariableName"/>.</summary>
    public bool IsTest { get; }

    /// <summary>Why the app must not start: one fixed line that doesn't repeat the path. Null when it may.</summary>
    public string? Refusal { get; }

    /// <summary>
    /// Decides the start from the variable's <paramref name="value"/> (null when it isn't set) and the
    /// <paramref name="normalFolder"/>. Links are resolved first, and the normal folder, one inside it and one above it
    /// are refused before anything is created. Then a missing folder is created (0700 off Windows) and writing in it is
    /// tried with a file of its own. Never throws, and never changes anything in the normal folder.
    /// </summary>
    public static DesktopHome Resolve(string? value, string normalFolder)
    {
        if (value is null)
        {
            return new DesktopHome(normalFolder, isTest: false, refusal: null);
        }

        if (string.IsNullOrWhiteSpace(value))
        {
            return Refused(EmptyText);
        }

        string real;
        try
        {
            if (!Path.IsPathFullyQualified(value))
            {
                return Refused(RelativeText);
            }

            real = GraphRegistry.RealPath(value);
            if (HasSecondName(real))
            {
                return Refused(UnresolvableText);
            }

            // macOS finds a folder by either Unicode form of its name, so both paths are compared in one form.
            string normal = GraphRegistry.RealPath(normalFolder);
            if (new GraphRegistry(normal).Overlap(real.Normalize(), normal.Normalize()))
            {
                return Refused(OwnFolderText);
            }
        }
        catch (Exception e) when (IsPathError(e))
        {
            return Refused(UnresolvableText);
        }

        if (File.Exists(real))
        {
            return Refused(NotFolderText);
        }

        try
        {
            PrivateFile.CreateFolder(real);

            // Only a link that appeared since the check can have moved it.
            if (!string.Equals(GraphRegistry.RealPath(real), real, StringComparison.Ordinal))
            {
                return Refused(UnresolvableText);
            }

            string probe = Path.Combine(real, ".probe-" + Guid.NewGuid().ToString("N"));
            PrivateFile.OpenNew(probe).Dispose();
            File.Delete(probe);
        }
        catch (Exception e) when (IsPathError(e))
        {
            return Refused(NotWritableText);
        }

        return new DesktopHome(real, isTest: true, refusal: null);
    }

    // Paths that can name the user's own folder a second time without a link, so comparing paths would miss it: the
    // macOS data volume and file number paths, and on Windows network shares, device paths (\\ and the NT form \??\) and
    // drive letters mapped to a share. A drive letter made with subst isn't recognised, as that needs a native call, so
    // docs/testing.md says not to use one.
    private static bool HasSecondName(string real)
    {
        if (OperatingSystem.IsWindows())
        {
            return real.StartsWith(@"\\", StringComparison.Ordinal)
                || real.StartsWith(@"\?", StringComparison.Ordinal)
                || new DriveInfo(Path.GetPathRoot(real)!).DriveType == DriveType.Network;
        }

        string inside = real + "/";
        return OperatingSystem.IsMacOS()
            && (inside.StartsWith("/System/Volumes/", StringComparison.OrdinalIgnoreCase)
                || inside.StartsWith("/.vol/", StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsPathError(Exception e) => e is IOException or UnauthorizedAccessException or ArgumentException
        or NotSupportedException or System.Security.SecurityException;

    private static DesktopHome Refused(string reason) => new(string.Empty, isTest: false, reason);
}
