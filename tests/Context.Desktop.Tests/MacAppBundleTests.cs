using System.Runtime.Versioning;

namespace Context.Tests;

/// <summary>
/// 1066 AC-9: which app bundles can be replaced in place, on temp folders with real Unix modes. The mode cases return
/// early on Windows and for root, who may write everywhere.
/// </summary>
public sealed class MacAppBundleTests : IDisposable
{
    private const UnixFileMode ReadOnly = UnixFileMode.UserRead | UnixFileMode.UserExecute;
    private const UnixFileMode Writable = ReadOnly | UnixFileMode.UserWrite;

    private readonly string root = Path.Combine(Path.GetTempPath(), "context-bundle-" + Guid.NewGuid().ToString("N"));

    public MacAppBundleTests()
    {
        Directory.CreateDirectory(root);
    }

    public void Dispose()
    {
        if (!OperatingSystem.IsWindows())
        {
            foreach (string folder in Directory.EnumerateDirectories(root))
            {
                File.SetUnixFileMode(folder, Writable);
            }

            foreach (string folder in Directory.EnumerateDirectories(root, "*.app", SearchOption.AllDirectories))
            {
                File.SetUnixFileMode(folder, Writable);
            }
        }

        Directory.Delete(root, recursive: true);
    }

    [Fact]
    public void WritableBundleInWritableFolder_CanBeReplaced_AndNothingIsWritten()
    {
        if (!UsesModes())
        {
            return;
        }

        string executable = Bundle("Applications", "Context.app");
        SortedDictionary<string, string> before = FileSnapshot.Take(root);

        Assert.True(MacAppBundle.CanReplace(executable));

        Assert.Equal(before, FileSnapshot.Take(root));
    }

    [Fact]
    public void ReadOnlyFolder_CannotBeReplaced()
    {
        if (!UsesModes())
        {
            return;
        }

        string executable = Bundle("Applications", "Context.app");
        File.SetUnixFileMode(Path.Combine(root, "Applications"), ReadOnly);

        Assert.False(MacAppBundle.CanReplace(executable));
    }

    [Fact]
    public void ReadOnlyBundle_CannotBeReplaced()
    {
        if (!UsesModes())
        {
            return;
        }

        string executable = Bundle("Applications", "Context.app");
        File.SetUnixFileMode(Path.Combine(root, "Applications", "Context.app"), ReadOnly);

        Assert.False(MacAppBundle.CanReplace(executable));
    }

    [Fact]
    public void TranslocatedBundle_CannotBeReplaced()
    {
        string executable = Bundle(Path.Combine("AppTranslocation", "0A1B", "d"), "Context.app");

        Assert.Null(MacAppBundle.BundleOf(executable));
        Assert.False(MacAppBundle.CanReplace(executable));
    }

    // dotnet run, tests and anything else that is not <x>.app/Contents/MacOS/<program>.
    [Theory]
    [InlineData("bin/Context.Desktop")]
    [InlineData("Context/Contents/MacOS/Context.Desktop")]
    [InlineData(".app/Contents/MacOS/Context.Desktop")]
    [InlineData("Context.app/Contents/Resources/Context.Desktop")]
    [InlineData("Context.app/Other/MacOS/Context.Desktop")]
    [InlineData("Context.app/Contents/MacOS/sub/Context.Desktop")]
    [InlineData("Context.app/Context.Desktop")]
    public void NoBundle_CannotBeReplaced(string file)
    {
        string executable = Path.Combine([root, .. file.Split('/')]);
        Directory.CreateDirectory(Path.GetDirectoryName(executable)!);
        File.WriteAllText(executable, string.Empty);

        Assert.Null(MacAppBundle.BundleOf(executable));
        Assert.False(MacAppBundle.CanReplace(executable));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Context.app/Contents/MacOS/Context.Desktop")]
    [InlineData("/no-such-folder-1066/Context.app/Contents/MacOS/Context.Desktop")]
    [InlineData("/a\0b/Context.app/Contents/MacOS/Context.Desktop")]
    public void UnknownOrMissingPath_CannotBeReplaced(string? executable)
    {
        Assert.False(MacAppBundle.CanReplace(executable));
    }

    // The test host is no app bundle: false on macOS; every other OS leaves the decision to the installer's check.
    [Fact]
    public void RunningCopy_IsAlwaysReplaceableOffMacOs()
    {
        Assert.Equal(!OperatingSystem.IsMacOS(), MacAppBundle.CanReplaceRunning());
    }

    [UnsupportedOSPlatformGuard("windows")]
    private static bool UsesModes()
    {
        return !OperatingSystem.IsWindows() && Environment.UserName != "root";
    }

    private string Bundle(string folder, string app)
    {
        string programs = Path.Combine(root, folder, app, "Contents", "MacOS");
        Directory.CreateDirectory(programs);
        string executable = Path.Combine(programs, "Context.Desktop");
        File.WriteAllText(executable, "program");
        return executable;
    }
}
