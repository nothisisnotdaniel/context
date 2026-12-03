using System.Diagnostics;
using System.Text.Json;

namespace Context.Tests;

/// <summary>
/// Checks <c>.github/scripts/ci_changes.py</c> (job 529): runs it with <c>python3</c> in a fresh git repo in the
/// test's own temp folder (deleted in <see cref="Dispose"/>), with its own event payload and output file. The four
/// <c>GITHUB_*</c> variables are always set on the process, never inherited; git reads no global or system config.
/// No clock, random value or network; the tests wait on process exit only. Like <see cref="GhRetryScriptTests"/>,
/// they return early on Windows.
/// </summary>
public sealed class CiChangesScriptTests : IDisposable
{
    private const string Skip = "only backlog or lessons changed";

    private const string ClaudeMd =
        "# Context — conventions\n\n- **Stack:** .NET 10.\n\n## Lessons\n- First lesson.\n- Second lesson.\n";

    private static readonly string Script = Path.Combine(FindRepoRoot(), ".github", "scripts", "ci_changes.py");

    private readonly string folder;
    private readonly string repo;
    private readonly string output;
    private readonly string eventPath;
    private string baseSha = "";

    public CiChangesScriptTests()
    {
        folder = Path.Combine(Path.GetTempPath(), "context-ci-changes-" + Guid.NewGuid().ToString("N"));
        repo = Path.Combine(folder, "repo");
        output = Path.Combine(folder, "github_output");
        eventPath = Path.Combine(folder, "event.json");
        Directory.CreateDirectory(repo);
    }

    public void Dispose()
    {
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // AC-1: an edited backlog.md and an added story skip the tests.
    [Fact]
    public async Task BacklogOnly_Skips()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        await Init();
        Write("backlog.md", "- [x] [#1 X](backlog/001-x.md)\n- [ ] [#2 Y](backlog/002-y.md)\n");
        Write("backlog/002-y.md", "# Y\n");
        string head = await Commit("backlog");

        Result result = await Push(baseSha, head);

        AssertSkipped(result);
    }

    // AC-1: a story renamed within backlog/ and a deleted story skip the tests.
    [Fact]
    public async Task BacklogRenameAndDelete_Skip()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        await Init();
        Write("backlog/002-y.md", "# Y\n");
        baseSha = await Commit("second story");
        await Git("mv", "backlog/001-x.md", "backlog/003-x.md");
        File.Delete(Path.Combine(repo, "backlog", "002-y.md"));
        string head = await Commit("rename");

