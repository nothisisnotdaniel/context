using System.Text;

namespace Context.Tests;

// 1136 AC-1, AC-7, AC-8, AC-9, AC-11: the file that hands a question to Verdict: its exact JSON and limits, and how it
// gets into the intake folder without touching anything else there.
public sealed class VerdictIntakeTests : IDisposable
{
    private const string Key = "ab12-42";
    private const string FileName = "context-ab12-42.json";

    private static readonly DateTime Now = new(2026, 10, 29, 9, 0, 0, DateTimeKind.Utc);
    private static readonly byte[] Bytes = Encoding.UTF8.GetBytes("{}");
    private static readonly DecisionOptions NoOptions = new([], false);

    private readonly string parent = Path.Combine(Path.GetTempPath(), "context-verdict-" + Guid.NewGuid().ToString("N"));
    private readonly string verdict;
    private readonly VerdictSent sent;

    public VerdictIntakeTests()
    {
        verdict = Path.Combine(parent, "Verdict");
        sent = new VerdictSent(Path.Combine(parent, "Context"));
        Directory.CreateDirectory(parent);
    }

    public void Dispose() => Directory.Delete(parent, recursive: true);

    // AC-7: exactly the five fields, options with title, pros and cons, texts on one clean line, links through the hook.
    [Fact]
    public void Build_ExactJson()
    {
        DecisionOptions options = new([new DecisionOption("Post\tgres", ["we\nknow it"], []), new DecisionOption("Größe \"x\"", [], ["a\u0007b"])], false);

        (VerdictFit fit, byte[]? bytes) = VerdictIntake.Build(
            " Which [[Secret]]\nbase? ", "Queue", Key, options, t => t.Replace("[[Secret]]", "[[private note]]", StringComparison.Ordinal));

        Assert.Equal(VerdictFit.Fits, fit);
        Assert.Equal(
            "{\"version\":1,\"question\":\"Which [[private note]] base?\",\"note\":\"Queue\",\"questionKey\":\"ab12-42\",\"options\":["
            + "{\"title\":\"Post    gres\",\"pros\":[\"we know it\"],\"cons\":[]},"
            + "{\"title\":\"Größe \\\"x\\\"\",\"pros\":[],\"cons\":[\"a\uFFFDb\"]}]}",
            Encoding.UTF8.GetString(bytes!));
    }

    // AC-8: at each limit it fits, one over it doesn't, and there are never bytes for a part.
    [Fact]
    public void Build_Limits()
    {
        Assert.Equal(VerdictFit.Fits, Fit(options: Many(10)));
        Assert.Equal(VerdictFit.TooManyOptions, Fit(options: Many(11)));
        Assert.Equal(VerdictFit.Cut, Fit(options: new DecisionOptions([], true)));
        Assert.Equal(VerdictFit.Fits, Fit(note: new string('n', 255)));
        Assert.Equal(VerdictFit.BadNote, Fit(note: new string('n', 256)));
        Assert.Equal(VerdictFit.BadNote, Fit(note: " "));
        Assert.Equal(VerdictFit.BlankQuestion, Fit(question: " \n "));
        Assert.Equal(VerdictFit.BlankOption, Fit(options: One(" ", [], [])));
        Assert.Equal(VerdictFit.BlankOption, Fit(options: One("x", [" "], [])));
        Assert.Equal(VerdictFit.Fits, Fit(options: One("x", [new string('p', 500)], [])));
        Assert.Equal(VerdictFit.PointTooLong, Fit(options: One("x", [], [new string('p', 501)])));
        Assert.Equal(VerdictFit.Fits, Fit(options: One("x", Enumerable.Repeat("p", 20).ToList(), [])));
        Assert.Equal(VerdictFit.TooManyPoints, Fit(options: One("x", [], Enumerable.Repeat("p", 21).ToList())));
        Assert.Equal(VerdictFit.BadKey, Fit(key: "../x"));
        Assert.Equal(VerdictFit.BadKey, Fit(key: new string('a', 57)));
        int around = VerdictIntake.Build("q", "n", Key, NoOptions, t => t).Bytes!.Length - 1;
        Assert.Equal(VerdictFit.Fits, Fit(question: new string('q', VerdictIntake.MaxBytes - around)));
        Assert.Equal(VerdictFit.TooLarge, Fit(question: new string('q', VerdictIntake.MaxBytes - around + 1)));

        static DecisionOptions Many(int count) => new(Enumerable.Range(0, count).Select(i => new DecisionOption("o" + i, [], [])).ToList(), false);
        static DecisionOptions One(string text, IReadOnlyList<string> pros, IReadOnlyList<string> cons) => new([new DecisionOption(text, pros, cons)], false);

        static VerdictFit Fit(string question = "q", string note = "n", string key = Key, DecisionOptions? options = null)
        {
            (VerdictFit fit, byte[]? bytes) = VerdictIntake.Build(question, note, key, options ?? NoOptions, t => t);
            Assert.Equal(fit == VerdictFit.Fits, bytes is not null);
            return fit;
        }
    }

