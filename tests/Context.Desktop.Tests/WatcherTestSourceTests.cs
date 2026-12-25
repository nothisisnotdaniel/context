namespace Context.Tests;

// 570 AC-2: the watcher tests failed in full runs under load because they waited for time (fixed delays, a clock
// loop) instead of a state. None of their files may wait for time again; each waits on a named, bounded state.
public sealed class WatcherTestSourceTests
{
    public static readonly TheoryData<string> WatcherTests = new()
    {
        "tests/Context.Desktop.Tests/DataWatcherTests.cs",
        "tests/Context.Desktop.Tests/FolderWatchTests.cs",
        "tests/Context.Desktop.Tests/OpenRequestWatcherTests.cs",
        "tests/Context.Desktop.Tests/ScreenshotFolderWatcherTests.cs",
    };

    // Spelled in pieces, so a search of the watcher tests for these never finds this file.
    private static readonly string[] TimeWaits =
    [
        "Task." + "Delay(",
        "Thread." + "Sleep(",
        "DateTime." + "UtcNow",
        "DateTime." + "Now",
    ];

    [Theory]
    [MemberData(nameof(WatcherTests))]
    public void WatcherTest_WaitsForNoTime(string file)
    {
        string[] lines = File.ReadAllLines(Path.Combine(RepoFiles.Root(), file));

        Assert.Empty(Problems(lines).Select(p => $"{file}: {p}"));
    }

    [Theory]
    [InlineData("await Task." + "Delay(500);")]
    [InlineData("    Thread." + "Sleep(100);")]
    [InlineData("DateTime until = DateTime." + "UtcNow.AddSeconds(10);")]
    [InlineData("while (state.Builds < 2 && DateTime." + "UtcNow < until)")]
    [InlineData("DateTime start = DateTime." + "Now;")]
    public void Problems_FlagsAWaitForTime(string line)
    {
        Assert.Single(Problems(["// a comment line", line]), p => p.StartsWith("line 2: ", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Assert.True(SpinWait." + "SpinUntil(() => watcher.Quiet, Wait), \"quiet\");")]
    [InlineData("RetryDelay = _ => Task.CompletedTask,")]
    [InlineData("ready.WaitLive(data.Root, Wait, nameof(DataWatcher));")]
    public void Problems_AcceptsAWaitForAState(string line)
    {
        Assert.Empty(Problems([line]));
    }

    // Every line that waits for time, as "line <n>: <what>".
    private static List<string> Problems(IReadOnlyList<string> lines)
    {
        List<string> found = [];
        for (int i = 0; i < lines.Count; i++)
        {
            foreach (string wait in TimeWaits.Where(w => lines[i].Contains(w, StringComparison.Ordinal)))
            {
                found.Add($"line {i + 1}: {wait.TrimEnd('(')} (wait for a state, not for time)");
            }
        }

        return found;
    }
}
