using System.Text.Json;

namespace Context.Tests;

// 1138 AC-7, AC-14, AC-15: the strict reads of Verdict's decision files, peers.json and settings.json, from a fake
// folder in the test's own temp folder.
public sealed class VerdictDecisionTests : IDisposable
{
    private static readonly DateTimeOffset Now = VerdictFiles.AfterDecisions;

    private readonly string verdict = Directory.CreateTempSubdirectory("context-verdict-").FullName;

    public VerdictDecisionTests() => VerdictFiles.Make(verdict);

    public void Dispose() => Directory.Delete(verdict, recursive: true);

    private string Folder => VerdictFiles.Decisions(verdict);

    [Fact]
    public void Read_Decision_AllFields_UnknownFieldsIgnored_NothingWritten()
    {
        Dictionary<string, object?> file = VerdictFiles.Decision(
            "Zk3x_9aQ", round: 2, supersedes: "Old-1", deciders: ["ana", "ben", "cem"],
            verdicts: [VerdictFiles.Given("ana", "a", "cheap"), VerdictFiles.Given("ben", "b")]);
        file["later"] = new { x = 1 };
        VerdictFiles.WriteDecision(verdict, file);
        File.WriteAllText(Path.Combine(Folder, "half.tmp"), "{");
        string[] before = VerdictFiles.Snapshot(verdict);

        VerdictDecisionFiles read = VerdictDecision.ReadAll(verdict, Now);

        VerdictDecision decision = Assert.Single(read.Decisions);
        Assert.Empty(read.Refused);
        Assert.Equal(("Zk3x_9aQ", 2, "Which one?", "Red", "ab12-42", "Old-1"),
            (decision.Request, decision.Round, decision.Question, decision.Answer, decision.Key, decision.Supersedes));
        Assert.Equal([("ana", "Red", "cheap"), ("ben", "Blue", null), ("cem", null, null)],
            decision.Deciders.Select(d => (d.Id, d.Option, d.Reason)));
        Assert.Equal(new DateTimeOffset(2026, 12, 30, 10, 0, 0, TimeSpan.Zero), decision.DecidedAt);
        Assert.Equal(before, VerdictFiles.Snapshot(verdict));
    }

    [Fact]
    public void Read_NoFolder_Empty_CreatesNothing()
    {
        string missing = Path.Combine(verdict, "none");

        VerdictDecisionFiles read = VerdictDecision.ReadAll(missing, Now);

        Assert.Empty(read.Decisions);
        Assert.Empty(read.Refused);
        Assert.False(Directory.Exists(missing));
    }

    // Each broken field alone makes the file unusable; the one next to it is still read.
    [Theory]
    [InlineData("version", 2, nameof(VerdictRefusal.OtherVersion))]
    [InlineData("version", "1", nameof(VerdictRefusal.Damaged))]
    [InlineData("question", " ", nameof(VerdictRefusal.Damaged))]
    [InlineData("question", null, nameof(VerdictRefusal.Damaged))]
    [InlineData("question", "\u200D", nameof(VerdictRefusal.Damaged))]
    [InlineData("decidedOption", "z", nameof(VerdictRefusal.Damaged))]
    [InlineData("decidedAt", "yesterday", nameof(VerdictRefusal.Damaged))]
    [InlineData("rule", "dice", nameof(VerdictRefusal.Damaged))]
    [InlineData("round", 0, nameof(VerdictRefusal.Damaged))]
    [InlineData("supersedes", "a", nameof(VerdictRefusal.Damaged))]
    [InlineData("id", "Other", nameof(VerdictRefusal.WrongName))]
    [InlineData("round", 2, nameof(VerdictRefusal.WrongName))]
    public void Read_BrokenField_Refused(string field, object? value, string reason)
    {
        Dictionary<string, object?> file = VerdictFiles.Decision("Bad");
        file[field] = value;
        File.WriteAllBytes(Path.Combine(Folder, "Bad.json"), JsonSerializer.SerializeToUtf8Bytes(file));
        VerdictFiles.WriteDecision(verdict, VerdictFiles.Decision("Good"));

        AssertRefused(Enum.Parse<VerdictRefusal>(reason), "Good");
    }

    // An answer of which nothing would be left to write.
    [Fact]
    public void Read_InvisibleAnswer_Refused()
    {
        VerdictFiles.WriteDecision(verdict, VerdictFiles.Decision("Bad", answer: "\u200D"));

        AssertRefused(VerdictRefusal.Damaged);
    }

    // One dated far ahead would count as the newest of its question for good; clocks may differ by a day.
    [Fact]
    public void Read_DatedInTheFuture_Refused()
    {
        VerdictFiles.WriteDecision(verdict, VerdictFiles.Decision("Ahead", at: "2027-01-01T12:00:00Z"));
        VerdictFiles.WriteDecision(verdict, VerdictFiles.Decision("Bad", at: "2027-01-01T12:00:01Z"));

        AssertRefused(VerdictRefusal.Future, "Ahead");
    }

