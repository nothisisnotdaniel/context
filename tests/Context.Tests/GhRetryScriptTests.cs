using System.Diagnostics;

namespace Context.Tests;

/// <summary>
/// Checks <c>.github/scripts/gh-retry.sh</c> (job 521): run with <c>sh</c> and <c>bash</c> against a stub <c>gh</c>
/// first on <c>PATH</c> that logs each call's arguments and fails its first calls as a counter file says.
/// <c>GH_RETRY_WAIT=0</c>, so no test waits; each test has its own temp folder. No network.
/// </summary>
public sealed class GhRetryScriptTests
{
    private const string EndOfCall = "--end-of-call--";

    private static readonly string Script = Path.Combine(FindRepoRoot(), ".github", "scripts", "gh-retry.sh");

    // AC-1: no arguments prints a usage line, exits 2 and never runs gh.
    [Theory]
    [InlineData("sh")]
    [InlineData("bash")]
    public async Task NoArguments_PrintsUsage_AndRunsNoGh(string shell)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string folder = NewTempFolder();
        try
        {
            Result result = await Run(folder, shell, [], fails: 0);

            Assert.Equal(2, result.Code);
            Assert.StartsWith("usage: sh gh-retry.sh ", result.Err, StringComparison.Ordinal);
            Assert.Empty(result.Out);
            Assert.Empty(Calls(folder));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // AC-1: a wait that is not all digits is refused the same way, and is never run as code.
    [Theory]
    [InlineData("sh", "")]
    [InlineData("sh", "abc")]
    [InlineData("sh", "1.5")]
    [InlineData("sh", "-1")]
    [InlineData("sh", " 1")]
    [InlineData("sh", "1\n2")]
    [InlineData("sh", "$(touch marker)")]
    [InlineData("bash", "2s")]
    [InlineData("bash", "$(touch marker)")]
    public async Task BadWait_IsRefused_AndRunsNoGh(string shell, string wait)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string folder = NewTempFolder();
        try
        {
            Result result = await Run(folder, shell, ["release", "view", "v1.2.3"], fails: 0, wait: wait);

            Assert.Equal(2, result.Code);
            Assert.Contains("is not a whole number of seconds", result.Err, StringComparison.Ordinal);
            Assert.Empty(Calls(folder));
            Assert.False(File.Exists(Path.Combine(folder, "marker")), "the wait was run as code");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // AC-2: a first try that succeeds runs gh once with the arguments unchanged and passes its stdout through.
    [Theory]
    [InlineData("sh")]
    [InlineData("bash")]
    public async Task FirstTrySucceeds_RunsGhOnce_WithTheSameArguments(string shell)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string folder = NewTempFolder();
        try
        {
            string[] arguments =
                ["release", "upload", "v1.2.3", "a file with spaces.zip", "*", "$(touch marker)", "--clobber"];
            Result result = await Run(folder, shell, arguments, fails: 0);

            Assert.True(result.Code == 0, "exit " + result.Code + ": " + result.Err);
            Assert.Equal([arguments], Calls(folder));
            Assert.Equal("output of call 1\n\n", result.Out);
            Assert.Empty(result.Err);
            Assert.False(File.Exists(Path.Combine(folder, "marker")), "an argument was run as code");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // AC-3: one or two failed tries, then success: exit 0, a retry line per failed try, gh's stderr visible, and
    // only the successful try's stdout.
    [Theory]
    [InlineData("sh", 1)]
    [InlineData("sh", 2)]
    [InlineData("bash", 1)]
    [InlineData("bash", 2)]
    public async Task FailedTriesThenSuccess_ExitsZero(string shell, int fails)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string folder = NewTempFolder();
        try
        {
            string[] arguments = ["release", "view", "v1.2.3", "--json", "isDraft"];
            Result result = await Run(folder, shell, arguments, fails);

            Assert.True(result.Code == 0, "exit " + result.Code + ": " + result.Err);
            Assert.Equal(Enumerable.Repeat(arguments, fails + 1), Calls(folder));
            Assert.Equal("output of call " + (fails + 1) + "\n\n", result.Out);
            List<string> expected = [];
            for (int call = 1; call <= fails; call++)
            {
                expected.Add("release not found (call " + call + ")");
                expected.Add("gh release failed (try " + call + " of 3); retrying");
            }

            Assert.Equal(expected, ErrLines(result));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // AC-4: three failed tries: exit 1 after exactly 3 calls, the last stderr line says so.
    [Theory]
    [InlineData("sh", 3)]
    [InlineData("bash", 3)]
    [InlineData("sh", 5)]
    public async Task ThreeFailedTries_ExitOne(string shell, int fails)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string folder = NewTempFolder();
        try
        {
            string[] arguments = ["release", "upload", "v1.2.3", "a.zip", "--clobber"];
            Result result = await Run(folder, shell, arguments, fails);

            Assert.Equal(1, result.Code);
            Assert.Equal(Enumerable.Repeat(arguments, 3), Calls(folder));
            Assert.Empty(result.Out);
            List<string> err = ErrLines(result);
            Assert.Equal("gh release failed after 3 tries", err[^1]);
            Assert.Equal(
                [
                    "release not found (call 1)", "gh release failed (try 1 of 3); retrying",
                    "release not found (call 2)", "gh release failed (try 2 of 3); retrying",
                    "release not found (call 3)", "gh release failed after 3 tries",
                ],
                err);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private sealed record Result(int Code, string Out, string Err);

    private static List<string> ErrLines(Result result) =>
        [.. result.Err.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries)];

    /// <summary>Each logged gh call as its list of arguments.</summary>
    private static List<string[]> Calls(string folder)
    {
        string path = Path.Combine(folder, "gh.log");
        List<string[]> calls = [];
        if (!File.Exists(path))
        {
            return calls;
        }

        List<string> current = [];
        foreach (string line in File.ReadAllText(path).Split('\n'))
        {
            if (line == EndOfCall)
            {
                calls.Add([.. current]);
                current.Clear();
            }
            else
            {
                current.Add(line);
            }
        }

        return calls;
    }

    /// <summary>
    /// Runs the script with <paramref name="shell"/> in <paramref name="folder"/> and a stub <c>gh</c> whose first
    /// <paramref name="fails"/> calls print to stdout and <c>release not found (call n)</c> to stderr, then exit 1;
    /// later calls print <c>output of call n</c> and an empty line. <paramref name="wait"/> is <c>GH_RETRY_WAIT</c>.
    /// </summary>
    private static async Task<Result> Run(string folder, string shell, string[] arguments, int fails, string wait = "0")
    {
        string bin = Path.Combine(folder, "stub-bin");
        Directory.CreateDirectory(bin);
        string stub = "#!/bin/sh\n"
            + "for arg in \"$@\"; do printf '%s\\n' \"$arg\" >> \"$STUB_DIR/gh.log\"; done\n"
            + "printf '%s\\n' '" + EndOfCall + "' >> \"$STUB_DIR/gh.log\"\n"
            + "n=$(( $(cat \"$STUB_DIR/calls\") + 1 ))\n"
            + "echo \"$n\" > \"$STUB_DIR/calls\"\n"
            + "if [ \"$n\" -le \"$STUB_FAILS\" ]; then\n"
            + "  echo \"partial output of call $n\"\n"
            + "  echo \"release not found (call $n)\" >&2\n"
            + "  exit 1\n"
            + "fi\n"
            + "printf 'output of call %s\\n\\n' \"$n\"\n";
        string gh = Path.Combine(bin, "gh");
        File.WriteAllText(gh, stub);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(gh, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        File.WriteAllText(Path.Combine(folder, "calls"), "0");

        ProcessStartInfo startInfo = new ProcessStartInfo(shell)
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

        startInfo.Environment["PATH"] = bin + ":" + Environment.GetEnvironmentVariable("PATH");
        startInfo.Environment["STUB_DIR"] = folder;
        startInfo.Environment["STUB_FAILS"] = fails.ToString(System.Globalization.CultureInfo.InvariantCulture);
        startInfo.Environment["GH_RETRY_WAIT"] = wait;

        using Process process = Process.Start(startInfo)!;
        process.StandardInput.Close();
        Task<string> error = process.StandardError.ReadToEndAsync();
        string stdout = await process.StandardOutput.ReadToEndAsync();
        string stderr = await error;
        await process.WaitForExitAsync();
        return new Result(process.ExitCode, stdout, stderr);
    }

    private static string NewTempFolder()
    {
        string folder = Path.Combine(Path.GetTempPath(), "context-gh-retry-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return folder;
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
