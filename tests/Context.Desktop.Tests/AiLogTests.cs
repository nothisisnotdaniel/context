namespace Context.Tests;

// 1087 AC-15: the AI log, each test in its own temp root with a fixed fake clock.
public sealed class AiLogTests : IDisposable
{
    private const string Stamp = "2026-12-28T08:15:30Z";

    private readonly string root = Path.Combine(Path.GetTempPath(), "context-ailog-" + Guid.NewGuid().ToString("N"));

    public AiLogTests()
    {
        Directory.CreateDirectory(root);
    }

    public void Dispose() => Directory.Delete(root, recursive: true);

    private AiLog Create() => new AiLog(root, () => new DateTime(2026, 12, 28, 8, 15, 30, DateTimeKind.Utc));

    // Each failure is one dated line with its own fixed text in .logs/ai.log, owner-only off Windows.
    [Fact]
    public void Write_EveryFailure_OneDatedFixedLine()
    {
        AiLog log = Create();
        AiFailure[] all = Enum.GetValues<AiFailure>();

        foreach (AiFailure failure in all)
        {
            log.Write(failure);
        }

        Assert.Equal(Path.Combine(root, ".logs", "ai.log"), log.LogPath);
        string[] lines = File.ReadAllText(log.LogPath).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(all.Select(f => Stamp + " " + DesktopText.AiFailureText(f)), lines);
        Assert.Equal(all.Length, lines.Distinct().Count());
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(log.LogPath));
        }
    }

    // Failures at the same time lose no line.
    [Fact]
    public void Write_AtTheSameTime_KeepsEveryLine()
    {
        AiLog log = Create();

        Parallel.For(0, 40, _ => log.Write(AiFailure.Timeout));

        Assert.Equal(40, File.ReadAllLines(log.LogPath).Length);
    }

    // A folder in the log's place: nothing is written and nothing is thrown.
    [Fact]
    public void Write_CantWrite_DoesNotThrow()
    {
        AiLog log = Create();
        Directory.CreateDirectory(log.LogPath);

        log.Write(AiFailure.Failed);

        Assert.Empty(Directory.GetFileSystemEntries(log.LogPath));
    }
}
