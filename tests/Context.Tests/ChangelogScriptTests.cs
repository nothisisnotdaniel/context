using System.Diagnostics;
using System.Text;

namespace Context.Tests;

/// <summary>
/// Checks <c>.github/scripts/changelog.py</c> (job 1060): runs it with <c>python3</c> in the test's own temp folder
/// (deleted in <see cref="Dispose"/>), with <c>PR_TITLE</c> always set or removed on the process, never inherited. No
/// clock, random value or network; the tests wait on process exit only. Like <see cref="CiChangesScriptTests"/>, the
/// tests that run the script return early on Windows.
/// </summary>
public sealed class ChangelogScriptTests : IDisposable
{
    private const string Command = "python3 .github/scripts/changelog.py collect ";

    private static readonly string RepoRoot = FindRepoRoot();

    private static readonly string Script = Path.Combine(RepoRoot, ".github", "scripts", "changelog.py");

    private readonly string folder;

    public ChangelogScriptTests()
    {
        folder = Path.Combine(Path.GetTempPath(), "context-changelog-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
    }

    public void Dispose()
    {
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // AC-1: every entry goes under the version in job number order, one line each, and the files are gone.
    [Fact]
    public async Task Collect_MovesAllEntries_InJobNumberOrder()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        Write("changelog/1000-later.md", "The later one.\n");
        Write("changelog/99-first.md", "The first one,\nover two lines.\n");
        Write("changelog/200-middle.md", "Ein Satz mit Ümlaut.");
        Write("changelog/.gitkeep", "");

        Result result = await Collect("1.2.3");

        AssertDone(result);
        Assert.Equal(
            "# Changelog\n\n## 1.2.3\n\n- The first one, over two lines.\n- Ein Satz mit Ümlaut.\n- The later one.\n",
            Read("CHANGELOG.md"));
        Assert.Equal(["CHANGELOG.md", "changelog/.gitkeep"], Snapshot().Keys);
    }

    // AC-1, AC-5: sections are ordered by number, whatever order they are collected in.
    [Fact]
    public async Task Collect_OrdersSectionsByNumber_NewestOnTop()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        foreach (string version in (string[])["0.9.0", "0.10.0", "0.2.0", "0.9.1"])
        {
            Write("changelog/1-a.md", "Text of " + version + ".\n");
            AssertDone(await Collect(version));
        }

        Assert.Equal(
            "# Changelog\n\n## 0.10.0\n\n- Text of 0.10.0.\n\n## 0.9.1\n\n- Text of 0.9.1.\n\n## 0.9.0\n\n- Text of 0.9.0.\n"
            + "\n## 0.2.0\n\n- Text of 0.2.0.\n",
            Read("CHANGELOG.md"));
    }

    // AC-2, AC-7: a second run with nothing waiting changes nothing and exits 0.
    [Fact]
    public async Task Collect_SecondRun_ChangesNothing()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        Write("changelog/1-a.md", "One.\n");
        AssertDone(await Collect("1.0.0"));
        SortedDictionary<string, string> before = Snapshot();

        Result result = await Collect("1.0.0");