    [Theory]
    [InlineData("a b", false)]
    [InlineData("", false)]
    [InlineData("a/b", false)]
    [InlineData("ä", false)]
    [InlineData("a::b.c_-9", true)]
    public void Ids_OnlyVerdictsCharacters(string id, bool valid)
    {
        Assert.Equal(valid, VerdictDecision.IsRequest(id));
        Dictionary<string, object?> named = VerdictFiles.Decision(id);
        Dictionary<string, object?> replaces = VerdictFiles.Decision("A", supersedes: id);

        Assert.Equal(valid, VerdictDecision.Parse(JsonSerializer.SerializeToUtf8Bytes(named), id).Decision is not null);
        Assert.Equal(valid, VerdictDecision.Parse(JsonSerializer.SerializeToUtf8Bytes(replaces), "A").Decision is not null);
    }

    [Fact]
    public void Ids_AtMost100Characters()
    {
        string longest = new('a', 100);
        Assert.NotNull(VerdictDecision.Parse(
            JsonSerializer.SerializeToUtf8Bytes(VerdictFiles.Decision(longest, supersedes: longest)), longest).Decision);
        Assert.Null(VerdictDecision.Parse(JsonSerializer.SerializeToUtf8Bytes(VerdictFiles.Decision(longest + "a")), longest + "a").Decision);
        Assert.Null(VerdictDecision.Parse(
            JsonSerializer.SerializeToUtf8Bytes(VerdictFiles.Decision("A", supersedes: longest + "a")), "A").Decision);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("[]")]
    [InlineData("{\"version\":1,\"version\":1}")]
    public void Read_NotTheShape_Refused(string text)
    {
        File.WriteAllText(Path.Combine(Folder, "Bad.json"), text);

        AssertRefused(VerdictRefusal.Damaged);
    }

    // AC-7, AC-14: a folder, a link and (not on Windows) a FIFO with a decision's name are refused, not followed.
    [Fact]
    public void Read_NotARegularFile_Refused()
    {
        Directory.CreateDirectory(Path.Combine(Folder, "folder.json"));
        int count = 1;
        if (!OperatingSystem.IsWindows())
        {
            string outside = Path.Combine(verdict, "Link.json");
            File.WriteAllBytes(outside, JsonSerializer.SerializeToUtf8Bytes(VerdictFiles.Decision("Link")));
            File.CreateSymbolicLink(Path.Combine(Folder, "Link.json"), outside);
            SpecialFiles.MakeFifo(Path.Combine(Folder, "Pipe.json"));
            count = 3;
        }

        AssertRefused(VerdictRefusal.NotAFile, count);
    }

    [Fact]
    public void Read_LinkedFolder_RefusedAsAWhole()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        VerdictFiles.WriteDecision(verdict, VerdictFiles.Decision("A"));
        string moved = Path.Combine(verdict, "moved");
        Directory.Move(Folder, moved);
        Directory.CreateSymbolicLink(Folder, moved);