        AssertSkipped(await Push(baseSha, head));
    }

    // AC-2: a new lesson line skips the tests.
    [Fact]
    public async Task LessonAdded_Skips()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        await Init();
        Replace("CLAUDE.md", "- Second lesson.\n", "- Second lesson.\n- Third lesson.\n");

        AssertSkipped(await Push(baseSha, await Commit("lesson")));
    }

    // AC-2: a replaced and a removed lesson skip the tests.
    [Fact]
    public async Task LessonReplacedAndRemoved_Skip()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        await Init();
        Replace("CLAUDE.md", "- First lesson.\n- Second lesson.\n", "- Better first lesson.\n");

        AssertSkipped(await Push(baseSha, await Commit("lesson")));
    }

    // AC-2: lessons and backlog changed together skip the tests.
    [Fact]
    public async Task LessonsAndBacklog_Skip()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        await Init();
        Write("backlog.md", "- [x] [#1 X](backlog/001-x.md)\n");
        Replace("CLAUDE.md", "- First lesson.\n", "- First lesson, reworded.\n");

        AssertSkipped(await Push(baseSha, await Commit("both")));
    }

    // AC-2, AC-3: the section ends at the next `## ` heading; a lesson before it skips, a line after it runs.
    [Fact]
    public async Task LessonsSectionInTheMiddle_EndsAtTheNextHeading()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        await Init();
        Write("CLAUDE.md", ClaudeMd + "\n## After\nText.\n");
        baseSha = await Commit("after section");
        Replace("CLAUDE.md", "- Second lesson.\n", "- Second lesson.\n- Third.\n");
        string lesson = await Commit("lesson");
        AssertSkipped(await Push(baseSha, lesson));

        Replace("CLAUDE.md", "Text.\n", "Other text.\n");
        string after = await Commit("after");
        File.WriteAllText(output, "");
        Result result = await Push(lesson, after);

        AssertRuns(result, "CLAUDE.md changed outside its Lessons section");
    }

    // AC-3: a code file runs the tests and is named in the reason.
    [Fact]
    public async Task CodeFile_Runs()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        await Init();
        Write("src/Context.Core/A.cs", "class A { int x; }\n");

        AssertRuns(await Push(baseSha, await Commit("code")), "src/Context.Core/A.cs changed");
    }

    // AC-3: a test file next to backlog and lessons changes still runs the tests.
    [Fact]
    public async Task TestFileWithBacklogAndLessons_Runs()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        await Init();
        Write("backlog.md", "- [x] [#1 X](backlog/001-x.md)\n");
        Replace("CLAUDE.md", "- First lesson.\n", "- New first.\n");
        Write("tests/Context.Tests/ATests.cs", "class ATests { }\n");

        AssertRuns(await Push(baseSha, await Commit("test")), "tests/Context.Tests/ATests.cs changed");
    }

    // AC-3: a CLAUDE.md line outside the Lessons section, alone or with a lesson, runs the tests.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ClaudeMdLineOutsideLessons_Runs(bool withLesson)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        await Init();
        if (withLesson)
        {
            Replace("CLAUDE.md", "- First lesson.\n", "- New first.\n");
        }

        Replace("CLAUDE.md", ".NET 10.", ".NET 11.");

        AssertRuns(await Push(baseSha, await Commit("mixed")), "CLAUDE.md changed outside its Lessons section");
    }

    // AC-3: renaming the `## Lessons` heading itself runs the tests.
    [Fact]
    public async Task LessonsHeadingChanged_Runs()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        await Init();
        Replace("CLAUDE.md", "## Lessons\n", "## Lessons learned\n");

        AssertRuns(await Push(baseSha, await Commit("heading")), "CLAUDE.md changed outside its Lessons section");
    }

    // AC-3: a deleted root CLAUDE.md runs the tests.
    [Fact]
    public async Task ClaudeMdDeleted_Runs()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        await Init();
        File.Delete(Path.Combine(repo, "CLAUDE.md"));

        AssertRuns(await Push(baseSha, await Commit("gone")), "CLAUDE.md was added, deleted or changed type");
    }

    // AC-3: an added root CLAUDE.md runs the tests, even with only a Lessons section.
    [Fact]
    public async Task ClaudeMdAdded_Runs()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        await Init();
        File.Delete(Path.Combine(repo, "CLAUDE.md"));
        baseSha = await Commit("gone");
        Write("CLAUDE.md", "## Lessons\n- A lesson.\n");

        AssertRuns(await Push(baseSha, await Commit("back")), "CLAUDE.md was added, deleted or changed type");
    }

    // AC-3: a CLAUDE.md in a subfolder is an ordinary file, added or changed only in its Lessons section.
    [Fact]
    public async Task ClaudeMdInASubfolder_Runs()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        await Init();
        Write("docs/CLAUDE.md", ClaudeMd);
        string added = await Commit("sub added");
        AssertRuns(await Push(baseSha, added), "docs/CLAUDE.md changed");

        Replace("docs/CLAUDE.md", "- Second lesson.\n", "- Second lesson.\n- Third.\n");
        string changed = await Commit("sub lesson");
        File.WriteAllText(output, "");

        AssertRuns(await Push(added, changed), "docs/CLAUDE.md changed");
    }

    // AC-3: a rename counts both paths, so moving a story out of backlog/ runs the tests.
    [Fact]
    public async Task RenameOutOfBacklog_Runs()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        await Init();
        await Git("mv", "backlog/001-x.md", "notes-x.md");

        AssertRuns(await Push(baseSha, await Commit("move out")), "notes-x.md changed");
    }

    // AC-3: the factory's own record and backlog paths, and a look-alike of backlog/, are ordinary files here.
    [Theory]
    [InlineData("factory/jobs/400-x/state.json")]
    [InlineData("factory/backlog.md")]
    [InlineData("factory/backlog/001-x.md")]
    [InlineData("backlogx/a.md")]
    [InlineData("src/backlog.md")]
    public async Task PathsOutsideThisBacklog_Run(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        await Init();
        Write(path, "x\n");

        AssertRuns(await Push(baseSha, await Commit("other")), path + " changed");
    }

    // AC-4: a push whose before is all zeros or missing runs the tests.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PushWithoutBefore_Runs(bool zeros)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        await Init();
        Write("backlog.md", "- [x] [#1 X](backlog/001-x.md)\n");
        string head = await Commit("backlog");
        Dictionary<string, string> payload = new Dictionary<string, string> { ["after"] = head };
        if (zeros)
        {
            payload["before"] = new string('0', 40);
        }

        Result result = await RunScript("push", JsonSerializer.Serialize(payload), head);

        AssertRuns(result, "no base to compare with");
    }

    // AC-4: a base commit that is not in the clone runs the tests.
    [Fact]
    public async Task BaseNotInTheClone_Runs()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        await Init();
        Write("backlog.md", "- [x] [#1 X](backlog/001-x.md)\n");

        AssertRuns(await Push(new string('1', 40), await Commit("backlog")), "base commit is not in the clone");
    }

    // AC-4: an event that is neither push nor pull_request runs the tests, even with a usable payload.
    [Theory]
    [InlineData("workflow_dispatch")]
    [InlineData("pull_request_target")]
    [InlineData("")]
    public async Task OtherEvent_Runs(string name)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        await Init();
        Write("backlog.md", "- [x] [#1 X](backlog/001-x.md)\n");
        string head = await Commit("backlog");
        string payload = JsonSerializer.Serialize(new Dictionary<string, string> { ["before"] = baseSha, ["after"] = head });

        AssertRuns(await RunScript(name, payload, head), "is neither push nor pull_request");
    }

    // AC-4: a payload that is not JSON, lacks its fields, has the wrong shape or is missing runs the tests.
    [Theory]
    [InlineData("pull_request", "not json")]
    [InlineData("pull_request", "{\"pull_request\": {}}")]
    [InlineData("pull_request", "[]")]
    [InlineData("push", "[]")]
    [InlineData("push", null)]
    public async Task UnreadablePayload_Runs(string name, string? payload)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        await Init();
        string head = await Commit("empty");

        AssertRuns(await RunScript(name, payload, head), "the event payload is unreadable");
    }

    // AC-4: a SHA that is not 40 lowercase hex digits never reaches git and runs the tests.
    [Theory]
    [InlineData("--output=x", "base")]
    [InlineData("HEAD", "base")]
    [InlineData("upper", "base")]
    [InlineData("short", "base")]
    [InlineData("--help", "head")]
    [InlineData("upper", "head")]
    public async Task BadSha_Runs(string bad, string which)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        await Init();
        Write("backlog.md", "- [x] [#1 X](backlog/001-x.md)\n");
        string head = await Commit("backlog");
        string value = bad switch
        {
            "upper" => (which == "base" ? baseSha : head).ToUpperInvariant(),
            "short" => baseSha[..7],
            _ => bad,
        };

        Result result = which == "base" ? await Push(value, head) : await Push(baseSha, value);

        AssertRuns(result, "no usable " + which + " SHA");
        Assert.False(File.Exists(Path.Combine(repo, "x")), "a SHA reached git as an option");
    }

    // AC-4: an empty change list runs the tests.
    [Fact]
    public async Task EmptyChangeList_Runs()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        await Init();

        AssertRuns(await Push(baseSha, await Commit("empty")), "the change list is empty");
    }

    // AC-4: a git failure (a head that is not in the clone) runs the tests.
    [Fact]
    public async Task GitError_Runs()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        await Init();

        AssertRuns(await Push(baseSha, new string('2', 40)), "git failed");
    }

    // AC-4: a GITHUB_OUTPUT it cannot write (a folder) exits 1 instead of skipping the tests silently.
    [Fact]
    public async Task UnwritableOutput_ExitsOne()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        await Init();
        Write("backlog.md", "- [x] [#1 X](backlog/001-x.md)\n");
        string head = await Commit("backlog");
        File.Delete(output);
        Directory.CreateDirectory(output);

        Result result = await Push(baseSha, head);

        Assert.Equal(1, result.Code);
        Assert.Contains("cannot write GITHUB_OUTPUT", result.Out, StringComparison.Ordinal);
    }

    // AC-1, AC-4: a push compares before..GITHUB_SHA, so a code change before `before` does not count.
    [Fact]
    public async Task Push_ComparesWithBefore()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        await Init();
        Write("src/Context.Core/A.cs", "class A { }\n");
        string middle = await Commit("code");
        Write("backlog.md", "- [x] [#1 X](backlog/001-x.md)\n");
        string head = await Commit("backlog");

        AssertSkipped(await Push(middle, head));
        File.WriteAllText(output, "");
        AssertRuns(await Push(baseSha, head), "src/Context.Core/A.cs changed");
    }

    // AC-5: a pull request compares from the merge base, so code on the base branch does not count.
    [Fact]
    public async Task PullRequest_UsesTheMergeBase()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        await Init();
        string fork = baseSha;
        Write("src/Context.Core/A.cs", "class A { }\n");
        string develop = await Commit("code on develop");
        await Git("checkout", "-q", "-b", "side", fork);
        Write("backlog.md", "- [x] [#1 X](backlog/001-x.md)\n");
        string side = await Commit("backlog on side");
        string payload =
            "{\"pull_request\": {\"base\": {\"sha\": \"" + develop + "\"}, \"head\": {\"sha\": \"" + side + "\"}}}";

        AssertSkipped(await RunScript("pull_request", payload, new string('3', 40)));

        Write("src/Context.Core/B.cs", "class B { }\n");
        string code = await Commit("code on side");
        payload = "{\"pull_request\": {\"base\": {\"sha\": \"" + develop + "\"}, \"head\": {\"sha\": \"" + code + "\"}}}";
        File.WriteAllText(output, "");

        AssertRuns(await RunScript("pull_request", payload, new string('3', 40)), "src/Context.Core/B.cs changed");
    }

    private sealed record Result(int Code, string[] Lines, string Out);

    private static void AssertSkipped(Result result)
    {
        Assert.True(result.Code == 0, "exit " + result.Code + ": " + result.Out);
        Assert.Equal(["tests=false"], result.Lines);
        Assert.Contains(Skip, result.Out, StringComparison.Ordinal);
        Assert.Single(result.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries));
    }

    private static void AssertRuns(Result result, string reason)
    {
        Assert.True(result.Code == 0, "exit " + result.Code + ": " + result.Out);
        Assert.Equal(["tests=true"], result.Lines);
        Assert.StartsWith("tests=true: ", result.Out, StringComparison.Ordinal);
        Assert.Contains(reason, result.Out, StringComparison.Ordinal);
        Assert.DoesNotContain(Skip, result.Out, StringComparison.Ordinal);
    }

    /// <summary>A repo on <c>develop</c> with a base commit of backlog, the root CLAUDE.md and a code file.</summary>
    private async Task Init()
    {
        await Git("init", "-q");
        await Git("checkout", "-q", "-b", "develop");
        Write("backlog.md", "- [ ] [#1 X](backlog/001-x.md)\n");
        Write("backlog/001-x.md", "# X\n");
        Write("CLAUDE.md", ClaudeMd);
        Write("src/Context.Core/A.cs", "class A;\n");
        File.WriteAllText(output, "");
        baseSha = await Commit("base");
    }

    private void Write(string relative, string text)
    {
        string path = Path.Combine(repo, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private void Replace(string relative, string old, string text)
    {
        string path = Path.Combine(repo, relative);
        string content = File.ReadAllText(path);
        Assert.Contains(old, content, StringComparison.Ordinal);
        File.WriteAllText(path, content.Replace(old, text, StringComparison.Ordinal));
    }

    /// <summary>Commits everything and returns the new commit's SHA.</summary>
    private async Task<string> Commit(string message)
    {
        await Git("add", "-A");
        await Git(
            "-c", "user.name=Context Tests", "-c", "user.email=tests@example.invalid", "-c", "commit.gpgsign=false",
            "commit", "-q", "--allow-empty", "-m", message);
        return (await Git("rev-parse", "HEAD")).Trim();
    }

    private async Task<string> Git(params string[] arguments)
    {
        ProcessStartInfo startInfo = NewStartInfo("git");
        startInfo.ArgumentList.Add("-C");
        startInfo.ArgumentList.Add(repo);
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        (int code, string stdout, string stderr) = await RunProcess(startInfo);
        Assert.True(code == 0, "git " + string.Join(' ', arguments) + " failed: " + stderr);
        return stdout;
    }

    private Task<Result> Push(string before, string head) =>
        RunScript(
            "push",
            JsonSerializer.Serialize(new Dictionary<string, string> { ["before"] = before, ["after"] = head }),
            head);

    /// <summary>
    /// Runs the script in the repo with the event <paramref name="name"/>, the payload written to the event file
    /// (no file when <paramref name="payload"/> is null) and <c>GITHUB_SHA</c> <paramref name="sha"/>.
    /// </summary>
    private async Task<Result> RunScript(string name, string? payload, string sha)
    {
        if (payload is null)
        {
            File.Delete(eventPath);
        }
        else
        {
            File.WriteAllText(eventPath, payload);
        }

        ProcessStartInfo startInfo = NewStartInfo("python3");
        startInfo.WorkingDirectory = repo;
        startInfo.ArgumentList.Add(Script);
        startInfo.Environment["GITHUB_EVENT_NAME"] = name;
        startInfo.Environment["GITHUB_EVENT_PATH"] = eventPath;
        startInfo.Environment["GITHUB_SHA"] = sha;
        startInfo.Environment["GITHUB_OUTPUT"] = output;

        (int code, string stdout, string stderr) = await RunProcess(startInfo);
        Assert.True(stderr.Length == 0, "the script wrote to stderr: " + stderr);
        string[] lines = File.Exists(output)
            ? File.ReadAllText(output).Split('\n', StringSplitOptions.RemoveEmptyEntries)
            : [];
        return new Result(code, lines, stdout.ReplaceLineEndings("\n"));
    }

    /// <summary>A start info with redirected streams and git kept away from any global, system or outer repo state.</summary>
    private static ProcessStartInfo NewStartInfo(string fileName)
    {
        ProcessStartInfo startInfo = new ProcessStartInfo(fileName)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        startInfo.Environment["GIT_CONFIG_GLOBAL"] = "/dev/null";
        startInfo.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        foreach (string variable in (string[])["GIT_DIR", "GIT_WORK_TREE", "GIT_INDEX_FILE", "GIT_OBJECT_DIRECTORY"])
        {
            startInfo.Environment.Remove(variable);
        }

        return startInfo;
    }

    private static async Task<(int Code, string Out, string Err)> RunProcess(ProcessStartInfo startInfo)
    {
        using Process process = Process.Start(startInfo)!;
        process.StandardInput.Close();
        Task<string> error = process.StandardError.ReadToEndAsync();
        string stdout = await process.StandardOutput.ReadToEndAsync();
        string stderr = await error;
        await process.WaitForExitAsync();
        return (process.ExitCode, stdout, stderr);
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
