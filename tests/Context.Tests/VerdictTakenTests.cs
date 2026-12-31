namespace Context.Tests;

// 1138 AC-17: verdict-decisions.json, the decisions of Verdict taken into a note or dismissed.
public sealed class VerdictTakenTests : IDisposable
{
    private static readonly DateTimeOffset At = new(2026, 12, 30, 10, 0, 0, TimeSpan.Zero);

    private readonly string root = Directory.CreateTempSubdirectory("context-taken-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    [Fact]
    public void Save_Read_RoundTrip_OwnerOnly_NoTempFile()
    {
        VerdictTaken taken = new(root);
        Assert.Empty(taken.Read());
        VerdictTakenDecision[] decisions =
        [
            new("A", 1, null, null, At, VerdictTaken.HashOf("x"), null),
            new("B", 2, "ab12-42", "A", At.AddDays(1), VerdictTaken.HashOf("y"), new VerdictTakenText("ab12-42", 7, VerdictTaken.HashOf("z"))),
        ];

        taken.Save(decisions);

        Assert.Equal(decisions, taken.Read());
        Assert.Equal([VerdictTaken.FileName], Directory.GetFileSystemEntries(root).Select(p => Path.GetFileName(p)!));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(taken.FilePath));
        }
    }

    // The oldest go first: at 1000 decisions, and earlier when the file would be too large.
    [Fact]
    public void Save_OverFull_DropsOldest()
    {
        VerdictTaken taken = new(root);
        taken.Save(Enumerable.Range(0, VerdictTaken.MaxDecisions + 2).Select(i => Dismissed("R" + i)).ToList());

        IReadOnlyList<VerdictTakenDecision> kept = taken.Read();

        Assert.Equal(VerdictTaken.MaxDecisions, kept.Count);
        Assert.Equal(("R2", "R1001"), (kept[0].Request, kept[^1].Request));

        string wide = new('k', 500);
        taken.Save(Enumerable.Range(0, VerdictTaken.MaxDecisions).Select(i => new VerdictTakenDecision(
            "R" + i, 1, wide, wide, At, VerdictTaken.HashOf("x"), null)).ToList());

        Assert.InRange(new FileInfo(taken.FilePath).Length, VerdictTaken.MaxBytes - 2000, VerdictTaken.MaxBytes);
        Assert.Contains("\"R999\"", File.ReadAllText(taken.FilePath), StringComparison.Ordinal);
        Assert.DoesNotContain("\"R0\"", File.ReadAllText(taken.FilePath), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("{\"decisions\":[{\"request\":\"A\"}]}")]
    [InlineData("{\"decisions\":[],\"decisions\":[]}")]
    public void Read_Broken_Throws(string text)
    {
        File.WriteAllText(Path.Combine(root, VerdictTaken.FileName), text);

        Assert.Throws<VerdictTakenException>(() => new VerdictTaken(root).Read());
        Assert.Equal(text, File.ReadAllText(Path.Combine(root, VerdictTaken.FileName)));
    }

    [Fact]
    public void Read_TooLargeOrTooMany_Throws()
    {
        VerdictTaken taken = new(root);
        taken.Save([Dismissed("A")]);
        string text = File.ReadAllText(taken.FilePath);
        File.WriteAllText(taken.FilePath, text.PadRight((int)VerdictTaken.MaxBytes));
        Assert.Single(taken.Read());
        File.AppendAllText(taken.FilePath, " ");
        Assert.Throws<VerdictTakenException>(() => taken.Read());

        string one = text[(text.IndexOf('[') + 1)..text.LastIndexOf(']')];
        File.WriteAllText(taken.FilePath, $"{{\"decisions\":[{string.Join(",", Enumerable.Repeat(one, VerdictTaken.MaxDecisions + 1))}]}}");
        Assert.Throws<VerdictTakenException>(() => taken.Read());
    }

    private static VerdictTakenDecision Dismissed(string request) => new(request, 1, null, null, At, VerdictTaken.HashOf("x"), null);
}
