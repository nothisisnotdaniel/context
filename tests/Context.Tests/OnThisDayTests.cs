namespace Context.Tests;

// 1005: On this day in Core. NameDate and Ago are pure functions over fixed dates (no clock); Find runs over real files
// in this test's own temp folder and writes nothing.
public sealed class OnThisDayTests : IDisposable
{
    private static readonly DateOnly Today = new(2026, 10, 29);

    private readonly string parent;
    private readonly string root;

    public OnThisDayTests()
    {
        parent = Path.Combine(Path.GetTempPath(), "context-onthisday-" + Guid.NewGuid().ToString("N"));
        root = Path.Combine(parent, "Context");
        Directory.CreateDirectory(root);
    }

    public void Dispose()
    {
        if (Directory.Exists(parent))
        {
            Directory.Delete(parent, recursive: true);
        }
    }

    private void Write(string relative, string text)
    {
        string path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private static DateOnly Day(string text) => DateOnly.ParseExact(text, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    // Every file's bytes and last-write time, and its mode off Windows.
    private SortedDictionary<string, string> Files()
    {
        SortedDictionary<string, string> files = FileSnapshot.Take(root);
        if (!OperatingSystem.IsWindows())
        {
            foreach (string path in Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories))
            {
                files["mode:" + Path.GetRelativePath(root, path).Replace('\\', '/')] = File.GetUnixFileMode(path).ToString();
            }
        }

        return files;
    }

    // AC-1: the same day 1, 3 and 6 months ago and in each earlier year.
    [Theory]
    [InlineData("2026-10-29", "2026-09-29", "Months", 1)]
    [InlineData("2026-10-29", "2026-07-29", "Months", 3)]
    [InlineData("2026-10-29", "2026-04-29", "Months", 6)]
    [InlineData("2026-10-29", "2025-10-29", "Years", 1)]
    [InlineData("2026-10-29", "2016-10-29", "Years", 10)]
    // AC-1: month ends, the 31st falling back to the 30th or 28th.
    [InlineData("2026-03-31", "2026-02-28", "Months", 1)]
    [InlineData("2026-03-31", "2025-12-31", "Months", 3)]
    [InlineData("2026-03-31", "2025-09-30", "Months", 6)]
    [InlineData("2026-04-30", "2026-03-30", "Months", 1)]
    [InlineData("2026-04-30", "2026-03-31", "Months", 1)]
    // AC-1: leap days.
    [InlineData("2028-02-29", "2027-02-28", "Years", 1)]
    [InlineData("2028-02-29", "2024-02-29", "Years", 4)]
    [InlineData("2027-02-28", "2024-02-29", "Years", 3)]
    [InlineData("2027-02-28", "2026-11-28", "Months", 3)]
    [InlineData("2027-02-28", "2026-11-29", "Months", 3)]
    [InlineData("2027-02-28", "2026-11-30", "Months", 3)]
    public void Ago_Matches(string today, string date, string kind, int count)
    {
        OnThisDayAgo? ago = OnThisDay.Ago(Day(date), Day(today));

        Assert.Equal(new OnThisDayAgo(Enum.Parse<OnThisDayAgoKind>(kind), count), ago);
    }

    // AC-1, AC-6: a day that matches no offset, today and later, and a later day of the month when today is no month end.
    [Theory]
    [InlineData("2026-10-29", "2026-09-28")]
    [InlineData("2026-10-29", "2026-09-30")]
    [InlineData("2026-10-29", "2026-08-29")]
    [InlineData("2026-10-29", "2026-05-29")]
    [InlineData("2026-10-29", "2025-10-28")]
    [InlineData("2026-10-29", "2026-10-29")]
    [InlineData("2026-10-29", "2026-10-30")]
    [InlineData("2026-10-29", "2027-10-29")]
    [InlineData("2027-02-27", "2024-02-28")]
    [InlineData("2026-02-28", "2026-03-28")]
    [InlineData("2028-02-28", "2024-02-29")]
    public void Ago_NoMatch_IsNull(string today, string date) =>
        Assert.Null(OnThisDay.Ago(Day(date), Day(today)));

    // AC-6: the first real yyyy-MM-dd token with no digit around it, anywhere in the full name.
    [Theory]
    [InlineData("2025-12-25", "2025-12-25")]
    [InlineData("2025-12-25 Standup", "2025-12-25")]
    [InlineData("Meetings/Standup/2025-12-25", "2025-12-25")]
    [InlineData("Trip 2025-12-25 notes", "2025-12-25")]
    [InlineData("2025-02-30 x 2024-01-01", "2024-01-01")]
    [InlineData("2025-02-30", null)]
    [InlineData("12025-12-25", null)]
    [InlineData("2025-12-251", null)]
    [InlineData("Project plan", null)]
    [InlineData("2025-1-25", null)]
    [InlineData("", null)]
    public void NameDate_ReadsTheFirstRealDate(string name, string? expected) =>
        Assert.Equal(expected is null ? null : Day(expected), OnThisDay.NameDate(name));

    // AC-1, AC-6: Find over real files lists the matching date-named notes, subpages included, newest first and ties by
    // name; dates of today or later, dates matching no offset and names with no date are never listed.
    [Fact]
    public void Find_ListsMatchesNewestFirst()
    {
        Write("2026-09-29.md", "# a\n");
        Write("2026-07-29.md", "# b\n");
        Write("2025-10-29 Retro.md", "# c\n");
        Write("2025-10-29.md", "# d\n");
        Write("Trip 2016-10-29 notes.md", "# e\n");
        Write("Meetings.md", "# m\n");
        Write("Meetings/2026-04-29.md", "# f\n");
        Write("2026-10-29.md", "# today\n");
        Write("2027-10-29.md", "# later\n");
        Write("2026-09-28.md", "# no offset\n");
        Write("Plan.md", "# no date\n");

        OnThisDayView view = OnThisDay.Find(new NoteStore(root), Today);

        Assert.False(view.Unreadable);
        Assert.Equal(
            ["2026-09-29", "2026-07-29", "Meetings/2026-04-29", "2025-10-29", "2025-10-29 Retro", "Trip 2016-10-29 notes"],
            view.Notes.Select(n => n.Name).ToArray());
        Assert.Equal(new OnThisDayAgo(OnThisDayAgoKind.Months, 6), view.Notes[2].Ago);
        Assert.Equal(new OnThisDayAgo(OnThisDayAgoKind.Years, 10), view.Notes[5].Ago);
        Assert.Equal(new DateOnly(2016, 10, 29), view.Notes[5].Date);
    }

    // AC-1: on the last day of a month, the days the shorter month cuts off show too (the 31st, 29 February).
    [Fact]
    public void Find_MonthEnd_IncludesCutOffDays()
    {
        Write("2026-03-30.md", "# a\n");
        Write("2026-03-31.md", "# b\n");
        Write("2026-03-29.md", "# c\n");

        OnThisDayView view = OnThisDay.Find(new NoteStore(root), new DateOnly(2026, 4, 30));

        Assert.Equal(["2026-03-31", "2026-03-30"], view.Notes.Select(n => n.Name).ToArray());
    }

    // AC-7: sensitive notes, #private notes, subpages of a #private note and unreadable notes are left out; the data
    // folder's bytes and modes are unchanged.
    [Fact]
    public void Find_LeavesOutSensitivePrivateAndUnreadable_WritesNothing()
    {
        Write("2025-10-29.md", "# public\n");
        Write("2024-10-29.ctxs", "sealed");
        Write("2023-10-29.md", "# secret\n\n#private\n");
        Write("Secret.md", "#private\n");
        Write("Secret/2022-10-29.md", "# child\n");
        Write("2021-10-29.md", "# unreadable\n");
        string unreadable = Path.Combine(root, "2021-10-29.md");
        SortedDictionary<string, string> before = Files();
        OnThisDayView view;
        if (OperatingSystem.IsWindows())
        {
            view = OnThisDay.Find(new NoteStore(root), Today);
        }
        else
        {
            UnixFileMode mode = File.GetUnixFileMode(unreadable);
            File.SetUnixFileMode(unreadable, UnixFileMode.None);
            try
            {
                view = OnThisDay.Find(new NoteStore(root), Today);
            }
            finally
            {
                File.SetUnixFileMode(unreadable, mode);
            }
        }

        // Windows has no mode to make the note unreadable, so there it is listed.
        string[] expected = OperatingSystem.IsWindows() ? ["2025-10-29", "2021-10-29"] : ["2025-10-29"];
        Assert.Equal(expected, view.Notes.Select(n => n.Name).ToArray());
        Assert.Equal(before, Files());
    }

    // AC-7: a data folder that can't be listed gives Unreadable and no notes (off Windows, where a mode can block it).
    [Fact]
    public void Find_FolderUnlistable_Unreadable()
    {
        Write("2025-10-29.md", "# a\n");
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        UnixFileMode mode = File.GetUnixFileMode(root);
        File.SetUnixFileMode(root, UnixFileMode.None);
        OnThisDayView view;
        try
        {
            view = OnThisDay.Find(new NoteStore(root), Today);
        }
        finally
        {
            File.SetUnixFileMode(root, mode);
        }

        Assert.True(view.Unreadable);
        Assert.Empty(view.Notes);
    }

    // The raw names never leak through formatting.
    [Fact]
    public void ToString_OnlyTypeNames()
    {
        OnThisDayNote note = new OnThisDayNote("secret", Today, new OnThisDayAgo(OnThisDayAgoKind.Years, 1));

        Assert.Equal("OnThisDayNote", note.ToString());
        Assert.Equal("OnThisDayView", new OnThisDayView([note], false).ToString());
    }
}