        AssertDone(result);
        Assert.Contains("Nothing is waiting", result.Out, StringComparison.Ordinal);
        Assert.Equal(before, Snapshot());
    }

    // AC-5: new entries go to the end of an existing section; all other text, hand-written lines too, stays.
    [Fact]
    public async Task Collect_ExistingSection_AppendsAtItsEnd_AndKeepsOtherText()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        Write("CHANGELOG.md", "# Changelog\nIntro.  \n\n\n## 2.0.0\n- Old.\n\nBy hand.\n\n\n## 1.0.0\n- First.\n\n## Notes\nEnd.");
        Write("changelog/7-new.md", "New.\n");

        AssertDone(await Collect("2.0.0"));

        Assert.Equal(
            "# Changelog\nIntro.  \n\n\n## 2.0.0\n- Old.\n\nBy hand.\n- New.\n\n\n## 1.0.0\n- First.\n\n## Notes\nEnd.",
            Read("CHANGELOG.md").TrimEnd('\n'));
    }

    // AC-5: a run that stopped before it removed the files can be repeated, and equal entries appear once.
    [Fact]
    public async Task Collect_DoesNotAddALineTwice()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string text = "# Changelog\n\n## 1.0.0\n\n- One.\n";
        Write("CHANGELOG.md", text);
        Write("changelog/1-a.md", "One.\n");
        AssertDone(await Collect("1.0.0"));
        Assert.Equal(text, Read("CHANGELOG.md"));
        Assert.Equal(["CHANGELOG.md"], Snapshot().Keys);

        Write("changelog/2-b.md", "Two.\n");
        Write("changelog/3-c.md", "Two.\n");
        AssertDone(await Collect("1.0.0"));
        Assert.Equal(text + "- Two.\n", Read("CHANGELOG.md"));
    }

    // AC-6: a version that is not plain X.Y.Z is refused.
    [Theory]
    [InlineData("1.2")]
    [InlineData("v1.2.3")]
    [InlineData("1.2.3-beta")]
    [InlineData("01.2.3")]
    [InlineData("1.2.3\n")]
    [InlineData("1.2.٣")]
    [InlineData("")]
    public async Task Collect_BadVersion_IsRefused(string version)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        Write("changelog/1-a.md", "One.\n");

        await AssertRefused(() => Collect(version), "plain X.Y.Z");
    }

    // AC-6: a wrong file name is refused and named, and the good entry beside it stays.
    [Theory]
    [InlineData("notes.md")]
    [InlineData("12-Upper.md")]
    [InlineData("12-a.txt")]
    [InlineData("12.md")]
    [InlineData("12-a b.md")]
    public async Task Collect_BadFileName_IsRefused(string name)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        Write("changelog/1-a.md", "One.\n");
        Write("changelog/" + name, "SECRET text.\n");

        await AssertRefused(() => Collect("1.0.0"), "changelog/" + name);
    }

    // AC-6: an entry with the wrong content is refused and named, without its text.
    [Theory]
    [InlineData("")]
    [InlineData(" \n\n")]
    [InlineData("# SECRET\n")]
    [InlineData("SECRET\n- bullet\n")]
    [InlineData("  * SECRET\n")]
    [InlineData("SECRET\ttab\n")]
    [InlineData("SECRET\u001b[31m\n")]
    [InlineData("SECRET\rmore\n")]
    [InlineData("SECRET\u0085more\n")]
    [InlineData("SECRET\u202emore\n")]
    public async Task Collect_BadEntry_IsRefused(string text)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        Write("CHANGELOG.md", "# Changelog\n");
        Write("changelog/1-a.md", "One.\n");
        Write("changelog/2-bad.md", text);

        await AssertRefused(() => Collect("1.0.0"), "changelog/2-bad.md");
    }

    // AC-6: 300 characters are fine, 301 are not.
    [Fact]
    public async Task Collect_LengthLimit_Is300Characters()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        Write("changelog/1-a.md", new string('ü', 301) + "\n");
        await AssertRefused(() => Collect("1.0.0"), "changelog/1-a.md");

        Write("changelog/1-a.md", new string('ü', 300) + "\n");
        AssertDone(await Collect("1.0.0"));
    }

    // AC-6: a file over the byte limit is refused, even when nearly all of it is blank lines.
    [Theory]
    [InlineData("changelog/2-big.md", 4 * 1024)]
    [InlineData("CHANGELOG.md", 1024 * 1024)]
    public async Task Collect_HugeFile_IsRefused(string path, int limit)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        Write("changelog/1-a.md", "One.\n");
        Write(path, "SECRET" + new string('\n', limit));

        await AssertRefused(() => Collect("1.0.0"), path + ": the file is over");
    }

    // A byte order mark, as some Windows editors write it, does not reach CHANGELOG.md.
    [Fact]
    public async Task Collect_ByteOrderMark_IsIgnored()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        Write("changelog/1-a.md", "\uFEFFOne.\n");

        AssertDone(await Collect("1.0.0"));

        Assert.Equal("# Changelog\n\n## 1.0.0\n\n- One.\n", Read("CHANGELOG.md"));
    }

    // AC-6: a changelog/ that is a file or a symlink, and a CHANGELOG.md that is a symlink, are refused.
    [Theory]
    [InlineData("changelog", true, "changelog is not a folder")]
    [InlineData("changelog", false, "changelog is not a folder")]
    [InlineData("CHANGELOG.md", true, "CHANGELOG.md is not a regular file")]
    public async Task Collect_WrongKindOfPath_IsRefused(string path, bool symlink, string message)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        if (!symlink)
        {
            Write(path, "SECRET\n");
        }
        else if (path == "changelog")
        {
            Write("real/1-a.md", "One.\n");
            Directory.CreateSymbolicLink(Path.Combine(folder, path), Path.Combine(folder, "real"));
        }
        else
        {
            Write("changelog/1-a.md", "One.\n");
            Write("real.md", "# Changelog\n");
            File.CreateSymbolicLink(Path.Combine(folder, path), Path.Combine(folder, "real.md"));
        }

        await AssertRefused(() => Collect("1.0.0"), message);
    }

    // A file the system does not let the script read is named.
    [Fact]
    public async Task Collect_UnreadableEntry_NamesTheFile()
    {
        if (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess)
        {
            return;
        }

        Write("changelog/1-a.md", "One.\n");
        string path = Path.Combine(folder, "changelog", "1-a.md");
        File.SetUnixFileMode(path, UnixFileMode.None);

        Result result = await Collect("1.0.0");

        Assert.Equal(1, result.Code);
        Assert.Contains("cannot read or write changelog/1-a.md:", result.Err, StringComparison.Ordinal);
    }

    // AC-6: an entry or a CHANGELOG.md that is not UTF-8 is refused.
    [Theory]
    [InlineData("changelog/2-bad.md")]
    [InlineData("CHANGELOG.md")]
    public async Task Collect_NotUtf8_IsRefused(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        Write("changelog/1-a.md", "One.\n");
        File.WriteAllBytes(Path.Combine(folder, path), [0x53, 0xFF, 0x0A]);

        await AssertRefused(() => Collect("1.0.0"), path);
    }

    // AC-6: a subfolder and a symlink are refused, even with a good name.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Collect_SubfolderOrSymlink_IsRefused(bool symlink)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        Write("changelog/1-a.md", "One.\n");
        Write("outside.txt", "SECRET\n");
        string path = Path.Combine(folder, "changelog", "2-bad.md");
        if (symlink)
        {
            File.CreateSymbolicLink(path, Path.Combine(folder, "outside.txt"));
        }
        else
        {
            Directory.CreateDirectory(path);
        }

        await AssertRefused(() => Collect("1.0.0"), "changelog/2-bad.md");
        Assert.True(Path.Exists(path));
    }

    // AC-7: nothing waiting and no section for the version: refused, with the hint about a changed version.
    [Theory]
    [InlineData(null)]
    [InlineData("# Changelog\n\n## 1.0.0\n\n- One.\n")]
    public async Task Collect_NothingWaitingAndNoSection_SaysToRenameTheHeading(string? changelog)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        if (changelog is not null)
        {
            Write("CHANGELOG.md", changelog);
        }

        await AssertRefused(() => Collect("1.1.0"), "rename the heading of the unreleased version by hand");
    }

    // AC-3, AC-8: without a section with an entry the check fails and names the command; after that command it passes.
    [Theory]
    [InlineData(null)]
    [InlineData("# Changelog\n\n## 1.0.0\n\n- One.\n")]
    [InlineData("# Changelog\n\n## 1.1.0\n\n## 1.0.0\n\n- One.\n")]
    public async Task Check_WithoutEntriesForTheVersion_NamesTheCommandThatFixesIt(string? changelog)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        if (changelog is not null)
        {
            Write("CHANGELOG.md", changelog);
        }

        Write("changelog/5-new.md", "New.\n");
        Result failed = await AssertRefused(() => Check("release v1.1.0"), Command + "1.1.0");
        Assert.StartsWith("::error::changelog: ", failed.Err, StringComparison.Ordinal);
        Assert.Contains("rename the unreleased version's heading by hand", failed.Err, StringComparison.Ordinal);

        AssertDone(await Collect("1.1.0"));

        Result result = await Check("release v1.1.0");
        AssertDone(result);
        Assert.DoesNotContain("::warning::", result.Out, StringComparison.Ordinal);
    }

    // AC-8: any other title fails and is never echoed.
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("SECRET")]
    [InlineData("release 1.0.0")]
    [InlineData("Release v1.0.0")]
    [InlineData("release v1.0.0 SECRET")]
    [InlineData("release v1.0.0-beta")]
    [InlineData("release v1.0.0\n")]
    [InlineData("release v1.0.0\n::warning::SECRET")]
    public async Task Check_OtherTitle_FailsWithoutEchoingIt(string? title)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        Write("CHANGELOG.md", "# Changelog\n\n## 1.0.0\n\n- One.\n");

        Result result = await AssertRefused(() => Check(title), "exactly 'release vX.Y.Z'");

        Assert.DoesNotContain("1.0.0", result.Err, StringComparison.Ordinal);
    }

    // AC-8: entries still waiting give a warning with their count, not a failure.
    [Fact]
    public async Task Check_EntriesStillWaiting_OnlyWarns()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        Write("CHANGELOG.md", "# Changelog\n\n## 1.0.0\n\n- One.\n");
        Write("changelog/2-b.md", "Two.\n");
        Write("changelog/3-c.md", "Three.\n");
        Write("changelog/.gitkeep", "");
        SortedDictionary<string, string> before = Snapshot();

        Result result = await Check("release v1.0.0");

        AssertDone(result);
        Assert.StartsWith("::warning::", result.Out, StringComparison.Ordinal);
        Assert.Contains("waiting in changelog/: 2.", result.Out, StringComparison.Ordinal);
        Assert.Equal(before, Snapshot());
    }

    // AC-10: collect accepts every entry waiting in the repo.
    [Fact]
    public async Task RepoEntries_AreAccepted()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string source = Path.Combine(RepoRoot, "changelog");
        string[] entries = Directory.Exists(source)
            ? [.. Directory.GetFileSystemEntries(source).Where(path => !Path.GetFileName(path).StartsWith('.'))]
            : [];
        if (entries.Length == 0)
        {
            return;
        }

        Directory.CreateDirectory(Path.Combine(folder, "changelog"));
        foreach (string entry in entries)
        {
            // collect refuses a symlink, which File.Exists and File.Copy would follow.
            Assert.True(
                File.Exists(entry) && new FileInfo(entry).LinkTarget is null,
                Path.GetFileName(entry) + " in changelog/ is not a regular file");
            File.Copy(entry, Path.Combine(folder, "changelog", Path.GetFileName(entry)));
        }

        AssertDone(await Collect("999.0.0"));
    }

    // AC-4: the conventions tell builders to add an entry and reviewers to check it.
    [Fact]
    public void ClaudeMd_HasTheChangelogRule()
    {
        string text = File.ReadAllText(Path.Combine(RepoRoot, "CLAUDE.md")).ReplaceLineEndings("\n");
        int start = text.IndexOf("\n- **Changelog:**", StringComparison.Ordinal);
        Assert.True(start >= 0, "CLAUDE.md has no Changelog rule");
        string rule = text[start..text.IndexOf("\n- ", start + 1, StringComparison.Ordinal)];

        Assert.Contains("builders add one entry file per job, `changelog/", rule, StringComparison.Ordinal);
        Assert.Contains("Reviewers check", rule, StringComparison.Ordinal);
    }

    private sealed record Result
    {
        public Result(int code, string stdout, string stderr)
        {
            Code = code;
            Out = stdout;
            Err = stderr;
        }

        public int Code { get; }

        public string Out { get; }

        public string Err { get; }
    }

    private static void AssertDone(Result result)
    {
        Assert.True(result.Code == 0, "exit " + result.Code + ": " + result.Err);
        Assert.Equal("", result.Err);
    }

    /// <summary>Runs the script and checks: exit 1, the message, no entry or title text shown, no file changed.</summary>
    private async Task<Result> AssertRefused(Func<Task<Result>> run, string message)
    {
        SortedDictionary<string, string> before = Snapshot();

        Result result = await run();

        Assert.Equal(1, result.Code);
        Assert.Equal("", result.Out);
        Assert.Contains(message, result.Err, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET", result.Err, StringComparison.Ordinal);
        Assert.Single(result.Err.Split('\n', StringSplitOptions.RemoveEmptyEntries));
        Assert.Equal(before, Snapshot());
        return result;
    }

    private void Write(string relative, string text)
    {
        string path = Path.Combine(folder, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private string Read(string relative) =>
        Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(folder, relative)));

    /// <summary>Every file below the temp folder with its bytes as hex, by its relative path in ordinal order.</summary>
    private SortedDictionary<string, string> Snapshot()
    {
        SortedDictionary<string, string> files = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (string path in Directory.GetFiles(folder, "*", SearchOption.AllDirectories))
        {
            files[Path.GetRelativePath(folder, path).Replace('\\', '/')] = Convert.ToHexString(File.ReadAllBytes(path));
        }

        return files;
    }

    private Task<Result> Collect(string version) => Run(null, "collect", version);

    private Task<Result> Check(string? title) => Run(title, "check");

    /// <summary>Runs the script in the temp folder; <c>PR_TITLE</c> is unset when <paramref name="title"/> is null.</summary>
    private async Task<Result> Run(string? title, params string[] arguments)
    {
        ProcessStartInfo startInfo = new ProcessStartInfo("python3")
        {
            WorkingDirectory = folder,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        startInfo.ArgumentList.Add(Script);
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        startInfo.Environment.Remove("PR_TITLE");
        if (title is not null)
        {
            startInfo.Environment["PR_TITLE"] = title;
        }

        using Process process = Process.Start(startInfo)!;
        process.StandardInput.Close();
        Task<string> error = process.StandardError.ReadToEndAsync();
        string stdout = await process.StandardOutput.ReadToEndAsync();
        string stderr = await error;
        await process.WaitForExitAsync();
        return new Result(process.ExitCode, stdout, stderr);
    }

    private static string FindRepoRoot()
    {
        DirectoryInfo? dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Context.slnx")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("No Context.slnx found above " + AppContext.BaseDirectory);
    }
}
