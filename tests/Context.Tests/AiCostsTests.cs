using System.Text;

namespace Context.Tests;

// 1094: the cost log and the sums of the AI budget, against real files in the test's own temp folder and fixed times.
public sealed class AiCostsTests : IDisposable
{
    // The entry most tests log: Sonnet, 14 input and 5 output tokens.
    private const string Line =
        "{\"date\":\"2026-12-28T13:25:01.123Z\",\"feature\":\"Test request\",\"model\":\"claude-sonnet-5-6\","
        + "\"inputTokens\":14,\"outputTokens\":5,\"cost\":0.000078}\n";

    private static readonly DateTime Now = new DateTime(2026, 12, 28, 13, 25, 1, 123, DateTimeKind.Utc);

    private static readonly AiPriceList Prices = new AiPriceList(AiPriceList.Defaults);

    private readonly string root = Path.Combine(Path.GetTempPath(), "context-costs-" + Guid.NewGuid().ToString("N"));

    public AiCostsTests()
    {
        Directory.CreateDirectory(root);
    }

    public void Dispose() => Directory.Delete(root, recursive: true);

    private AiCosts Costs => new AiCosts(root);

    private string LogPath => Path.Combine(root, AiCosts.FileName);

    private string LockPath => Path.Combine(root, AiCosts.LockFileName);

    private static AiCostEntry Entry(DateTime? utc = null, decimal cost = 0.000078m) =>
        new AiCostEntry(utc ?? Now, "Test request", "claude-sonnet-5-6", 14, 5, cost, estimated: false);

    private static AiPreview Preview(string text, int maxReplyTokens, AiModel model) =>
        new AiPreview(AiRequest.WithoutNotes("Test request", text, maxReplyTokens), text, model);

    // One finished request, as AiRequests runs it.
    private void Add(AiCostEntry entry)
    {
        Assert.Null(Costs.Begin(Now, out AiCosts.Run? run));
        using (run)
        {
            Assert.Null(run!.Keep(entry));
            run.Finish(entry);
        }
    }

    // AC-6: UTF-8 bytes and 1,000 more go in, the most reply tokens come out, each at its price.
    [Theory]
    [InlineData("Hello", 1005)]
    [InlineData("Grüße 日本 😀", 1019)]
    [InlineData("", 1000)]
    public void Highest_CountsBytesAndTheExtra(string text, long input)
    {
        AiCostEntry highest = AiCosts.Highest(Preview(text, 1024, AiModels.Sonnet), Prices, Now);

        Assert.Equal((input, 1024L, true), (highest.InputTokens, highest.OutputTokens, highest.Estimated));
        Assert.Equal(((input * 2m) + (1024 * 10m)) / 1_000_000m, highest.Cost);
    }

    // AC-14: at most 100,000 input tokens cost the low Haiku prices, one more the high ones, for real and at most.
    [Fact]
    public void Haiku_HighPricesOnlyOver100000()
    {
        Assert.Equal(0.0105m, Prices.CostOf(AiModels.Haiku, 100_000, 1000));
        Assert.Equal(((100_001 * 0.50m) + (1000 * 2.50m)) / 1_000_000m, Prices.CostOf(AiModels.Haiku, 100_001, 1000));
        Assert.Equal(0.0105m, Prices.HighestCostOf(AiModels.Haiku, 100_000, 1000));
        Assert.Equal(((100_001 * 0.50m) + (1000 * 2.50m)) / 1_000_000m, Prices.HighestCostOf(AiModels.Haiku, 100_001, 1000));
    }

    // AC-14: the real tokens may be fewer than counted, so the highest cost takes the higher of both prices, input and
    // output on their own.
    [Fact]
    public void Haiku_HighestCost_TakesTheHigherOfBoth()
    {
        AiPriceList odd = AiPriceList.Of([2m, 10m, 4m, 20m, 7m, 1m, 3m, 5m]);

        Assert.Equal(((100_001 * 7m) + (1000 * 5m)) / 1_000_000m, odd.HighestCostOf(AiModels.Haiku, 100_001, 1000));
        Assert.Equal(((100_001 * 3m) + (1000 * 5m)) / 1_000_000m, odd.CostOf(AiModels.Haiku, 100_001, 1000));
    }

