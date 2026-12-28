using System.Text;

namespace Context.Tests;

// 1070: the one-time change of "# <date>" meeting headings to title and date, with the links to them.
public sealed class MeetingHeadingsTests : IDisposable
{
    private const string Date = "2026-12-01";
    private const string A = "Meetings/A/" + Date;
    private const string B = "Meetings/B/" + Date;

    private static readonly DateTime Now = new(2026, 12, 27, 9, 0, 0, DateTimeKind.Utc);

    private readonly string root = Path.Combine(Path.GetTempPath(), "context-meeting-headings-" + Guid.NewGuid().ToString("N"));
    private readonly NoteStore store;
    private readonly NoteHistory history;

    public MeetingHeadingsTests()
    {
        Directory.CreateDirectory(root);
        store = new NoteStore(root);
        history = new NoteHistory(store, () => Now);
    }

    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private string PathOf(string name) => Path.Combine([root, .. (name + ".md").Split('/')]);

    private void Write(string name, string text) => WriteBytes(name, Encoding.UTF8.GetBytes(text));

    // Writes a note and the pages above it, which a subpage needs.
    private void WriteBytes(string name, byte[] bytes)
    {
        for (int slash = name.IndexOf('/'); slash >= 0; slash = name.IndexOf('/', slash + 1))
        {
            string parent = PathOf(name[..slash]);
            if (!File.Exists(parent))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(parent)!);
                File.WriteAllText(parent, "# Page\n");
            }
        }

        Directory.CreateDirectory(Path.GetDirectoryName(PathOf(name))!);
        File.WriteAllBytes(PathOf(name), bytes);
    }

    private string Read(string name) => Encoding.UTF8.GetString(File.ReadAllBytes(PathOf(name)));

    private MeetingHeadingsReport Run(Action<string>? beforeSave = null) =>
        MeetingHeadings.ChangeHeadings(store, MeetingHeadings.Scan(store).Notes, history, beforeSave);

    // AC-2, AC-5, AC-7: the heading line changes, every other byte stays.
    [Theory]
    [InlineData("# 2026-12-01\n\nText\n", "# A 2026-12-01\n\nText\n")]
    [InlineData("# 2026-12-01", "# A 2026-12-01")]
    [InlineData("\uFEFF# 2026-12-01\r\n\r\nText", "\uFEFF# A 2026-12-01\r\n\r\nText")]
    [InlineData("\n\n# 2026-12-01\n", "\n\n# A 2026-12-01\n")]
    [InlineData("status:: open\n# 2026-12-01\n", "status:: open\n# A 2026-12-01\n")]
    [InlineData("```\n# x\n```\n# 2026-12-01\n", "```\n# x\n```\n# A 2026-12-01\n")]
    [InlineData("#meeting\n# 2026-12-01\n", "#meeting\n# A 2026-12-01\n")]
    [InlineData("# 2026-12-01\r\none\ntwo\nthree\n", "# A 2026-12-01\r\none\ntwo\nthree\n")]
    [InlineData("# 2026-12-01\none\r\ntwo\r\nthree", "# A 2026-12-01\none\r\ntwo\r\nthree")]
    public void ChangeHeadings_DateHeading_OnlyThatLineChanges(string before, string after)
    {
        Write(A, before);

        MeetingHeadingsReport report = Run();

        Assert.Equal(1, report.Notes);
        Assert.Empty(report.Skipped);
        Assert.Equal(after, Read(A));
        NoteInfo note = store.List().Single(n => n.Name == A);
        NoteVersion version = Assert.Single(history.Versions(note));
        Assert.True(history.TryRead(note, version.Id, out byte[]? kept));
        Assert.Equal(Encoding.UTF8.GetBytes(before), kept);
    }

    // AC-2, AC-5: everything else stays byte for byte.
    [Theory]
    [InlineData(A, "# 2026-12-02\n")]
    [InlineData(A, "## 2026-12-01\n")]
    [InlineData(A, "# 2026-12-01 x\n")]
    [InlineData(A, "# 2026-12-01 \n")]
    [InlineData(A, "#  2026-12-01\n")]
    [InlineData(A, " # 2026-12-01\n")]
    [InlineData(A, "# Other\n# 2026-12-01\n")]
    [InlineData(A, "## Other\n# 2026-12-01\n")]
    [InlineData(A, "```\n# 2026-12-01\n```\n")]
    [InlineData(A, "# A 2026-12-01\n")]
    [InlineData(A, "no heading\n")]
    [InlineData("2026-12-01", "# 2026-12-01\n")]
    [InlineData("2026-12-01 Plan", "# 2026-12-01\n")]
    [InlineData("Projects/A/2026-12-01", "# 2026-12-01\n")]
    public void Scan_OtherHeadings_NotFound(string name, string text)
    {
        Write(name, text);

        Assert.Empty(MeetingHeadings.Scan(store).Notes);
        Assert.Equal(0, Run().Notes);
        Assert.Equal(text, Read(name));
    }

    // AC-3, AC-6: only the heading part of a link that names the changed heading is replaced.
    [Theory]
    [InlineData("[[Meetings/A/2026-12-01#2026-12-01]]", "[[Meetings/A/2026-12-01#A 2026-12-01]]")]
    [InlineData("[[meetings/a/2026-12-01.md# 2026-12-01 ]]", "[[meetings/a/2026-12-01.md# A 2026-12-01 ]]")]
    [InlineData("[[Meetings/A/2026-12-01#2026-12-01|alias]]", "[[Meetings/A/2026-12-01#A 2026-12-01|alias]]")]
    [InlineData("[[Meetings/A/2026-12-01#2026-12-01 | 2026-12-01]]", "[[Meetings/A/2026-12-01#A 2026-12-01 | 2026-12-01]]")]
    [InlineData("[[Meetings/A/2026-12-01]]", null)]
    [InlineData("[[Meetings/A/2026-12-01#Notes]]", null)]
    [InlineData("[[Meetings/A/2026-12-01#2026-12-02]]", null)]
    [InlineData("[[#2026-12-01]]", null)]
    [InlineData("[[Gone#2026-12-01]]", null)]
    [InlineData("`[[Meetings/A/2026-12-01#2026-12-01]]`", null)]
    [InlineData("```\n[[Meetings/A/2026-12-01#2026-12-01]]\n```", null)]
    public void ChangeHeadings_LinksInOtherNotes(string before, string? after)
    {
        Write(A, "# 2026-12-01\n");
        Write("Other", "\uFEFFSee\r\n" + before + "\n[[Other]].\r\n\nend");

        MeetingHeadingsScan scan = MeetingHeadings.Scan(store);
        MeetingHeadingsReport report = Run();

        Assert.Equal(after is null ? 0 : 1, scan.LinkNotes);
        Assert.Equal(after is null ? 0 : 1, report.LinkNotes);
        Assert.Equal("\uFEFFSee\r\n" + (after ?? before) + "\n[[Other]].\r\n\nend", Read("Other"));
        Assert.Equal("# A 2026-12-01\n", Read(A));
    }

    // AC-6, AC-8: a note's links to itself are saved with its heading, in one save.
    [Fact]
    public void ChangeHeadings_SelfLinks_OneSave()
    {
        Write(A, "# 2026-12-01\n\n[[#2026-12-01]] [[Meetings/A/2026-12-01#2026-12-01]] [[#Notes]]\n");
        List<string> saves = [];

        MeetingHeadingsReport report = Run(saves.Add);

        Assert.Equal("# A 2026-12-01\n\n[[#A 2026-12-01]] [[Meetings/A/2026-12-01#A 2026-12-01]] [[#Notes]]\n", Read(A));
        Assert.Equal([A], saves);
        Assert.Equal(1, report.LinkNotes);
    }

    // AC-6: with a second heading equal to the date, a link changes only when it jumps to the changed heading today.
    [Theory]
    [InlineData("# 2026-12-01\n\n## 2026-12-01\n", false)]
    [InlineData("# 2026-12-01\n\n### **2026-12-01** ###\n", false)]
    [InlineData("# 2026-12-01\n\n2026-12-01\n---\n", false)]
    [InlineData("\n# 2026-12-01\n\n## 2026-12-01\n", true)]
    [InlineData("status:: open\n# 2026-12-01\n\n## 2026-12-01\n", true)]
    [InlineData("status:: open\n2026-12-01\n===\n\n# 2026-12-01\n", false)]
    [InlineData("2026-12-01\n===\n\n# 2026-12-01\n", false)]
    [InlineData("Text\n2026-12-01\n===\n\n# 2026-12-01\n", true)]
    [InlineData("# 2026-12-01\n\n```\n## 2026-12-01\n```\n", true)]
    [InlineData("# 2026-12-01\n\n2026-12-01\n\n---\n", true)]
    public void ChangeHeadings_SecondDateHeading(string text, bool follows)
    {
        Write(A, text);
        Write("Other", "[[Meetings/A/2026-12-01#2026-12-01]]\n");

        MeetingHeadingsReport report = Run();

        Assert.Equal(1, report.Notes);
        Assert.Equal(follows ? "[[Meetings/A/2026-12-01#A 2026-12-01]]\n" : "[[Meetings/A/2026-12-01#2026-12-01]]\n", Read("Other"));
    }

    // AC-7: a title with [, ] and # is written escaped in the link and as it is in the heading.
    [Fact]
    public void ChangeHeadings_TitleWithBracketsAndHash()
    {
        string name = "Meetings/Plan [x] #1/" + Date;
        Write(name, "# 2026-12-01\n\n[[#2026-12-01]]\n");

        MeetingHeadingsReport report = Run();

        Assert.Empty(report.Skipped);
        Assert.Equal("# Plan [x] #1 2026-12-01\n\n[[#Plan \\[x\\] #1 2026-12-01]]\n", Read(name));
        Assert.Equal(["#Plan [x] #1 2026-12-01"], NoteLinkParser.Parse(Read(name)));
    }

    // AC-7: bytes that are invalid in the note's encoding would change with a save, so the note is skipped and named.
    [Fact]
    public void ChangeHeadings_InvalidBytes_SkippedAndNamed()
    {
        byte[] bad = [.. Encoding.UTF8.GetBytes("# 2026-12-01\n"), 0xFF, (byte)'\n'];
        WriteBytes(A, bad);
        Write(B, "# 2026-12-01\n");
        byte[] badLink = [.. Encoding.UTF8.GetBytes("[[Meetings/B/2026-12-01#2026-12-01]]\n"), 0xFF];
        WriteBytes("Other", badLink);
        Write("Third", "[[Meetings/A/2026-12-01#2026-12-01]]\n");

        MeetingHeadingsReport report = Run();

        Assert.Equal(0, report.Notes);
        Assert.Equal([A, "Other"], report.Skipped.Order(StringComparer.Ordinal));
        Assert.Equal(bad, File.ReadAllBytes(PathOf(A)));
        Assert.Equal(badLink, File.ReadAllBytes(PathOf("Other")));
        Assert.Equal("[[Meetings/A/2026-12-01#2026-12-01]]\n", Read("Third"));
        Assert.Equal("# 2026-12-01\n", Read(B));
    }

    // AC-7: a UTF-16 note keeps its encoding and byte order mark.
    [Fact]
    public void ChangeHeadings_Utf16_KeepsEncoding()
    {
        WriteBytes(A, [.. Encoding.Unicode.Preamble, .. Encoding.Unicode.GetBytes("# 2026-12-01\r\nü\n")]);

        Assert.Equal(1, Run().Notes);

        Assert.Equal([.. Encoding.Unicode.Preamble, .. Encoding.Unicode.GetBytes("# A 2026-12-01\r\nü\n")], File.ReadAllBytes(PathOf(A)));
    }

    // AC-8: links in other notes are saved before every heading.
    [Fact]
    public void ChangeHeadings_LinksBeforeHeadings()
    {
        Write(A, "# 2026-12-01\n\n[[Meetings/B/2026-12-01#2026-12-01]]\n");
        Write(B, "# 2026-12-01\n\n[[Meetings/A/2026-12-01#2026-12-01]]\n");
        Write("Other", "[[Meetings/A/2026-12-01#2026-12-01]] [[Meetings/B/2026-12-01#2026-12-01]]\n");
        List<string> saves = [];

        MeetingHeadingsReport report = Run(name =>
        {
            saves.Add(name);
            if (saves.Count <= 3)
            {
                Assert.StartsWith("# 2026-12-01\n", Read(A), StringComparison.Ordinal);
                Assert.StartsWith("# 2026-12-01\n", Read(B), StringComparison.Ordinal);
            }
        });

        Assert.Equal([A, B, "Other"], saves.Take(3).Order(StringComparer.Ordinal));
        Assert.Equal([A, B], saves.Skip(3).Order(StringComparer.Ordinal));
        Assert.Empty(report.Skipped);
        Assert.Equal(2, report.Notes);
        Assert.Equal(3, report.LinkNotes);
        Assert.Equal("# A 2026-12-01\n\n[[Meetings/B/2026-12-01#B 2026-12-01]]\n", Read(A));
        Assert.Equal("# B 2026-12-01\n\n[[Meetings/A/2026-12-01#A 2026-12-01]]\n", Read(B));
        Assert.Equal("[[Meetings/A/2026-12-01#A 2026-12-01]] [[Meetings/B/2026-12-01#B 2026-12-01]]\n", Read("Other"));
    }

    // AC-8: a linking note that fails (changed on disk, or a throw) is named, its note keeps the old heading, the rest
    // changes; a later run finishes it.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ChangeHeadings_LinkSaveFails_HeadingStays_LaterRunFinishes(bool changedOnDisk)
    {
        Write(A, "# 2026-12-01\n");
        Write(B, "# 2026-12-01\n");
        Write("Other", "[[Meetings/A/2026-12-01#2026-12-01]]\n");

        MeetingHeadingsReport report = Run(name =>
        {
            if (name != "Other")
            {
                return;
            }

            if (!changedOnDisk)
            {
                throw new NoteHistoryException();
            }

            File.AppendAllText(PathOf(name), "more\n");
        });

        Assert.Equal(["Other"], report.Skipped);
        Assert.Equal(1, report.Notes);
        Assert.Equal(0, report.LinkNotes);
        Assert.Equal("# 2026-12-01\n", Read(A));
        Assert.Equal("# B 2026-12-01\n", Read(B));
        Assert.StartsWith("[[Meetings/A/2026-12-01#2026-12-01]]\n", Read("Other"), StringComparison.Ordinal);

        Assert.Equal([A], MeetingHeadings.Scan(store).Notes);
        Assert.Empty(Run().Skipped);
        Assert.Equal("# A 2026-12-01\n", Read(A));
        Assert.StartsWith("[[Meetings/A/2026-12-01#A 2026-12-01]]\n", Read("Other"), StringComparison.Ordinal);
    }

    // AC-8: a new link that would not read back (backticks open a code span) blocks its note only; the linking note's
    // other link is still updated.
    [Fact]
    public void ChangeHeadings_BacktickTitle_NamedAndLeft()
    {
        string name = "Meetings/`x` y/" + Date;
        Write(name, "# 2026-12-01\n\n[[#2026-12-01]]\n");
        Write(A, "# 2026-12-01\n");
        Write(B, "# 2026-12-01\n\n[[Meetings/A/2026-12-01#2026-12-01]]\n");

        MeetingHeadingsReport report = Run();

        Assert.Equal([name], report.Skipped);
        Assert.Equal(2, report.Notes);
        Assert.Equal("# 2026-12-01\n\n[[#2026-12-01]]\n", Read(name));
        Assert.Equal("# B 2026-12-01\n\n[[Meetings/A/2026-12-01#A 2026-12-01]]\n", Read(B));
        Assert.Equal([name], MeetingHeadings.Scan(store).Notes);
    }

    // AC-9: unreadable and failing notes are all named, sealed notes stay as they are, nothing throws.
    [Fact]
    public void ChangeHeadings_ManyFailures_AllNamed_SealedUntouched()
    {
        string[] failing = Enumerable.Range(1, 5).Select(i => $"Meetings/F{i}/{Date}").ToArray();
        foreach (string name in failing)
        {
            Write(name, "# 2026-12-01\n");
        }

        Write(A, "# 2026-12-01\n");
        WriteBytes("Big", new byte[NoteStore.MaxEditBytes + 1]);
        byte[] sealedBytes = Encoding.UTF8.GetBytes("[[Meetings/A/2026-12-01#2026-12-01]]");
        File.WriteAllBytes(Path.Combine(root, "Secret.ctxs"), sealedBytes);

        Assert.Equal(["Big"], MeetingHeadings.Scan(store).Unreadable);
        MeetingHeadingsReport report = Run(name =>
        {
            if (failing.Contains(name))
            {
                throw new IOException("no");
            }
        });

        Assert.Equal(1, report.Notes);
        Assert.Equal(["Big", .. failing], report.Skipped.Order(StringComparer.Ordinal));
        Assert.Equal("# A 2026-12-01\n", Read(A));
        Assert.Equal(sealedBytes, File.ReadAllBytes(Path.Combine(root, "Secret.ctxs")));
    }

    // AC-4: a second run finds nothing.
    [Fact]
    public void ChangeHeadings_Twice_SecondFindsNothing()
    {
        Write(A, "# 2026-12-01\n\n[[#2026-12-01]]\n");
        Run();

        MeetingHeadingsScan scan = MeetingHeadings.Scan(store);

        Assert.Empty(scan.Notes);
        Assert.Equal(0, scan.LinkNotes);
        Assert.Empty(scan.Unreadable);
    }

    // AC-12: only scanned notes change, judged by their current text; a deleted one is not named.
    [Fact]
    public void ChangeHeadings_ChangedSinceTheScan()
    {
        Write(A, "# 2026-12-01\n");
        Write(B, "# 2026-12-01\n");
        Write("Meetings/C/" + Date, "# 2026-12-01\n");
        IReadOnlyList<string> scanned = MeetingHeadings.Scan(store).Notes;
        Write(A, "# My heading\n");
        File.Delete(PathOf(B));
        Write("Meetings/New/" + Date, "# 2026-12-01\n");

        MeetingHeadingsReport report = MeetingHeadings.ChangeHeadings(store, scanned, history);

        Assert.Equal(1, report.Notes);
        Assert.Empty(report.Skipped);
        Assert.Equal("# My heading\n", Read(A));
        Assert.False(File.Exists(PathOf(B)));
        Assert.Equal("# 2026-12-01\n", Read("Meetings/New/" + Date));
        Assert.Equal("# C 2026-12-01\n", Read("Meetings/C/" + Date));
    }
}
