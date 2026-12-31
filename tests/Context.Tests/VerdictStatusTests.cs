using System.Text;

namespace Context.Tests;

// 1136 AC-3, AC-11, AC-12, AC-13: reading Verdict's status files, which are untrusted, the rule for a question's
// standing, and verdict-sent.json.
public sealed class VerdictStatusTests : IDisposable
{
    private const string Key = "ab12-42";

    private static readonly DateTime Now = new(2026, 10, 29, 9, 0, 0, DateTimeKind.Utc);

    private readonly string parent = Path.Combine(Path.GetTempPath(), "context-verdict-" + Guid.NewGuid().ToString("N"));
    private readonly string verdict;
    private readonly VerdictSent sent;

    public VerdictStatusTests()
    {
        verdict = Path.Combine(parent, "Verdict");
        sent = new VerdictSent(Path.Combine(parent, "Context"));
        VerdictFiles.Make(verdict);
    }

    public void Dispose() => Directory.Delete(parent, recursive: true);

    // AC-3: every state with its fields.
    [Theory]
    [InlineData("draft", (int)VerdictState.Draft)]
    [InlineData("open", (int)VerdictState.Open)]
    [InlineData("decided", (int)VerdictState.Decided)]
    [InlineData("undecided", (int)VerdictState.Undecided)]
    [InlineData("withdrawn", (int)VerdictState.Withdrawn)]
    [InlineData("superseded", (int)VerdictState.Superseded)]
    [InlineData("discarded", (int)VerdictState.Discarded)]
    public void ReadAll_ValidFile(string state, int expected)
    {
        VerdictFiles.WriteStatus(verdict, "r1", state);

        VerdictStatus status = Assert.Single(VerdictStatus.ReadAll(verdict));

        Assert.Equal((Key, "r1", (VerdictState)expected), (status.Key, status.Request, status.State));
        Assert.Equal(VerdictFiles.Updated, status.Updated);
        bool open = state == "open";
        Assert.Equal(open ? (1, 3) : (0, 0), (status.Given, status.Needed));
        Assert.Equal(open ? new DateTimeOffset(2026, 11, 5, 12, 0, 0, TimeSpan.Zero) : (DateTimeOffset?)null, status.Due);
    }

    // AC-12: each file that isn't strictly of the format is skipped (the text on the left becomes the one on the right).
    [Theory]
    [InlineData("\"version\":1", "\"version\":2")]
    [InlineData("\"version\":1", "\"version\":\"1\"")]
    [InlineData("\"version\":1", "\"version\":1,\"more\":1")]
    [InlineData("\"version\":1", "\"version\":1,\"version\":1")]
    [InlineData("\"version\":1,", "")]
    [InlineData("\"round\":1", "\"round\":0")]
    [InlineData("\"round\":1", "\"round\":1.5")]
    [InlineData("\"state\":\"open\"", "\"state\":\"Open\"")]
    [InlineData("\"state\":\"open\"", "\"state\":\"closed\"")]
    [InlineData("\"state\":\"open\"", "\"state\":\"draft\"")]
    [InlineData("\"state\":\"open\"", "\"state\":null")]
    [InlineData("\"verdictsGiven\":1", "\"verdictsGiven\":4")]
    [InlineData("\"verdictsGiven\":1", "\"verdictsGiven\":-1")]
    [InlineData("\"verdictsGiven\":1", "\"verdictsGiven\":null")]
    [InlineData("\"verdictsNeeded\":3", "\"verdictsNeeded\":99999999999")]
    [InlineData("\"request\":\"r1\"", "\"request\":\"r2\"")]
    [InlineData("\"questionKey\":\"ab12-42\"", "\"questionKey\":\"\"")]
    [InlineData("\"questionKey\":\"ab12-42\"", "\"questionKey\":\"a b\"")]
    [InlineData("\"note\":\"Plan\"", "\"note\":\" \"")]
    [InlineData("\"note\":\"Plan\"", "\"note\":\"a\\u0007b\"")]
    [InlineData("\"note\":\"Plan\"", "\"note\":\"\\ud800\"")]
    [InlineData("2026-11-05T12", "soon")]
    [InlineData("2026-10-29T09", "yesterday")]
    [InlineData("{", "[")]
    [InlineData("}", "")]
    public void ReadAll_BadFile_Skipped(string part, string bad)
    {
        string good = VerdictFiles.Status("r1", "open");
        Assert.Contains(part, good, StringComparison.Ordinal);
        File.WriteAllText(VerdictFiles.StatusPath(verdict, "r1"), good.Replace(part, bad, StringComparison.Ordinal));
        VerdictFiles.WriteStatus(verdict, "r9", "draft");

        Assert.Equal(["r9"], VerdictStatus.ReadAll(verdict).Select(s => s.Request));
    }

