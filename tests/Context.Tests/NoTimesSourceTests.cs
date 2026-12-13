using System.Text.RegularExpressions;

namespace Context.Tests;

// 632 AC-1, AC-13: Context no longer reads, books or names the time tracking app. No source file under src/ (the
// bundled editor and diagram libraries excluded) matches the source pattern, and no doc matches the doc patterns;
// ordinary lowercase prose such as "retries 3 times" is allowed in the docs.
public sealed class NoTimesSourceTests
{
    // The app's name, its type prefixes, its variables, its command and its bookings, case-sensitive.
    private static readonly Regex SourcePattern = new(
        @"\bTimes\b|Times[A-Z_']|TIMES_|\btm\b|\bcheckpoint\b", RegexOptions.CultureInvariant);

    // In the docs the case-sensitive names, plus checkpoints, bookings and the folder variable in any case.
    private static readonly Regex DocNamePattern = new(
        @"\bTimes\b|Times[A-Z_']|TIMES_|\btm\b", RegexOptions.CultureInvariant);

    private static readonly Regex DocWordPattern = new(
        "checkpoint|booking|TIMES_DATA_DIR", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    // Files that hold no text.
    private static readonly string[] BinaryExtensions = [".icns", ".ico", ".png"];

    // Folders that are built output or bundled third-party code, not Context's own source.
    private static readonly string[] SkippedFolders = ["bin", "obj", "node_modules"];

    private static readonly string[] SkippedPrefixes =
        ["Context.Desktop/wwwroot/editor/", "Context.Desktop/wwwroot/mermaid/"];

    private static string RepoRoot()
    {
        DirectoryInfo? dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Context.slnx")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        return dir.FullName;
    }

    // Every text file under src/, as a path relative to src/ with forward slashes, in ordinal order.
    private static List<string> SourceFiles(string src) =>
        Directory.GetFiles(src, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(src, f).Replace('\\', '/'))
            .Where(f => !f.Split('/').Any(part => SkippedFolders.Contains(part, StringComparer.Ordinal)))
            .Where(f => !SkippedPrefixes.Any(p => f.StartsWith(p, StringComparison.Ordinal)))
            .Where(f => !BinaryExtensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
            .Order(StringComparer.Ordinal)
            .ToList();

    // The lines of `text` that `matches` finds, as "<name>:<line number>: <line>".
    private static List<string> Hits(string name, string text, Func<string, bool> matches) =>
        text.ReplaceLineEndings("\n")
            .Split('\n')
            .Select((line, i) => (line, number: i + 1))
            .Where(l => matches(l.line))
            .Select(l => $"{name}:{l.number}: {l.line.Trim()}")
            .ToList();

    private static bool SourceMatches(string line) => SourcePattern.IsMatch(line);

    private static bool DocMatches(string line) => DocNamePattern.IsMatch(line) || DocWordPattern.IsMatch(line);

    // AC-1: no file under src/ names the app, its types, its variables, its command or a checkpoint.
    [Fact]
    public void Sources_NameNoTimeTrackingApp()
    {
        string src = Path.Combine(RepoRoot(), "src");
        List<string> files = SourceFiles(src);
        List<string> hits = files
            .SelectMany(f => Hits(f, File.ReadAllText(Path.Combine(src, f)), SourceMatches))
            .ToList();

        Assert.Contains("Context.Core/DayEnd.cs", files);
        Assert.Contains("Context.Desktop/wwwroot/index.html", files);
        Assert.DoesNotContain(files, f => f.StartsWith("Context.Desktop/wwwroot/editor/", StringComparison.Ordinal));
        Assert.True(hits.Count == 0, "Sources still name it:\n" + string.Join("\n", hits));
    }

    // AC-13: no doc, README.md or CLAUDE.md names the app, a checkpoint, a booking or the folder variable.
    [Fact]
    public void Docs_NameNoTimeTrackingApp()
    {
        string root = RepoRoot();
        List<string> files = Directory.GetFiles(Path.Combine(root, "docs"), "*.md")
            .Select(f => "docs/" + Path.GetFileName(f))
            .Append("README.md")
            .Append("CLAUDE.md")
            .Order(StringComparer.Ordinal)
            .ToList();
        List<string> hits = files
            .SelectMany(f => Hits(f, File.ReadAllText(Path.Combine(root, f)), DocMatches))
            .ToList();

        Assert.Contains("docs/cli.md", files);
        Assert.True(hits.Count == 0, "Docs still name it:\n" + string.Join("\n", hits));
    }

    // AC-1: a planted match in a source line is found, so the scan can fail.
    [Theory]
    [InlineData("string folder = Times;", true)]
    [InlineData("new TimesDay(folder)", true)]
    [InlineData("Environment.GetEnvironmentVariable(\"TIMES_DATA_DIR\")", true)]
    [InlineData("Run(\"tm\", args)", true)]
    [InlineData("// the open checkpoint", true)]
    [InlineData("Times' folder", true)]
    [InlineData("int times = 3;", false)]
    [InlineData("TimeSpan.FromSeconds(1)", false)]
    [InlineData("DateTime.Now", false)]
    public void SourcePattern_FindsPlantedLines(string line, bool found)
    {
        Assert.Equal(found, Hits("planted.cs", line, SourceMatches).Count == 1);
    }

    // AC-13: the self-test on planted doc lines: the name and a booking fail, ordinary lowercase prose passes.
    [Theory]
    [InlineData("Context reads Times' day files.", true)]
    [InlineData("Times", true)]
    [InlineData("A booking in the morning.", true)]
    [InlineData("Booking", true)]
    [InlineData("The open Checkpoint.", true)]
    [InlineData("Set times_data_dir first.", true)]
    [InlineData("Run tm a to arrive.", true)]
    [InlineData("The updater retries 3 times.", false)]
    [InlineData("Several times a day.", false)]
    public void DocPatterns_FindPlantedLines(string line, bool found)
    {
        Assert.Equal(found, Hits("planted.md", line, DocMatches).Count == 1);
    }
}