    // AC-7: the exact line, and earlier bytes stay as they are.
    [Fact]
    public void Add_KeepsEarlierBytes()
    {
        Add(Entry());
        Assert.Equal(Line, File.ReadAllText(LogPath));
        byte[] before = [.. "\r\n"u8, .. File.ReadAllBytes(LogPath)];
        File.WriteAllBytes(LogPath, before);

        Add(Entry(Now.AddMinutes(1)));
        Add(Entry(Now.AddMinutes(2)));

        byte[] after = File.ReadAllBytes(LogPath);
        Assert.Equal(before, after[..before.Length]);
        Assert.Equal(Line.Replace("25:01", "26:01") + Line.Replace("25:01", "27:01"), Encoding.UTF8.GetString(after[before.Length..]));
        Assert.Equal(0, new FileInfo(LockPath).Length);
        Assert.Equal(3 * 0.000078m, Costs.Month(Now).Spent);
    }

    // AC-11: the first and last millisecond of the UTC month count, those next to them don't.
    [Fact]
    public void Month_FirstToLastMillisecond()
    {
        DateTime first = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        DateTime next = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        Add(Entry(first.AddMilliseconds(-1), 1m));
        Add(Entry(first, 2m));
        Add(Entry(next.AddMilliseconds(-1), 4m));
        Add(Entry(next, 8m));
        Add(Entry(first.AddYears(-1), 16m));

        Assert.Equal(6m, Costs.Month(Now).Spent);
        Assert.Equal(6m, Costs.Month(next.AddMilliseconds(-1)).Spent);
        Assert.Equal(8m, Costs.Month(next).Spent);
        Assert.Equal(0m, Costs.Month(next.AddMonths(1)).Spent);
    }

    // AC-12: no log is no costs, and looking makes no file.
    [Fact]
    public void Month_NoLog_Nothing()
    {
        AiMonth month = Costs.Month(Now);

        Assert.Null(month.Problem);
        Assert.Equal(0m, month.Spent);
        Assert.Empty(Directory.GetFileSystemEntries(root));
    }

    // AC-12: blank lines, Windows line breaks, a byte order mark and names this version doesn't know are fine.
    [Fact]
    public void Month_SkipsBlankLines()
    {
        string more = Line.Replace("}\n", ",\"later\":[1]}\r\n");
        File.WriteAllText(LogPath, "\uFEFF" + Line + "\n  \t\r\n" + more + "\n", new UTF8Encoding(false));

        AiMonth month = Costs.Month(Now);

        Assert.Null(month.Problem);
        Assert.Equal(2 * 0.000078m, month.Spent);
    }