        AssertRefused(VerdictRefusal.LinkedFolder);
    }

    [Fact]
    public void Read_OneMebibyte_Read_OneByteMore_Refused()
    {
        string path = VerdictFiles.WriteDecision(verdict, VerdictFiles.Decision("A"));
        byte[] bytes = File.ReadAllBytes(path);
        File.WriteAllBytes(path, [.. bytes, .. Enumerable.Repeat((byte)' ', VerdictDecision.MaxBytes - bytes.Length)]);
        Assert.Single(VerdictDecision.ReadAll(verdict, Now).Decisions);

        File.AppendAllText(path, " ");

        AssertRefused(VerdictRefusal.TooLarge);
    }

    // The files written last are read; the older ones are only counted.
    [Fact]
    public void Read_AtMost1000NewestFiles()
    {
        DateTime newest = new(2026, 12, 30, 0, 0, 0, DateTimeKind.Utc);
        for (int i = 0; i <= VerdictDecision.MaxFiles; i++)
        {
            string path = VerdictFiles.WriteDecision(verdict, VerdictFiles.Decision("R" + i));
            File.SetLastWriteTimeUtc(path, newest.AddMinutes(-i));
        }

        VerdictDecisionFiles read = VerdictDecision.ReadAll(verdict, Now);

        Assert.Equal(VerdictDecision.MaxFiles, read.Decisions.Count);
        Assert.DoesNotContain(read.Decisions, d => d.Request == "R" + VerdictDecision.MaxFiles);
        Assert.Equal(1, Assert.Single(read.Refused, r => r.Key == VerdictRefusal.TooMany).Value);
    }

    [Fact]
    public void Read_AtMost32MebibytesTogether()
    {
        for (int i = 0; i < 33; i++)
        {
            string path = VerdictFiles.WriteDecision(verdict, VerdictFiles.Decision("R" + i));
            File.AppendAllText(path, new string(' ', VerdictDecision.MaxBytes - (int)new FileInfo(path).Length));
        }

        VerdictDecisionFiles read = VerdictDecision.ReadAll(verdict, Now);

        Assert.Equal(32, read.Decisions.Count);
        Assert.Equal([(VerdictRefusal.TooMany, 1)], read.Refused.Select(r => (r.Key, r.Value)));
    }

    // AC-15: a peer's name comes from a valid card, also in the older file version.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void Names_FromPeers(int version)
    {
        (string id, string card) = VerdictFiles.Card("Ana @[x]", 1);
        (string other, string broken) = VerdictFiles.Card("Ben", 2);
        broken = broken[..^1] + (broken[^1] == 'A' ? 'Q' : 'A');
        if (version == 2)
        {
            VerdictFiles.WritePeers(verdict, card, broken);
        }
        else
        {
            File.WriteAllText(Path.Combine(verdict, "peers.json"), JsonSerializer.Serialize(new { version = 1, peers = new[] { card, broken } }));
        }

        VerdictNames names = VerdictNames.Read(verdict);

        Assert.Equal("Ana ＠(x)", names.Of(id, "me", true));
        Assert.Equal($"{other[..4]}..{other[^4..]}", names.Of(other, "me", true));
    }

    // AC-15: the asker's own name counts only in a decision that was asked in Context; an id of 9 characters stays whole.
    [Fact]
    public void Names_OwnName_OnlyFromContext_ShortIds()
    {
        VerdictFiles.WriteSettings(verdict, "Daniel");
        VerdictNames names = VerdictNames.Read(verdict);

        Assert.Equal("Daniel", names.Of("me", "me", true));
        Assert.Equal("me", names.Of("me", "me", false));
        Assert.Equal("ben", names.Of("ben", "me", true));
        Assert.Equal("123456789", names.Of("123456789", "me", true));
        Assert.Equal("1234..7890", names.Of("1234567890", "me", true));
    }

    // A file that names a peer as its asker doesn't give that peer the user's own name.
    [Fact]
    public void Names_PeerBeforeOwnName()
    {
        (string id, string card) = VerdictFiles.Card("Ana", 1);
        VerdictFiles.WritePeers(verdict, card);
        VerdictFiles.WriteSettings(verdict, "Daniel");

        Assert.Equal("Ana", VerdictNames.Read(verdict).Of(id, id, true));
    }

    // AC-15: each name file missing, broken, a link, a FIFO or one byte too large gives the short id.
    [Theory]
    [InlineData("missing")]
    [InlineData("broken")]
    [InlineData("large")]
    [InlineData("link")]
    [InlineData("fifo")]
    public void Names_UnusableFiles_ShortId(string kind)
    {
        if (OperatingSystem.IsWindows() && (kind is "link" or "fifo"))
        {
            return;
        }

        (string id, string card) = VerdictFiles.Card("Ana", 1);
        VerdictFiles.WritePeers(verdict, card);
        VerdictFiles.WriteSettings(verdict, "Daniel");
        VerdictNames usable = VerdictNames.Read(verdict);
        Assert.Equal(("Ana", "Daniel"), (usable.Of(id, "me", true), usable.Of("me", "me", true)));

        Spoil("peers.json", VerdictNames.MaxPeersBytes);
        Spoil("settings.json", VerdictNames.MaxSettingsBytes);
        VerdictNames names = VerdictNames.Read(verdict);

        Assert.Equal((id[..4] + ".." + id[^4..], "me"), (names.Of(id, "me", true), names.Of("me", "me", true)));

        void Spoil(string name, int max)
        {
            string path = Path.Combine(verdict, name);
            string text = File.ReadAllText(path);
            File.Delete(path);
            switch (kind)
            {
                case "broken":
                    File.WriteAllText(path, text[..^1]);
                    break;
                case "large":
                    File.WriteAllText(path, text.PadRight(max + 1));
                    break;
                case "link":
                    File.WriteAllText(path + ".real", text);
                    File.CreateSymbolicLink(path, path + ".real");
                    break;
                case "fifo":
                    SpecialFiles.MakeFifo(path);
                    break;
            }
        }
    }

    private void AssertRefused(VerdictRefusal reason, params string[] read) => AssertRefused(reason, 1, read);

    private void AssertRefused(VerdictRefusal reason, int count, params string[] read)
    {
        string[] before = OperatingSystem.IsWindows() ? [] : Directory.GetFileSystemEntries(Folder).Order().ToArray();

        VerdictDecisionFiles files = VerdictDecision.ReadAll(verdict, Now);

        Assert.Equal([(reason, count)], files.Refused.Select(r => (r.Key, r.Value)));
        Assert.Equal(read, files.Decisions.Select(d => d.Request));
        Assert.Equal(before, OperatingSystem.IsWindows() ? [] : Directory.GetFileSystemEntries(Folder).Order().ToArray());
    }
}