    // AC-12: 4096 bytes are read, 4097 not; neither are other names, .tmp files, links, folders and FIFOs.
    [Fact]
    public void ReadAll_SizeNamesAndSpecialFiles()
    {
        string text = VerdictFiles.Status("fits", "draft");
        File.WriteAllText(VerdictFiles.StatusPath(verdict, "fits"), text.PadRight(4096));
        File.WriteAllText(VerdictFiles.StatusPath(verdict, "over"), VerdictFiles.Status("over", "draft").PadRight(4097));
        File.WriteAllText(Path.Combine(verdict, "context-status", "r1.tmp"), VerdictFiles.Status("r1", "draft"));
        File.WriteAllText(VerdictFiles.StatusPath(verdict, "a b"), VerdictFiles.Status("a b", "draft"));
        Directory.CreateDirectory(VerdictFiles.StatusPath(verdict, "folder"));
        if (!OperatingSystem.IsWindows())
        {
            string outside = Path.Combine(parent, "linked.json");
            File.WriteAllText(outside, VerdictFiles.Status("linked", "draft"));
            File.CreateSymbolicLink(VerdictFiles.StatusPath(verdict, "linked"), outside);
            SpecialFiles.MakeFifo(VerdictFiles.StatusPath(verdict, "fifo"));
        }

        Assert.Equal(["fits"], VerdictStatus.ReadAll(verdict).Select(s => s.Request));
    }

    // AC-12: of 1001 files the one written first is not read; a missing folder is empty and not made.
    [Fact]
    public void ReadAll_AtMost1000Files()
    {
        for (int i = 0; i <= VerdictStatus.MaxFiles; i++)
        {
            string request = "r" + i;
            VerdictFiles.WriteStatus(verdict, request, "draft");
            File.SetLastWriteTimeUtc(VerdictFiles.StatusPath(verdict, request), Now.AddMinutes(i));
        }

        IReadOnlyList<VerdictStatus> read = VerdictStatus.ReadAll(verdict);

        Assert.Equal(VerdictStatus.MaxFiles, read.Count);
        Assert.DoesNotContain(read, s => s.Request == "r0");
        string none = Path.Combine(parent, "none");
        Assert.Empty(VerdictStatus.ReadAll(none));
        Assert.False(Directory.Exists(none));
    }

    // AC-11: open, then draft, wins over everything; then a decision; then the newest ending.
    [Theory]
    [InlineData("open,draft,decided,withdrawn", (int)VerdictStandingKind.Open)]
    [InlineData("draft,decided,withdrawn", (int)VerdictStandingKind.Draft)]
    [InlineData("decided,withdrawn", (int)VerdictStandingKind.Decided)]
    [InlineData("superseded,undecided", (int)VerdictStandingKind.Decided)]
    [InlineData("undecided,discarded", (int)VerdictStandingKind.Discarded)]
    [InlineData("discarded,withdrawn", (int)VerdictStandingKind.Withdrawn)]
    [InlineData("", (int)VerdictStandingKind.NotSent)]
    public void Standing_SeveralStatuses(string states, int expected)
    {
        // The later a state is in the list, the newer its file.
        string[] all = states.Split(',', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < all.Length; i++)
        {
            VerdictFiles.WriteStatus(verdict, "r" + i, all[i], updated: VerdictFiles.Updated.AddMinutes(i));
        }

        VerdictFiles.WriteStatus(verdict, "other", "open", "ab12-7");

        Assert.Equal((VerdictStandingKind)expected, Standing(Now).Kind);
    }

    // AC-11: with equal times the answer is the same whichever file comes first.
    [Fact]
    public void Standing_EqualTimes_Stable()
    {
        VerdictFiles.WriteStatus(verdict, "b", "withdrawn");
        VerdictFiles.WriteStatus(verdict, "a", "discarded");

        Assert.Equal(VerdictStandingKind.Discarded, Standing(Now).Kind);
    }

