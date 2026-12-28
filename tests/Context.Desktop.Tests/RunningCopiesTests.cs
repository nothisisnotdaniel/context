namespace Context.Tests;

/// <summary>
/// The count of open copies (job 1066). Each test uses its own made-up executable path, so it never meets a real copy of
/// the app or another test.
/// </summary>
public sealed class RunningCopiesTests
{
    private readonly string executable = Path.Combine(Path.GetTempPath(), "context-copies-" + Guid.NewGuid().ToString("N"), "Context");

    [Fact]
    public void OnlyCopy_IsAlone_AndTheLastOneWhenItCloses()
    {
        using RunningCopies only = RunningCopies.Enter(executable);

        Assert.True(only.AloneAtStart);
        Assert.True(only.Leave());
    }

    // A second copy puts nothing in place at its start, and neither copy does while the other one is open.
    [Fact]
    public void TwoCopies_OnlyTheOneThatClosesLastIsTheLast()
    {
        using RunningCopies first = RunningCopies.Enter(executable);
        using RunningCopies second = RunningCopies.Enter(executable);

        Assert.True(first.AloneAtStart);
        Assert.False(second.AloneAtStart);
        Assert.False(first.Leave());
        Assert.True(second.Leave());
    }

    // A copy started while the closing one is still ending finds itself alone, so it puts the build in place itself.
    [Fact]
    public void CopyStartedAfterLeave_IsAlone()
    {
        using RunningCopies closing = RunningCopies.Enter(executable);
        Assert.True(closing.Leave());

        using RunningCopies next = RunningCopies.Enter(executable);

        Assert.True(next.AloneAtStart);
    }

    [Fact]
    public void AnotherExecutable_DoesNotCount()
    {
        using RunningCopies other = RunningCopies.Enter(executable + "-other");
        using RunningCopies only = RunningCopies.Enter(executable);

        Assert.True(only.AloneAtStart);
        Assert.True(only.Leave());
    }

    // Windows paths have no case.
    [Fact]
    public void PathInAnotherCase_IsTheSameCopyOnlyOnWindows()
    {
        using RunningCopies first = RunningCopies.Enter(executable + "-a");
        using RunningCopies second = RunningCopies.Enter(executable + "-A");

        Assert.Equal(!OperatingSystem.IsWindows(), second.AloneAtStart);
    }
}