    // AC-12: the first line that is no valid entry is named by its number, blank lines counted; nothing is repaired.
    [Theory]
    [InlineData("x")]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("{\"date\":\"2026-12-28T13:25:01.123Z\"}")]
    [InlineData("cost\":0.000078|cost\":-1")]
    [InlineData("cost\":0.000078|cost\":\"1\"")]
    [InlineData("cost\":0.000078|cost\":1e40")]
    [InlineData("cost\":0.000078|cost\":0,\"cost\":1")]
    [InlineData("\"inputTokens\":14|\"inputTokens\":-14")]
    [InlineData("\"outputTokens\":5|\"outputTokens\":5.5")]
    [InlineData("2026-12-28T13:25:01.123Z|2026-12-28")]
    [InlineData("2026-12-28T13:25:01.123Z|2026-13-28T13:25:01.123Z")]
    [InlineData("Test request|")]
    [InlineData("}|")]
    public void Month_DamagedLine_NamesItsNumber(string damage)
    {
        string[] parts = damage.Split('|');
        string bad = parts.Length == 1 ? damage + "\n" : Line.Replace(parts[0], parts[1]);
        Assert.NotEqual(Line, bad);
        string log = Line + "\n" + Line + bad + "also bad\n";
        File.WriteAllText(LogPath, log);

        AiMonth month = Costs.Month(Now);

        Assert.Equal(AiRefusal.CostLogDamaged, month.Problem);
        Assert.Equal(4, month.Detail!.Line);
        Assert.Equal(log, File.ReadAllText(LogPath));
    }

    // AC-12: a line without an end is damaged and not read to its end.
    [Fact]
    public void Month_HugeLine_Damaged()
    {
        File.WriteAllText(LogPath, Line + new string(' ', 100_000) + Line);

        Assert.Equal((AiRefusal.CostLogDamaged, 2), (Costs.Month(Now).Problem!.Value, Costs.Month(Now).Detail!.Line));
    }

    // AC-12: an entry after a last line without a line break starts on its own line.
    [Fact]
    public void Add_AfterMissingLineBreak_OwnLine()
    {
        File.WriteAllText(LogPath, Line.TrimEnd('\n'));

        Add(Entry());

        Assert.Equal(Line + Line, File.ReadAllText(LogPath));
    }

    // AC-12: a folder or, off Windows, a link in place of the log or the lock is refused, each with its own reason.
    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void NoRegularFile_Refused(bool log, bool link)
    {
        if (link && OperatingSystem.IsWindows())
        {
            return;
        }

        string path = log ? LogPath : LockPath;
        string target = Path.Combine(root, "target.txt");
        File.WriteAllText(target, string.Empty);
        if (link)
        {
            File.CreateSymbolicLink(path, target);
        }
        else
        {
            Directory.CreateDirectory(path);
        }

        AiMonth? began = Costs.Begin(Now, out AiCosts.Run? run);
        using (run)
        {
            if (log)
            {
                Assert.Null(began);
                Assert.Equal(AiRefusal.CostLogUnusable, Costs.Month(Now).Problem);
                Assert.Equal(AiRefusal.CostLogUnusable, run!.Keep(Entry()));
            }
            else
            {
                Assert.Equal(AiRefusal.CostLockUnusable, began!.Problem);
                Assert.Null(run);
            }
        }

        Assert.Equal(string.Empty, File.ReadAllText(target));
    }

    // AC-12: access rights that keep the log or the lock from being opened are no other running request.
    [Fact]
    public void NoAccess_Refused()
    {
        if (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess)
        {
            return;
        }

        File.WriteAllText(LogPath, Line);
        File.WriteAllText(LockPath, string.Empty);
        File.SetUnixFileMode(LogPath, UnixFileMode.UserRead);
        File.SetUnixFileMode(LockPath, UnixFileMode.UserRead);

        Assert.Equal(AiRefusal.CostLogUnusable, Costs.Month(Now).Problem);
        Assert.Equal(AiRefusal.CostLockUnusable, Costs.Begin(Now, out _)!.Problem);
    }

    // AC-10: one run at a time in a folder; another folder has its own lock.
    [Fact]
    public void Begin_WhileHeld_Running()
    {
        string other = Path.Combine(root, "Other");
        Directory.CreateDirectory(other);
        Assert.Null(Costs.Begin(Now, out AiCosts.Run? first));
        using (first)
        {
            Assert.Equal(AiRefusal.Running, Costs.Begin(Now, out AiCosts.Run? second)!.Problem);
            Assert.Null(second);
            Assert.Null(new AiCosts(other).Begin(Now, out AiCosts.Run? elsewhere));
            elsewhere!.Dispose();
        }

        Assert.Null(Costs.Begin(Now, out AiCosts.Run? later));
        later!.Dispose();
    }

    // AC-17: both files are the user's alone.
    [Fact]
    public void Files_ArePrivate()
    {
        Add(Entry());

        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(LogPath));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(LockPath));
        }
    }

    // AC-13, AC-14: what can be typed as an amount.
    [Theory]
    [InlineData("5", 2, "5")]
    [InlineData(" 4,5 ", 2, "4.5")]
    [InlineData("0.10", 2, "0.10")]
    [InlineData(".5", 2, "0.5")]
    [InlineData("0.1234", 4, "0.1234")]
    [InlineData("0.123", 2, null)]
    [InlineData("5.", 2, null)]
    [InlineData("1,000.00", 2, null)]
    [InlineData("-1", 2, null)]
    [InlineData("+1", 2, null)]
    [InlineData("1e3", 2, null)]
    [InlineData("$5", 2, null)]
    [InlineData("٥", 2, null)]
    [InlineData("", 2, null)]
    [InlineData(".", 2, null)]
    [InlineData("999999999999999999999", 2, null)]
    public void ParseAmount_DigitsAndOneDecimalSign(string typed, int decimals, string? amount) =>
        Assert.Equal(
            amount is null ? null : decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture),
            AiCostSetting.ParseAmount(typed, decimals));

    // AC-13, AC-14: the ranges and their ends.
    [Fact]
    public void Ranges()
    {
        Assert.All(new[] { 0m, 0.01m, 10_000m }, b => Assert.True(AiCostSetting.IsBudget(b)));
        Assert.All(new[] { -0.01m, 0.001m, 10_000.01m }, b => Assert.False(AiCostSetting.IsBudget(b)));
        Assert.All(new[] { 0.0001m, 1000m }, p => Assert.True(AiPriceList.IsPrice(p)));
        Assert.All(new[] { 0m, -1m, 0.00001m, 1000.0001m }, p => Assert.False(AiPriceList.IsPrice(p)));
    }
}