    // AC-11: after a send only a request that wasn't known then counts; without one it waits for ten minutes.
    [Fact]
    public void Standing_AfterSend_OldRequestDoesNotCount()
    {
        VerdictFiles.WriteStatus(verdict, "old", "withdrawn", updated: VerdictFiles.Updated.AddDays(1));
        sent.Save([new VerdictSentQuestion(Key, Now, ["old"])]);

        VerdictStanding before = Standing(Now.AddMinutes(10).AddTicks(-1));
        VerdictStanding after = Standing(Now.AddMinutes(10));

        Assert.Equal((VerdictStandingKind.Waiting, true, false), (before.Kind, before.Blocks, before.CanSend));
        Assert.Equal((VerdictStandingKind.NoStatus, false, true), (after.Kind, after.Blocks, after.CanSend));
        Assert.Equal(VerdictStandingKind.NoStatus, Standing(Now.AddMinutes(-10)).Kind);

        VerdictFiles.WriteStatus(verdict, "new", "undecided");
        Assert.Equal(VerdictStandingKind.Undecided, Standing(Now).Kind);

        // A request opened again in Verdict counts, although it was known.
        VerdictFiles.WriteStatus(verdict, "old", "open");
        Assert.Equal(VerdictStandingKind.Open, Standing(Now).Kind);
    }

    // AC-10: the waiting file counts for as long as it is there; a broken record hides nothing and throws nothing.
    [Fact]
    public void Standing_PendingFile_Waiting()
    {
        File.WriteAllText(Path.Combine(verdict, "intake", "context-ab12-42.json"), "{}");
        Directory.CreateDirectory(Path.GetDirectoryName(sent.FilePath)!);
        File.WriteAllText(sent.FilePath, "broken");
        VerdictFiles.WriteStatus(verdict, "r1", "withdrawn");

        Assert.Equal(VerdictStandingKind.Waiting, Standing(Now.AddDays(1)).Kind);
    }

    // AC-13: at most 500 questions; a save drops the oldest.
    [Fact]
    public void Sent_KeepsNewest500()
    {
        Assert.Empty(sent.Read());

        sent.Save(Enumerable.Range(0, 501).Select(i => new VerdictSentQuestion("ab12-" + i, Now, ["r" + i])).ToList());

        IReadOnlyList<VerdictSentQuestion> read = sent.Read();
        Assert.Equal(500, read.Count);
        Assert.Equal(("ab12-1", "ab12-500"), (read[0].Key, read[^1].Key));
        Assert.Equal((Now, DateTimeKind.Utc), (read[0].Sent, read[0].Sent.Kind));
        Assert.Equal(["r1"], read[0].Known);
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(sent.FilePath));
        }
    }

    // AC-13: the file stays under 256 KiB, dropping the oldest.
    [Fact]
    public void Sent_StaysUnderMaxBytes()
    {
        List<string> known = Enumerable.Range(0, 1000).Select(i => i.ToString("D64")).ToList();

        sent.Save(Enumerable.Range(0, 5).Select(i => new VerdictSentQuestion("ab12-" + i, Now, known)).ToList());

        Assert.Equal(["ab12-2", "ab12-3", "ab12-4"], sent.Read().Select(q => q.Key));
        Assert.InRange(new FileInfo(sent.FilePath).Length, 1, VerdictSent.MaxBytes);
    }

    // AC-11, AC-13: a file that is too large, not of the shape or no regular file is refused, not read as empty.
    [Fact]
    public void Sent_BadFile_Throws()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(sent.FilePath)!);
        string one = "{\"key\":\"ab12-1\",\"sent\":\"2026-10-29T09:00:00Z\",\"known\":[]}";
        foreach (string text in new[]
        {
            "", "{}", "[]", "{\"questions\":{}}", $"{{\"questions\":[{one},{one}]}}",
            "{\"questions\":[" + one.Replace("ab12-1", "../x", StringComparison.Ordinal) + "]}",
            "{\"questions\":[" + one.Replace("2026", "x", StringComparison.Ordinal) + "]}",
            "{\"questions\":[" + one.Replace("[]", "[\"a b\"]", StringComparison.Ordinal) + "]}",
            "{\"questions\":[" + string.Join(",", Enumerable.Range(0, 501).Select(i => one.Replace("ab12-1", "ab12-" + i, StringComparison.Ordinal))) + "]}",
            $"{{\"questions\":[{one}]}}".PadRight((int)VerdictSent.MaxBytes + 1),
        })
        {
            File.WriteAllText(sent.FilePath, text, new UTF8Encoding(false));
            Assert.Throws<VerdictSentException>(() => sent.Read());
        }

        File.WriteAllText(sent.FilePath, $"{{\"questions\":[{one}]}}");
        Assert.Single(sent.Read());
        File.Delete(sent.FilePath);
        Directory.CreateDirectory(sent.FilePath);
        Assert.Throws<VerdictSentException>(() => sent.Read());
    }

    private VerdictStanding Standing(DateTime now) => VerdictStanding.Read(verdict, sent, [Key], now)[Key];
}