    // AC-1, AC-9: one owner-only file with the bytes; everything else in the folders is as before, modes too.
    [Fact]
    public void Send_WritesOneFile_NothingElseChanges()
    {
        VerdictFiles.Make(verdict);
        File.WriteAllText(Path.Combine(verdict, "intake", "other.json"), "other");
        File.WriteAllText(Path.Combine(verdict, "intake", "context-ab12-43.tmp"), "tmp");
        File.WriteAllText(Path.Combine(verdict, "settings.json"), "mine");
        VerdictFiles.WriteStatus(verdict, "r1", "open", "ab12-7");
        SortedDictionary<string, string> before = Listing();

        Assert.Equal(VerdictSendKind.Sent, Send());

        string path = Path.Combine(verdict, "intake", FileName);
        Assert.Equal(Bytes, File.ReadAllBytes(path));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        }

        SortedDictionary<string, string> after = Listing();
        Assert.True(after.Remove(Path.Combine("intake", FileName)));
        Assert.Equal(before, after);
        VerdictSentQuestion recorded = Assert.Single(sent.Read());
        Assert.Equal((Key, Now), (recorded.Key, recorded.Sent));
        Assert.Empty(recorded.Known);
    }

    // AC-1, AC-6: no second file while the first waits, or while Verdict has the question or decided it.
    [Theory]
    [InlineData(null)]
    [InlineData("draft")]
    [InlineData("open")]
    [InlineData("decided")]
    [InlineData("superseded")]
    public void Send_AlreadyThere_Refused(string? state)
    {
        VerdictFiles.Make(verdict);
        if (state is null)
        {
            Assert.Equal(VerdictSendKind.Sent, Send());
        }
        else
        {
            VerdictFiles.WriteStatus(verdict, "r1", state);
        }

        SortedDictionary<string, string> before = Listing();

        Assert.Equal(VerdictSendKind.AlreadyThere, Send(Encoding.UTF8.GetBytes("second")));

        Assert.Equal(before, Listing());
    }

    // AC-5, AC-11: after an ending it can be sent again, and the record then knows the old request.
    [Theory]
    [InlineData("undecided")]
    [InlineData("withdrawn")]
    [InlineData("discarded")]
    public void Send_AfterEnding_KnowsOldRequest(string state)
    {
        VerdictFiles.Make(verdict);
        VerdictFiles.WriteStatus(verdict, "r1", state);

        Assert.Equal(VerdictSendKind.Sent, Send());

        Assert.Equal(["r1"], Assert.Single(sent.Read()).Known);
    }

    // AC-1: two sends at once leave one file.
    [Fact]
    public void Send_AtOnce_OneFile()
    {
        VerdictFiles.Make(verdict);
        VerdictSendKind[] results = new VerdictSendKind[8];

        Parallel.For(0, results.Length, i => results[i] = Send());

        Assert.Single(results, VerdictSendKind.Sent);
        Assert.Equal(results.Length - 1, results.Count(r => r == VerdictSendKind.AlreadyThere));
        Assert.Equal([FileName], VerdictFiles.Intake(verdict));
    }

    // AC-9: a .tmp left by a send that never ended is replaced; one still being written is left alone.
    [Fact]
    public void Send_LeftoverTemp()
    {
        VerdictFiles.Make(verdict);
        string temp = Path.Combine(verdict, "intake", "context-ab12-42.tmp");
        using (FileStream writing = PrivateFile.OpenNew(temp))
        {
            Assert.Equal(VerdictSendKind.AlreadyThere, Send());
            Assert.Equal(["context-ab12-42.tmp"], VerdictFiles.Intake(verdict));
        }

        File.Delete(sent.FilePath);

        Assert.Equal(VerdictSendKind.Sent, Send());

        Assert.Equal([FileName], VerdictFiles.Intake(verdict));
        Assert.Equal(Bytes, File.ReadAllBytes(Path.Combine(verdict, "intake", FileName)));
    }

    // AC-9: missing folders are not made, and nothing is recorded.
    [Fact]
    public void Send_FolderMissing_NotSetUp()
    {
        Assert.Equal(VerdictSendKind.NotSetUp, Send());
        Assert.False(Directory.Exists(verdict));

        VerdictFiles.Make(verdict);
        Directory.Delete(Path.Combine(verdict, "intake"));

        Assert.Equal(VerdictSendKind.NotSetUp, Send());
        Assert.False(Directory.Exists(Path.Combine(verdict, "intake")));
        Assert.False(File.Exists(sent.FilePath));
    }

    // AC-9: a linked folder, or one open to group or others, takes nothing and keeps its mode.
    [Theory]
    [InlineData("")]
    [InlineData("intake")]
    public void Send_UnsafeFolder_Refused(string inside)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        VerdictFiles.Make(verdict);
        string folder = Path.TrimEndingDirectorySeparator(Path.Combine(verdict, inside));
        File.SetUnixFileMode(folder, VerdictFiles.OwnerOnly | UnixFileMode.GroupRead);
        Assert.Equal(VerdictSendKind.UnsafeFolder, Send());
        Assert.Equal(VerdictFiles.OwnerOnly | UnixFileMode.GroupRead, File.GetUnixFileMode(folder));

        File.SetUnixFileMode(folder, VerdictFiles.OwnerOnly);
        string moved = Path.Combine(parent, "moved");
        Directory.Move(folder, moved);
        Directory.CreateSymbolicLink(folder, moved);

        Assert.Equal(VerdictSendKind.UnsafeFolder, Send());

        Assert.Empty(VerdictFiles.Intake(verdict));
        Assert.False(File.Exists(sent.FilePath));
    }

    // AC-11: a broken record refuses the send and stays as it is.
    [Fact]
    public void Send_RecordUnreadable_Refused()
    {
        VerdictFiles.Make(verdict);
        Directory.CreateDirectory(Path.GetDirectoryName(sent.FilePath)!);
        File.WriteAllText(sent.FilePath, "broken");

        Assert.Equal(VerdictSendKind.RecordUnreadable, Send());

        Assert.Equal("broken", File.ReadAllText(sent.FilePath));
        Assert.Empty(VerdictFiles.Intake(verdict));
    }

    // AC-9, AC-11: when the file can't be written the question doesn't count as sent.
    [Fact]
    public void Send_WriteFails_RecordPutBack()
    {
        VerdictFiles.Make(verdict);
        VerdictSentQuestion other = new("ab12-7", Now, []);
        sent.Save([other]);
        Directory.CreateDirectory(Path.Combine(verdict, "intake", "context-ab12-42.tmp"));

        Assert.Equal(VerdictSendKind.WriteFailed, Send());

        Assert.Equal(["ab12-7"], sent.Read().Select(q => q.Key));
        Assert.Equal(["context-ab12-42.tmp"], VerdictFiles.Intake(verdict));
    }

    private VerdictSendKind Send(byte[]? bytes = null) => VerdictIntake.SendToVerdict(verdict, sent, Key, bytes ?? Bytes, Now);

    // Every file and folder under Verdict's, with its bytes and mode.
    private SortedDictionary<string, string> Listing()
    {
        SortedDictionary<string, string> found = new(StringComparer.Ordinal);
        foreach (string path in Directory.GetFileSystemEntries(verdict, "*", SearchOption.AllDirectories).Append(verdict))
        {
            string text = Directory.Exists(path) ? "folder" : Convert.ToHexString(File.ReadAllBytes(path));
            found[Path.GetRelativePath(verdict, path)] = OperatingSystem.IsWindows() ? text : File.GetUnixFileMode(path) + " " + text;
        }

        return found;
    }
}
